using System.Globalization;
using System.Text.RegularExpressions;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>What the game's own text says in one frame of a Street Kings game. The shot clock stands on
/// the left while the user's team has the ball and on the right for the other team.</summary>
internal sealed record NbaHudRead(bool Playing, bool OutOfBounds = false, bool? OurClock = null, int? Clock = null, string? Points = null,
    bool PointsTouchRebounds = false, ShotFeedbackAnalysis.ParsedBanner? Banner = null, bool OtherHasBall = false)
{
    // The text reader skips lines taller than an eighth of the crop, so the crops stay tall.
    internal static readonly VisionCrop Clocks = new(.32, .6, .38, .4), Stats = new(.8, 0, .2, .3), Banners = new(.22, 0, .56, .38), Floor = new(0, .2, 1, .8);

    internal static NbaHudRead Parse(Func<VisionCrop, VisionTextRegion[]> text)
    {
        VisionTextRegion[] Read(VisionCrop crop) => text(crop).Where(t => t.Confidence >= .8)
            .Select(t => t with { Bounds = ShotFeedbackAnalysis.ProjectCrop(crop, t.Bounds) }).ToArray();
        var stats = Read(Stats);
        // The user's own numbers show only while the game is being played.
        var heading = stats.FirstOrDefault(t => t.Text.StartsWith("PTS", StringComparison.Ordinal));
        if (heading is null) return new(false);
        var rebounds = stats.FirstOrDefault(t => t.Text == "REB");
        var points = stats.Where(t => Regex.IsMatch(t.Text, @"^\d{1,4}$") && t.Bounds.Top < heading.Bounds.Top && Math.Abs(t.Bounds.Left - heading.Bounds.Left) < .012)
            .MaxBy(t => t.Confidence);

        var clocks = Read(Clocks);
        VisionTextRegion? clock = clocks.FirstOrDefault(t => Regex.IsMatch(t.Text, @"^\d{1,2}$") && Middle(t.Bounds) is { X: (> .33 and < .38) or (> .62 and < .67), Y: > .9 and < .96 });
        int? seconds = clock is null ? null : int.Parse(clock.Text, CultureInfo.InvariantCulture);
        if (seconds > 24) (clock, seconds) = (null, null);

        var floor = Read(Floor);
        string own = Letters(floor.Where(t => t.Bounds.Top > .9 && Middle(t.Bounds).X < .35).MaxBy(t => t.Bounds.Width)?.Text ?? "");
        // The game writes a name under the user's player and under whoever else has the ball.
        bool other = own.Length >= 4 && floor.Any(t => t.Bounds.Top is > .22 and < .84 && Letters(t.Text) is { Length: >= 4 } name && !Shares(own, name));
        return new(true, clocks.Any(t => Letters(t.Text).Contains("outofbounds", StringComparison.Ordinal)), clock is null ? null : Middle(clock.Bounds).X < .5, seconds,
            points?.Text, points is not null && rebounds is not null && points.Bounds.Left + points.Bounds.Width > rebounds.Bounds.Left,
            ShotFeedbackAnalysis.ParseFeedback(text(Banners)), other);
    }

    // The reader confuses I, l and 1 in player names.
    private static string Letters(string text) => string.Concat(text.ToLowerInvariant().Replace('l', 'i').Replace('1', 'i').Where(char.IsAsciiLetter));
    // Part of a name is often hidden or misread, so four letters in a row are enough.
    private static bool Shares(string own, string name) => Enumerable.Range(0, name.Length - 3).Any(i => own.Contains(name.Substring(i, 4), StringComparison.Ordinal));
    private static VisionPoint Middle(VisionCrop b) => new(b.Left + b.Width / 2, b.Top + b.Height / 2);
}

internal enum NbaPhase { Unknown, Stopped, OurBall, TheirBall }

/// <summary>One basket by the user's player. The distance comes from the game's shot banner.</summary>
internal sealed record NbaMake(double Seconds, int Points, double? Feet);

/// <summary>Turns text reads into who has the ball, the user's points and their made shots.</summary>
internal sealed class NbaGameTracker
{
    private const double Forget = 2.5, Frozen = 1.8;
    private readonly List<(double Seconds, string Key, double? Feet)> _banners = [];
    private readonly List<(double Seconds, int Points)> _rises = [];
    private double _clockSeen = double.NegativeInfinity, _clockChanged, _playing = double.NegativeInfinity, _maybeSeen;
    private bool? _ours;
    private int? _clock, _maybe;
    private int _votes;
    private bool _stopped, _scored;

    internal int? Points { get; private set; }
    internal int? Clock => _clock;
    internal NbaPhase Phase { get; private set; }
    /// <summary>The user's own player has the ball, as far as the name labels show.</summary>
    internal bool Mine { get; private set; }

    /// <summary>Returns the baskets confirmed by this read. Seconds must not go backwards.</summary>
    internal NbaMake[] Update(double seconds, NbaHudRead read)
    {
        if (read.Playing) _playing = seconds;
        if (read is { OurClock: { } ours, Clock: { } clock })
        {
            if (ours != _ours || clock != _clock) {
                if (ours != _ours || clock < 24) _scored = false;
                (_ours, _clock, _clockChanged) = (ours, clock, seconds);
            }
            _clockSeen = seconds;
        }
        if (read.Playing) _stopped = read.OutOfBounds;
        if (read.Banner is { } banner)
        {
            string key = ShotFeedbackAnalysis.Identity(banner);
            if (_banners.Count == 0 || _banners[^1].Key != key) _banners.Add((seconds, key, Feet(banner.Distance)));
        }
        if (ReadPoints(seconds, read)) _scored = true;
        Phase = seconds - _playing > 1.2 || seconds - _clockSeen > Forget ? NbaPhase.Unknown
            // After a basket the full clock stays with the team that scored until the ball is back in play.
            : _stopped || _scored || _clockSeen - _clockChanged >= Frozen ? NbaPhase.Stopped
            : _ours == true ? NbaPhase.OurBall : NbaPhase.TheirBall;
        Mine = Phase == NbaPhase.OurBall && !read.OtherHasBall;

        var makes = new List<NbaMake>();
        foreach (var rise in _rises.ToArray())
        {
            // The points and the banner of one shot appear within moments of each other, in either order.
            int shot = _banners.FindLastIndex(b => b.Seconds >= rise.Seconds - 4);
            if (shot < 0 && seconds - rise.Seconds < 1.5) continue;
            makes.Add(new(rise.Seconds, rise.Points, shot < 0 ? null : _banners[shot].Feet));
            _rises.Remove(rise);
        }
        return makes.ToArray();
    }

    // Two reads must agree, because one wrong digit would count a basket that never happened.
    private bool ReadPoints(double seconds, NbaHudRead read)
    {
        if (!read.Playing || read.Points is not { } text)
        {
            // The basket that ends a game hides the points right after they change. A shot banner confirms it.
            if (read.Playing || seconds - _maybeSeen < .9 || _maybe is not { } final || final - Points is not (>= 1 and <= 3) || _banners.Count == 0 || _maybeSeen - _banners[^1].Seconds > 4) return false;
            return Accept(final, _maybeSeen);
        }
        int value = int.Parse(text, CultureInfo.InvariantCulture);
        if (read.PointsTouchRebounds && text.Length > 1)
            // Points and rebounds were read as one number. Keep the part that can follow the last points.
            value = Enumerable.Range(1, text.Length - 1).Select(n => int.Parse(text[..n], CultureInfo.InvariantCulture))
                .FirstOrDefault(n => Points is { } p && n - p is >= 0 and <= 3, -1);
        if (value < 0 || value == Points) { _maybe = null; return false; }
        _votes = value == _maybe ? _votes + 1 : 1;
        (_maybe, _maybeSeen) = (value, seconds);
        bool basket = Points is { } before && value - before is >= 1 and <= 3;
        // Any other change is a new game or a stretch that was not seen, and needs more proof.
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

    internal static double? Feet(string? distance) => distance is not null && Regex.Match(distance, @"^(\d+)(?:'(\d+))?") is { Success: true } m
        ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + (m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 12.0 : 0) : null;
}
