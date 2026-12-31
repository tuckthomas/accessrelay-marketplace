using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using static AccessRelayStudio.Core.HistoryFieldType;

namespace AccessRelay.Nba2k27Autopilot;

/// <summary>Written from the HUD worker after releasing the planner lock. No action request is a made basket.</summary>
internal sealed class AutopilotHistory(IPluginHistory sink, Guid profile, string gameMode)
{
    private const string Table = "AutopilotObservations";
    private static HistoryField Field(string key, HistoryFieldType type = Text) => new(key,type,[key]) { Filter = true };
    internal static readonly HistorySchema Schema = new(1, [new HistoryTable(Table, [
        Field("kind"), Field("profileId"), Field("gameMode"), Field("gameId"), Field("zone"),
        Field("acrossFt",Real), Field("outFt",Real), Field("points",Integer), Field("distanceFt",Real),
        Field("side"), Field("midRangeProgress",Integer), Field("threePointProgress",Integer),
        Field("observedSeconds",Real), Field("spanSeconds",Real), Field("vc",Integer),
        Field("startedAtZero",HistoryFieldType.Boolean), Field("source")
    ])]);
    private string? _game;
    private long _last, _start, _lastPlaying, _serial;
    private int _endVotes, _middle, _three;
    private int? _reward;
    private bool _rewardRecorded, _finished, _zero, _turnover, _hudHidden;
    private bool? _side;
    private long _lastClock, _ourStart;
    private bool _scored, _lostBall, _clockGap;
    private double _elapsed, _attempt = double.NegativeInfinity;
    private long _firstTurnover;
    private int _scoreVotes;
    private int _gamePoints;
    private long _handledRecap;
    private sealed record Recap(long Ticks, string Source, long Resumed = 0);
    private volatile Recap? _recap;
    private sealed record ScoreReset(long PreviousPlay, long NewPlay);
    private volatile ScoreReset? _teamReset;
    private long _lastBoard, _lastDouble, _firstSingle, _returned;
    private int _wideVotes, _singleVotes;

    // Only the frame worker publishes these immutable markers. The slower HUD worker owns
    // game IDs and writes history in capture order, including any reads still in flight.
    internal void OnRecap(double seconds, string source)
    {
        _lastDouble = _wideVotes = _singleVotes = 0;
        _recap = new((long)Math.Round(seconds * Stopwatch.Frequency), source);
    }

    // A King of the Court win can roll straight into another game, even with zero
    // personal points. Look for a sustained double-digit team score, a break, then
    // two single-digit scores. Only a reset is inferred, never a win, basket or VC.
    internal void OnStreetScore(long ticks, KingOfCourtScreens view)
    {
        if (gameMode != AutopilotGameMode.StreetKings || !view.Scoreboard) return;
        long gap = ticks - _lastBoard;
        _lastBoard = ticks;
        if (gap >= 2 * Stopwatch.Frequency) _returned = ticks;
        if (gap > Stopwatch.Frequency / 2) _wideVotes = _singleVotes = 0;
        int ours = view.ScoreDigits(249);
        if (ours == 2)
        {
            _singleVotes = 0;
            if (++_wideVotes >= 3) _lastDouble = ticks;
            return;
        }
        _wideVotes = 0;
        if (_lastDouble == 0 || ours != 1 || view.ScoreDigits(545) != 1)
        {
            _singleVotes = 0;
            return;
        }
        if (_singleVotes == 0)
        {
            if (_returned <= _lastDouble || ticks - _returned > 3 * Stopwatch.Frequency) return;
            _firstSingle = ticks;
        }
        if (++_singleVotes < 3) return;
        _teamReset = new(_lastDouble, _firstSingle);
        _lastDouble = _singleVotes = 0;
    }

    internal void OnStreetReset(long previous, long resumed)
    {
        if (gameMode == AutopilotGameMode.StreetKings) _teamReset = new(previous, resumed);
    }

    internal void OnLiveClock(long ticks, bool streetKings)
    {
        if (_recap is { Resumed: 0 } recap && ticks > recap.Ticks &&
            streetKings == (recap.Source == "kingOfCourtLoss"))
            _recap = recap with { Resumed = ticks };
    }

    private void Finish(long ticks, string source)
    {
        if (_game is null || _finished) return;
        _finished = true;
        ClosePossession(ticks);
        Record(ticks, "gameEnd", source, middle:_middle, three:_three,
            span:(_lastPlaying-_start)/(double)Stopwatch.Frequency);
    }

    private void ClosePossession(long ticks)
    {
        if (_side != true) return;
        // Unseen stretches and conflicting outcomes remain unresolved. A change of sides alone never implies a turnover.
        string source = _clockGap || ticks-_lastClock > 3*Stopwatch.Frequency || _scored == _lostBall
            ? "unresolved" : _scored ? "confirmedPlayerPoints" : "turnoverNotice";
        Record(ticks, "possessionResult", source, side: "ourTeam");
        _side = null;
    }

    private void Record(long ticks, string kind, string source, CourtPoint? at = null, NbaCourtLines lines = default,
        int? points = null, double? distanceFt = null, int? vc = null, string? side = null,
        int? middle = null, int? three = null, double? span = null)
    {
        if (_game is null) return;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind, profileId = profile == Guid.Empty ? null : profile.ToString(), gameMode, gameId = _game,
            zone = at is { } p ? lines.Zone(p).ToString() : null, acrossFt = at?.Across, outFt = at?.Out,
            points, distanceFt, side, midRangeProgress = middle, threePointProgress = three,
            observedSeconds = span.HasValue ? _elapsed : (double?)null, spanSeconds = span,
            startedAtZero = span.HasValue ? _zero : (bool?)null, vc, source
        });
        sink.Offer(new(Table, $"{_game}/{++_serial}", DateTimeOffset.UtcNow, payload) { CaptureTicks = ticks });
    }

    private readonly record struct Sample(long Ticks, NbaAutopilotHudRead Read, NbaAutopilotMake[] Makes,
        double Requested, CourtPoint? Release, NbaCourtLines Lines, int Middle, int Three, int? Confirmed);
    private readonly List<Sample> _pending = [];

    internal void Observe(long ticks, NbaAutopilotHudRead read, NbaAutopilotMake[] makes, double requested,
        CourtPoint? release, NbaCourtLines lines, int middle, int three, int? confirmedPoints = null)
    {
        if (ticks <= _last || read.OnlineModeDetected) return;
        _last = ticks;
        var sample = new Sample(ticks, read, makes, requested, release, lines, middle, three, confirmedPoints);
        var recap = _recap;
        bool enteredRecap = recap != null && recap.Ticks > _handledRecap && ticks >= recap.Ticks;
        if (_teamReset is { } reset && _start <= reset.PreviousPlay && ticks >= reset.NewPlay)
            Finish(reset.NewPlay, "streetKingsScoreReset");

        // King of the Court winners keep playing without a loss recap. Hold the first
        // new possession until the existing points tracker confirms the reset (five votes).
        // A dropout, an ordinary 24-second reset or a single bad digit cannot end a game.
        bool hasPoints = int.TryParse(read.Points, out int points) && !read.PointsTouchRebounds;
        bool afterBreak = ticks - _lastPlaying > 3L * Stopwatch.Frequency || _hudHidden;
        // An automatic continuation may never show a menu between HUD samples.
        bool directReset = gameMode == AutopilotGameMode.StreetKings && hasPoints && points == 0;
        if (!_finished && !enteredRecap && _gamePoints > 0 && read.Playing &&
            (_pending.Count > 0 || afterBreak || directReset) &&
            (!hasPoints || points == 0 || (_gamePoints >= 6 && points is >= 1 and <= 3)))
        {
            if (hasPoints && confirmedPoints == points)
                Finish(_pending.Count == 0 ? ticks : _pending[0].Ticks, "confirmedPointsReset");
            else if (_pending.Count < 8)
            {
                _pending.Add(sample);
                return;
            }
        }
        foreach (var prior in _pending) Write(prior);
        _pending.Clear();
        _hudHidden = !read.Playing;
        if (enteredRecap)
        {
            _handledRecap = recap!.Ticks;
            // A final points rise can be confirmed just as the scoreboard disappears.
            if (_game != null && !_finished && (recap.Resumed == 0 || ticks < recap.Resumed))
            {
                RecordScores(ticks, makes, middle, three);
            }
            Finish(recap.Ticks, recap.Source);
        }
        // Recap screens can also contain a PTS heading. A menu tap, even a successful
        // Start press, is not gameplay. Wait for the matching court clock to return.
        if (read.Playing && recap != null && ticks >= recap.Ticks && (recap.Resumed == 0 || ticks < recap.Resumed))
            return;
        Write(sample);
    }

    private void Write(Sample sample)
    {
        var (ticks, read, makes, requested, release, lines, middle, three, confirmedPoints) = sample;
        if (read.Playing)
        {
            if (_game is null || _finished)
            {
                _start = ticks;
                _game = Guid.NewGuid().ToString("N");
                _lastPlaying = 0;
                _elapsed = _middle = _three = _scoreVotes = _gamePoints = 0;
                _side = null;
                _reward = null;
                _rewardRecorded = _turnover = _zero = _finished = false;
                _firstTurnover = 0;
                Record(ticks, "gameStart", "scoreboard");
            }
            // Ignore a previous game's confirmed value while the new HUD is settling.
            if (!read.PointsTouchRebounds && int.TryParse(read.Points, out int current) && current == confirmedPoints)
                _gamePoints = current;
            if ((ticks - _start) / (double)Stopwatch.Frequency < 6 && read.Points == "0" && ++_scoreVotes >= 2) _zero = true;
            double delta = (ticks - _lastPlaying) / (double)Stopwatch.Frequency;
            if (_lastPlaying > 0 && delta is > 0 and <= 3) _elapsed += delta;
            _lastPlaying = ticks;
            _endVotes = 0;
            if (_side == true && ticks-_lastClock > 3*Stopwatch.Frequency) _clockGap = true;
            if (_side == true && makes.Any(m => m.Points is 2 or 3 && m.Seconds >= _ourStart/(double)Stopwatch.Frequency))
                _scored = true;
            if (read.OurClock is { } ours && read.Clock is > 0 and < 24 && !read.OutOfBounds)
            {
                if (ours != _side)
                {
                    ClosePossession(ticks);
                    _side = ours;
                    _ourStart = ticks;
                    _scored = _lostBall = _clockGap = false;
                    Record(ticks, "possession", "shotClock", side: ours ? "ourTeam" : "opponent");
                }
                _lastClock = ticks;
            }
            // A change of sides also follows a make or a missed shot. Require the explicit notice twice.
            if (!read.TurnoverNotice) { _turnover = false; _firstTurnover = 0; }
            else if (_firstTurnover == 0) _firstTurnover = ticks;
            else if (!_turnover && (ticks - _firstTurnover) / (double)Stopwatch.Frequency <= 2)
            {
                _turnover = true;
                if (_side == true && _firstTurnover >= _ourStart) _lostBall = true;
                Record(ticks,"turnover","turnoverNotice");
            }
            if (requested > _attempt && ticks / (double)Stopwatch.Frequency - requested is >= 0 and <= 4
                && !string.IsNullOrEmpty(read.BannerKey))
            {
                _attempt = requested;
                Record(ticks,"attempt","shotBanner",release,lines,distanceFt:read.BannerFeet);
            }
        }
        if (_game is null) return;
        if (!_finished)
        {
            RecordScores(ticks, makes, middle, three);
            if (!read.Playing && read.RematchPromptVisible)
            {
                if (++_endVotes >= 2) Finish(ticks, "repeatedEndMenu");
            }
            else _endVotes = 0;
        }
        // Only a repeated, labeled reward belonging to this game's end screen is usable.
        if (!read.Playing && !_rewardRecorded && read.EarnedVc is > 0 and var amount)
        {
            if (_reward == amount && _finished && ticks - _lastPlaying <= Stopwatch.Frequency * 45)
            {
                _rewardRecorded = true;
                Record(ticks,"reward","repeatedEarnedVc",vc:amount);
            }
            _reward = amount;
        }
        else _reward = null;
    }

    private void RecordScores(long ticks, NbaAutopilotMake[] makes, int middle, int three)
    {
        foreach (var make in makes)
        {
            if (make.Points is not (2 or 3)) continue;
            Record(ticks,"make","confirmedPlayerPoints",make.Release,make.Lines,make.Points,make.Feet);
        }
        if (middle>0 || three>0)
        {
            _middle += middle; _three += three;
            Record(ticks,"challengeProgress","confirmedPlayerPoints",middle:middle,three:three);
        }
    }
}
