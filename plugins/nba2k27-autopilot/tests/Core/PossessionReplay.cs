using System.Text.Json;
using AccessRelayStudio.Packs.Nba2K27;

internal static class PossessionReplay
{
    private sealed record Frame(double Seconds, string Phase, bool Mine, int? Clock, CourtPoint? Me,
        CourtPoint[] Others, int? BallHand, bool? Turnover, bool? QualifyingMake, long CompletedSequence, long CancelledSequence,
        JsonElement? Details);

    private sealed class Metrics
    {
        private double? _start, _initialGap;
        private CourtPoint? _stick, _previousDestination;
        private bool _attempt, _picked, _clean;
        private readonly List<double> _delay = [], _gain = [];
        private int _possessions, _reversals, _repeated, _contested, _requests, _illegal;
        private int? _turnovers, _makes;
        internal void Add(Frame f, NbaAutopilotDecision d, double? gap)
        {
            if (d.TriggerAutoGreen)
            {
                _requests++;
                if (d.GoalKind != NbaMidRangeGoal.Kind || f.Me is not { } p || !NbaMidRangeGoal.InRange(p))
                    _illegal++;
            }
            if (f.Turnover is bool lost) _turnovers = (_turnovers ?? 0) + (lost ? 1 : 0);
            if (f.QualifyingMake is bool made) _makes = (_makes ?? 0) + (made ? 1 : 0);
            if (f.Phase != "OurBall" || f.Clock is null or <= 0 or >= 24)
            {
                _start = _initialGap = null;
                _stick = null;
                _attempt = _picked = _clean = false;
                return;
            }
            if (_start == null) { _start = f.Seconds; _possessions++; }
            if (!f.Mine || f.Me == null) { _stick = null; return; }
            _initialGap ??= gap;
            var stick = new CourtPoint(d.StickX, d.StickY);
            if (_stick is { Length: > .2 } prior && stick.Length > .2 && prior.Unit().Dot(stick.Unit()) < -.5)
                _reversals++;
            _stick = stick;
            if (!_picked && d.Target is { } dest)
            {
                if (_previousDestination is { } last && (last - dest).Length < 1) _repeated++;
                _previousDestination = dest;
                _picked = true;
            }
            if (d.TriggerAutoGreen && !_attempt && gap < 4.5) _contested++;
            _attempt = d.TriggerAutoGreen;
            if (!_clean && d.TriggerAutoGreen && gap is >= 4.5)
            {
                _clean = true;
                _delay.Add(f.Seconds - _start.Value);
                _gain.Add(gap.Value - _initialGap!.Value);
            }
        }
        internal int Illegal => _illegal;
        internal object Summary() => new
        {
            possessions = _possessions, requestFrames = _requests, illegal = _illegal, cleanPossessions = _delay.Count,
            meanFirstCleanSeconds = _delay.Count == 0 ? (double?)null : _delay.Average(),
            meanGapGainFt = _gain.Count == 0 ? (double?)null : _gain.Average(),
            reversals = _reversals, repeatedFirstDestinations = _repeated, contestedAttempts = _contested,
            turnovers = _turnovers, qualifyingMakesPerPossession = _possessions > 0 ? _makes / (double)_possessions : null
        };
    }

    internal static void Run(string input, string output)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var frames = JsonSerializer.Deserialize<Frame[]>(File.ReadAllBytes(input), json)!;
        if (frames.Length == 0) throw new InvalidDataException("Empty trace.");
        var proposed = new NbaAutopilotPlanner(shotSelection: ShotSelection.MidRange);
        var current = new Metrics();
#if COMPARE_BASELINE
        var original = new Baseline.NbaAutopilotPlanner();
        var prior = new Metrics();
#endif
        using var writer = new StreamWriter(output);
        foreach (var f in frames)
        {
            var phase = Enum.Parse<NbaAutopilotPhase>(f.Phase);
            var hand = f.BallHand ?? 0;
            double? gap = f.Me is { } at && f.Others.Length > 0 ? f.Others.Min(p => (at - p).Length) : null;
            var d = proposed.Decide(f.Seconds, phase, f.Mine, hand, f.Clock, f.Me, f.Others,
                moves: new(f.BallHand.HasValue, f.BallHand.HasValue, f.CompletedSequence, f.CancelledSequence));
            current.Add(f, d, gap);
#if COMPARE_BASELINE
            var old = original.Decide(f.Seconds, phase, f.Mine, hand, f.Clock, f.Me, f.Others);
            prior.Add(f, old, gap);
#endif
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                f.Seconds, f.Me, f.BallHand, defender = proposed.Creation.Defender, d.GoalKind, d.Move,
                predictedLanding = d.Move?.Landing,
                actualLanding = f.Details is { } details && details.TryGetProperty("actualLanding", out var landing)
                    ? landing : (JsonElement?)null,
                releaseGap = d.TriggerAutoGreen ? gap : null, d.Reason, d.TriggerAutoGreen, d.Target,
#if COMPARE_BASELINE
                baseline = old,
#endif
            }, json));
        }
#if COMPARE_BASELINE
        Console.WriteLine("Baseline " + JsonSerializer.Serialize(prior.Summary(), json));
#endif
        Console.WriteLine($"Proposed ({frames.Length} frames) " + JsonSerializer.Serialize(current.Summary(), json));
        if (current.Illegal != 0) throw new Exception("Mid-range replay requested an illegal shot.");
    }
}
