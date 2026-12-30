using System.Globalization;
using System.Text.RegularExpressions;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal enum NbaAutopilotPhase { Unknown, Stopped, OurBall, TheirBall }

internal sealed record NbaAutopilotMake(double Seconds, int Points, double? Feet, CourtPoint? Release = null, bool PostShot = false)
{
    internal NbaCourtLines Lines { get; init; }
}

/// <summary>Street Kings HUD snapshot parsed from OCR text. Uses shot-clock side, player name labels,
/// and PTS counters — never jersey colors or the defensive matchup arrow.</summary>
internal sealed record NbaAutopilotHudRead(
    bool Playing,
    bool OutOfBounds = false,
    bool? OurClock = null,
    int? Clock = null,
    string? Points = null,
    bool PointsTouchRebounds = false,
    string? BannerKey = null,
    double? BannerFeet = null,
    bool OtherHasBall = false,
    bool RematchPromptVisible = false,
    bool OnlineModeDetected = false,
    bool PostShot = false,
    bool OwnHasBall = false,
    VisionPoint? HandlerFoot = null, string? HandlerName = null, bool TurnoverNotice = false, int? EarnedVc = null)
{
    internal static int? ReadEarnedVc(string text)
    {
        var match = Regex.Match(text, @"\b(?:VC\s+EARNED|EARNED\s+VC)\s*[:+]?\s*([1-9][0-9]{0,4})(?![0-9,.])\b",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }
    private static readonly string[] OnlineVenueMarkers =
    [
        "THE REC", "PRO-AM", "THEATER", "STARTING 5", "ANTE-UP", "PROVING GROUNDS", "CITY SLAM",
    ];

    internal static readonly VisionCrop Clocks = new(.32, .6, .38, .4);
    internal static readonly VisionCrop Stats = new(.8, 0, .2, .3);
    internal static readonly VisionCrop Banners = new(.22, 0, .56, .38);
    internal static readonly VisionCrop Floor = new(0, .2, 1, .8);
    internal static readonly VisionCrop Menus = new(.2, .65, .6, .35);

    internal static bool ContainsOnlineMarker(params VisionTextRegion[][] groups)
    {
        foreach (var group in groups)
        {
            if (group.Length == 0) continue;
            var joined = string.Join(' ', group.Select(r => r.Text)).ToUpperInvariant();
            foreach (var marker in OnlineVenueMarkers)
                if (joined.Contains(marker, StringComparison.Ordinal))
                    return true;
        }
        return false;
    }

    internal static NbaAutopilotHudRead Parse(Func<VisionCrop, VisionTextRegion[]> text)
    {
        VisionTextRegion[] Read(VisionCrop crop) => text(crop)
            .Where(t => t.Confidence >= .8)
            .Select(t => t with { Bounds = ProjectCrop(crop, t.Bounds) })
            .ToArray();

        var stats = Read(Stats);
        var bannerLines = Read(Banners);
        var heading = stats.FirstOrDefault(t => t.Text.StartsWith("PTS", StringComparison.OrdinalIgnoreCase));
        if (heading is null)
        {
            var menuRegions = Read(Menus);
            var menuText = string.Join(' ', menuRegions.Select(t => t.Text)).ToUpperInvariant();
            bool rematch = menuText.Contains("PLAY AGAIN", StringComparison.Ordinal)
                || menuText.Contains("REMATCH", StringComparison.Ordinal)
                || menuText.Contains("CONTINUE", StringComparison.Ordinal)
                || menuText.Contains("NEXT", StringComparison.Ordinal);
            return new(false, RematchPromptVisible: rematch, OnlineModeDetected: ContainsOnlineMarker(stats, bannerLines, menuRegions),
                EarnedVc: ReadEarnedVc(menuText + " " + string.Join(" ", bannerLines.Select(b => b.Text))));
        }

        var rebounds = stats.FirstOrDefault(t => string.Equals(t.Text, "REB", StringComparison.OrdinalIgnoreCase));
        var points = stats
            .Where(t => Regex.IsMatch(t.Text, @"^\d{1,4}$") && t.Bounds.Top < heading.Bounds.Top && Math.Abs(t.Bounds.Left - heading.Bounds.Left) < .012)
            .MaxBy(t => t.Confidence);

        var clocks = Read(Clocks);
        var clock = clocks.FirstOrDefault(t => Regex.IsMatch(t.Text, @"^\d{1,2}$")
            && Middle(t.Bounds) is { X: (> .33 and < .38) or (> .62 and < .67), Y: > .9 and < .96 });
        int? seconds = clock is null ? null : int.Parse(clock.Text, CultureInfo.InvariantCulture);
        if (seconds > 24) (clock, seconds) = (null, null);

        var floor = Read(Floor);
        string own = Letters(floor.Where(t => t.Bounds.Top > .9 && Middle(t.Bounds).X < .35).MaxBy(t => t.Bounds.Width)?.Text ?? "");
        bool mine = false, ambiguous = false;
        VisionPoint? handler = null;
        string? handlerName = null;
        if (own.Length >= 4)
        {
            // The smaller scoreboard crop also contains the handler during
            // the run upcourt, often several reads before the full-floor OCR.
            foreach (var label in floor.Concat(clocks))
            {
                if (label.Bounds.Top is not (> .22 and < .89)) continue;
                var name = Letters(label.Text);
                if (name.Length < 4) continue;
                if (Shares(own, name)) mine = true;
                else if (name is not ("emote" or "outofbounds"))
                {
                    var foot = new VisionPoint(Middle(label.Bounds).X, label.Bounds.Top - .045);
                    if (handler is { } first && (Math.Abs(first.X - foot.X) > .05 || Math.Abs(first.Y - foot.Y) > .06))
                        ambiguous = true;
                    else if (handler is null || name.Length > handlerName!.Length)
                        (handler, handlerName) = (foot, name);
                }
            }
        }

        var (bannerKey, bannerFeet) = ParseBannerDistance(bannerLines);

        return new(
            Playing: true,
            OutOfBounds: clocks.Any(t => Letters(t.Text).Contains("bounds", StringComparison.Ordinal)),
            OurClock: clock is null ? null : Middle(clock.Bounds).X < .5,
            Clock: seconds,
            Points: points?.Text,
            PointsTouchRebounds: points is not null && rebounds is not null && points.Bounds.Left + points.Bounds.Width > rebounds.Bounds.Left,
            BannerKey: bannerKey,
            BannerFeet: bannerFeet,
            // The controlled player's name stays visible while a teammate
            // dribbles. A second, distinct label identifies the current handler.
            OtherHasBall: handler.HasValue && !ambiguous,
            OwnHasBall: mine && !handler.HasValue,
            HandlerFoot: ambiguous ? null : handler,
            HandlerName: ambiguous ? null : handlerName,
            TurnoverNotice: bannerLines.Any(b => string.Equals(b.Text.Trim(), "TURNOVER", StringComparison.OrdinalIgnoreCase)),
            RematchPromptVisible: false,
            OnlineModeDetected: ContainsOnlineMarker(stats, bannerLines, clocks, floor),
            PostShot: Regex.IsMatch(string.Join(" ", bannerLines.Concat(stats).Select(r => r.Text)),
                @"\bPOST\s*(?:FADE|SHOT|HOOK)", RegexOptions.IgnoreCase));
    }

    internal static (string? Key, double? Feet) ParseBannerDistance(VisionTextRegion[] regions)
    {
        if (regions.Length == 0) return (null, null);
        string joined = string.Join(" | ", regions.OrderBy(r => r.Bounds.Top).ThenBy(r => r.Bounds.Left).Select(r => r.Text.Trim()));
        if (!Regex.IsMatch(joined, @"\b(RHYTHM|TIMING)\b", RegexOptions.IgnoreCase)) return (null, null);
        var match = Regex.Match(joined, @"(\d{1,2})\s*['′]\s*(\d{1,2})?|(\d{1,2})\s*ft\b", RegexOptions.IgnoreCase);
        if (!match.Success) return (joined, null);
        double? feet = match.Groups[1].Success
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
              + (match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) / 12.0 : 0.0)
            : int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        return (joined, feet);
    }

    internal static VisionCrop ProjectCrop(VisionCrop parent, VisionCrop child)
    {
        double left = parent.Left + child.Left * parent.Width;
        double top = parent.Top + child.Top * parent.Height;
        return new(left, top, Math.Min(1 - left, parent.Width * child.Width), Math.Min(1 - top, parent.Height * child.Height));
    }

    private static string Letters(string text) => string.Concat(text.ToLowerInvariant().Replace('l', 'i').Replace('1', 'i').Where(char.IsAsciiLetter));
    private static bool Shares(string own, string name) => Enumerable.Range(0, name.Length - 3).Any(i => own.Contains(name.Substring(i, 4), StringComparison.Ordinal));
    private static VisionPoint Middle(VisionCrop b) => new(b.Left + b.Width / 2, b.Top + b.Height / 2);
}

/// <summary>Turns periodic Street Kings HUD reads into game phase, possession, and confirmed made baskets.</summary>
internal sealed class NbaAutopilotGameTracker
{
    private const double Forget = 2.5, Frozen = 1.8;
    private readonly List<(double Seconds, string Key, double? Feet)> _banners = [];
    private readonly List<(double Seconds, int Points)> _rises = [];
    private double _clockSeen = double.NegativeInfinity, _clockChanged, _playing = double.NegativeInfinity, _maybeSeen;
    private bool? _ours;
    private int? _clock, _maybe;
    private int _votes;
    private bool _stopped, _scored, _defensiveReset, _violation;
    // After our make the clock stays on the scoring side at 24 while the
    // other team inbounds. Do not wait for 23 to begin getting back.
    internal bool DefensiveReset => _defensiveReset && !_stopped && Phase != NbaAutopilotPhase.Unknown;
    private double _postSeen = double.NegativeInfinity;

    internal int? Points { get; private set; }
    internal int? Clock => _clock;
    internal bool LiveScoreboard(double seconds) => seconds - _playing <= 1.2 && seconds - _clockSeen <= Forget;
    internal bool InboundWindow(double seconds) => _ours == false && _clock == 24 && !_stopped && seconds - _clockChanged >= .5 &&
        seconds - _clockSeen is >= -.2 and <= 1.25 && seconds - _playing <= 1.25;
    internal NbaAutopilotPhase Phase { get; private set; }
    internal bool Mine { get; private set; }
    internal bool OutOfBounds => _stopped;
    private double _otherSeen = double.NegativeInfinity, _ownSeen = double.NegativeInfinity;
    internal bool PossibleCatch(double seconds) => !Mine && seconds - _ownSeen is >= -.2 and < .55;
    private bool _otherConfirmed;
    private double _priorOther = double.NegativeInfinity, _conflictAt = double.NegativeInfinity;
    // Keep A up immediately on possible contact. If the same separate handler
    // is still dribbling on two later HUD reads, the wrist color was incidental.
    internal bool ConflictingWrist(double seconds)
    {
        // One *different* label is already enough to dispute an orange
        // wrist patch. Two are required before steering toward that passer.
        if (Mine || Phase != NbaAutopilotPhase.OurBall || seconds - _otherSeen is < -.2 or > .55) return false;
        _conflictAt = seconds;
        return true;
    }
    internal bool CanCall(double seconds) => TeammateHasBall(seconds) && _priorOther > _conflictAt;
    private VisionPoint? _handlerFoot;
    private string? _handlerName;
    internal VisionPoint? HandlerFoot(double seconds) => TeammateHasBall(seconds) ? _handlerFoot : null;
    internal bool TeammateHasBall(double seconds) => !Mine && _otherConfirmed &&
        Phase == NbaAutopilotPhase.OurBall && seconds - _otherSeen is >= -.2 and <= .55;

    private ReboundGlyph? _rebBaseline, _rebSample;
    private double _rebSampleAt = double.NegativeInfinity, _rebBaselineAt = double.NegativeInfinity;
    private double _reboundAt = double.NegativeInfinity;
    private double _contactAt = double.NegativeInfinity;
    internal bool PendingContact(double now) => now - _contactAt is >= 0 and < .32;
    internal bool RecentRebound(double now) => now - _reboundAt is >= 0 and <= 1.5;
    private double _pairSince = double.NegativeInfinity, _pairLast = double.NegativeInfinity;
    internal bool OtherConfirmedNow(double now) => _otherBall && now == _pairLast && now - _pairSince >= .08;

    internal void ObserveRebounds(double now, ReboundGlyph? glyph)
    {
        // Only compare consecutive stable displays in the same game. A
        // disappearing stat panel, initial reading or single flash is not a board.
        if (glyph is { } current)
        {
            if (_rebSample is { } previous && now - _rebSampleAt is > 0 and <= .4 &&
                current.Difference(previous) <= 5)
            {
                if (_rebBaseline is { } before && now - _rebBaselineAt is >= 0 and < 2 &&
                    current.Difference(before) >= 12 && (_ours == false || _clock >= 19 || _clock == 14))
                    _reboundAt = now;
                _rebBaseline = current;
                _rebBaselineAt = now;
            }
            _rebSample = current;
            _rebSampleAt = now;
        }
        if (RecentRebound(now) && Phase == NbaAutopilotPhase.OurBall) ObserveBallInHand();
    }

    private double _candidateSince = double.NegativeInfinity;
    private double _noticeAt = double.NegativeInfinity, _disputedAt = double.NegativeInfinity;
    internal bool ConfirmedControl { get; private set; }

    // A player label is insufficient. Require physical contact, a credited
    // rebound, or repeated personal hold feedback on an unambiguous player.
    internal bool ObserveControl(double seconds, HandlerBadges badges, BallRead ball, bool holdNotice = false)
    {
        bool live = Phase == NbaAutopilotPhase.OurBall && _clock is > 0 and < 24;
        bool rebound = RecentRebound(seconds) && Phase == NbaAutopilotPhase.OurBall;
        bool conflict = badges.Overlapping || ball.Contested || ball.Incoming;
        bool alone = badges.Own && !badges.Other;
        bool notice = live && alone && holdNotice && !conflict && !ball.AtHandler && !ball.HandlerContact;
        bool held = notice && seconds - _noticeAt is > 0 and <= .3;
        _noticeAt = notice ? seconds : double.NegativeInfinity;
        // An apparent ball on the receiver while the other star is still
        // present can be clothing or the background. Let the handoff settle.
        if (live && badges.Other && ball.NearPlayer) _disputedAt = seconds;
        bool separate = badges is { Own: true, Other: true } && !conflict && !ball.NearPlayer;
        if (live && separate && !rebound && !PendingContact(seconds))
        {
            if (seconds - _pairLast is <= 0 or > .35) _pairSince = seconds;
            _pairLast = seconds;
        }
        else _pairLast = double.NegativeInfinity;
        _otherBall = ball.AtHandler;
        if (rebound || held)
        {
            _candidateSince = seconds-.25;
            _contactAt = seconds;
            ObserveBallInHand();
            return ConfirmedControl = true;
        }
        if (!live || (ball.AtHandler && !conflict))
        {
            _contactAt = _candidateSince = double.NegativeInfinity;
            if (ball.AtHandler) Mine = false;
            return ConfirmedControl = false;
        }
        if (badges.Other || conflict)
        {
            _candidateSince = double.NegativeInfinity;
            return ConfirmedControl = false;
        }
        if (ball.PlayerContact && !badges.Other)
        {
            if (seconds - _contactAt is <= 0 or > .65 || !double.IsFinite(_candidateSince))
                _candidateSince = seconds;
            _contactAt = seconds;
        }
        // Start a fresh observation after disputed contact. The previous
        // handler's star also vanishes on a shot, not just on a pass.
        bool disputed = _candidateSince - _disputedAt is >= 0 and <= 1;
        if (disputed && seconds - _candidateSince < .20) return ConfirmedControl = false;
        // Bridge a dribble behind the player's body. A label by itself
        // cannot start the track or extend the deadline.
        double age = seconds - _contactAt;
        bool sustained = _contactAt - _candidateSince >= .08;
        if (double.IsFinite(_candidateSince) && age is >= 0 and <= .5 &&
            (sustained || (alone && seconds - _candidateSince >= .12)))
        {
            ObserveBallInHand();
            return ConfirmedControl = true;
        }
        return ConfirmedControl = ConfirmedControl && age >= 0 && age <= (alone ? 1.95 : .6);
    }

    private bool _otherBall;

    internal void ObserveBallInHand()
    {
        if (Phase == NbaAutopilotPhase.OurBall && _clock is > 0)
        {
            Mine = true;
            _otherConfirmed = false;
            _otherSeen = double.NegativeInfinity;
        }
    }

    private double _frameAt = double.NegativeInfinity, _sideChanged = double.NegativeInfinity;
    internal bool HasFrameClock(double seconds) => seconds - _frameAt is >= 0 and <= .35;

    internal void ObserveClock(double seconds, NbaFrameClock clock, bool violation = false, bool outOfBounds = false)
    {
        if (seconds < _clockSeen) return;
        _frameAt = _playing = seconds;
        SetClock(seconds, clock.Ours, clock.Seconds);
        if (violation && clock is { Ours: true, Seconds: > 0 and < 24 }) _violation = true;
        if (outOfBounds) _stopped = true;
        RefreshPhase(seconds);
    }

    private void SetClock(double seconds, bool ours, int clock)
    {
        if (_ours != ours)
        {
            _sideChanged = seconds;
            _contactAt = _candidateSince = _pairLast = double.NegativeInfinity;
            _noticeAt = _disputedAt = double.NegativeInfinity;
            if (!ours) _reboundAt = double.NegativeInfinity;
            ConfirmedControl = false;
            _otherSeen = _ownSeen = _priorOther = _conflictAt = double.NegativeInfinity;
            _handlerName = null;
            _handlerFoot = null;
            Mine = _otherConfirmed = _stopped = false;
        }
        if (ours != _ours || clock != _clock)
        {
            if (ours != _ours || clock == 24) _violation = false;
            _defensiveReset = ours && clock == 24 && _ours == true && _clock is > 0 and < 24;
            if (ours != _ours || clock < 24) _scored = false;
            if (clock < 24) _stopped = false;
            (_ours, _clock, _clockChanged) = (ours, clock, seconds);
        }
        _clockSeen = seconds;
    }

    private void RefreshPhase(double seconds)
    {
        Phase = seconds - _playing > 1.2 || seconds - _clockSeen > Forget ? NbaAutopilotPhase.Unknown
            : _stopped || _scored || _violation || _clockSeen - _clockChanged >= Frozen ? NbaAutopilotPhase.Stopped
            : _ours == true ? NbaAutopilotPhase.OurBall : NbaAutopilotPhase.TheirBall;
    }

    internal NbaAutopilotMake[] Update(double seconds, NbaAutopilotHudRead read)
    {
        if (read.Playing) _playing = Math.Max(_playing, seconds);
        if (read.PostShot) _postSeen = seconds;
        // Slow OCR must not roll the live possession or shot clock backwards.
        if (seconds > _frameAt + .35 && read is { OurClock: { } ours, Clock: { } clock })
            SetClock(seconds, ours, clock);
        bool current = seconds >= _sideChanged && seconds >= _frameAt - 2.5 &&
            (!read.OurClock.HasValue || read.OurClock == _ours);
        if (current && read.Playing) _stopped = read.OutOfBounds;
        if (!string.IsNullOrEmpty(read.BannerKey))
        {
            if (_banners.Count == 0 || _banners[^1].Key != read.BannerKey)
                _banners.Add((seconds, read.BannerKey, read.BannerFeet));
        }
        _banners.RemoveAll(b => seconds - b.Seconds > 6);
        if (ReadPoints(seconds, read) && current) _scored = true;
        if (_scored && _ours == true && _clock == 24) _defensiveReset = true;
        RefreshPhase(Math.Max(seconds, _frameAt));
        // A missing name is no evidence of a catch or a pass. Retain the last
        // confirmed owner through OCR gaps until the possession or handler changes.
        // A single unrelated floor label must not turn a catch into a pass.
        bool other = current && Phase == NbaAutopilotPhase.OurBall && seconds - _clockSeen <= 1 &&
            read.Playing && read.OtherHasBall && !read.OwnHasBall;
        _otherConfirmed = other && seconds - _otherSeen is > 0 and <= 1.25 &&
            (_handlerName == read.HandlerName || (_handlerName != null && read.HandlerName != null &&
            (_handlerName.Contains(read.HandlerName) || read.HandlerName.Contains(_handlerName))));
        _handlerFoot = other ? read.HandlerFoot : null;
        _handlerName = other ? read.HandlerName : null;
        _priorOther = _otherSeen;
        _otherSeen = other ? seconds : double.NegativeInfinity;
        if (Phase != NbaAutopilotPhase.OurBall || _clock is not > 0)
        {
            Mine = false;
            _ownSeen = double.NegativeInfinity;
        }
        else
        {
            // One missing teammate label while running must not permanently
            // latch a catch. A wrist observation still confirms immediately.
            if (_otherConfirmed) Mine = false;
            bool alone = current && read.Playing && read.OwnHasBall && !other;
            if (alone && seconds - _ownSeen is > 0 and <= 1.25) Mine = true;
            _ownSeen = alone ? seconds : double.NegativeInfinity;
        }

        var makes = new List<NbaAutopilotMake>();
        foreach (var rise in _rises.ToArray())
        {
            int shot = _banners.FindLastIndex(b => b.Seconds >= rise.Seconds - 4);
            if (shot < 0 && seconds - rise.Seconds < 1.5) continue;
            makes.Add(new(rise.Seconds, rise.Points, shot < 0 ? null : _banners[shot].Feet,
                PostShot: _postSeen >= rise.Seconds - 2));
            if (shot >= 0) _banners.RemoveRange(0, shot + 1);
            _rises.Remove(rise);
        }
        return makes.ToArray();
    }

    private bool ReadPoints(double seconds, NbaAutopilotHudRead read)
    {
        if (!read.Playing || read.Points is not { } text)
        {
            if (read.Playing || seconds - _maybeSeen < .9 || _maybe is not { } final
                || final - Points is not (>= 1 and <= 3) || _banners.Count == 0 || _maybeSeen - _banners[^1].Seconds > 4)
                return false;
            return Accept(final, _maybeSeen);
        }
        int value = int.Parse(text, CultureInfo.InvariantCulture);
        if (read.PointsTouchRebounds && text.Length > 1)
            value = Enumerable.Range(1, text.Length - 1)
                .Select(n => int.Parse(text[..n], CultureInfo.InvariantCulture))
                .FirstOrDefault(n => Points is { } p && n - p is >= 0 and <= 3, -1);
        if (value < 0 || value == Points) { _maybe = null; return false; }
        _votes = value == _maybe ? _votes + 1 : 1;
        (_maybe, _maybeSeen) = (value, seconds);
        bool basket = Points is { } before && value - before is >= 1 and <= 3;
        if (_votes < (basket || Points is null ? 2 : 5)) return false;
        return Accept(value, seconds);
    }

    private bool Accept(int value, double seconds)
    {
        bool basket = Points is { } before && value - before is >= 1 and <= 3;
        if (basket) _rises.Add((seconds, value - Points!.Value));
        (Points, _maybe) = (value, null);
        return basket;
    }
}
