using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27Autopilot;

internal sealed partial class NbaLiveAutopilotSession : IAutopilotActionSession
{
    private const string Dribbles = "nba2k27-dribble-moves", Stop = "nba2k27-quick-stop";
    private static readonly string[] Singles =
        ["crossover", "behind-back", "between-legs", "hesitation", "in-and-out", "escape", "stepback", "size-up"];
    private NbaMoveFeedback _feedback;
    private NbaMoveRequest? _pending;
    private string? _actionNotice;
    private string? _lastOutcome;
    private CourtPoint? _actualLanding;
    private NbaMoveRequest? _lastMove;
    internal CourtPoint? ObservedPosition => _lastPosition;
    internal IReadOnlyList<CourtPoint> ObservedPlayers { get; private set; } = [];
    internal bool ObservedPossession => _tracker.ConfirmedControl;
    internal long CompletedSequence => _feedback.CompletedSequence;
    internal long CancelledSequence => _feedback.CancelledSequence;
    private int _hand;
    private double _lastPose;
    private double? _completedAt, _releaseGap, _gain;
    private double _before;
    private string _moveGoal = "";

    public bool CancelPendingAction
    {
        get { lock (_gate) return !_tracker.ConfirmedControl || _tracker.Clock is not (> 0 and < 24); }
    }

    public string? AbortReason
    {
        get
        {
            lock (_gate) return _onlineDetected ? "Online mode detected. Autopilot stopped." :
                _planner.AllGoalsFinished ? "Selected shooting goals completed." : null;
        }
    }

    public IEnumerable<AutopilotActionSpec> RequestedActions
    {
        get
        {
            foreach (var hand in new[] { -1, 1 })
            {
                if (_state.Creation.UseDribbleMoves)
                {
                    foreach (var file in Singles)
                        yield return new(Key(file, hand), Dribbles, file,
                            new Dictionary<string, double> { ["ball-hand"] = hand, ["use-left-stick"] = 1 },
                            file == "size-up" ? "flick-ms" : null);
                }
                if (_state.Creation.QuickStop)
                    yield return new(Key("auto-quick-stop", hand), Stop, "auto-quick-stop",
                        new Dictionary<string, double> { ["ball-hand"] = hand });
            }
        }
    }

    private static string Key(string file, int hand) => $"{file}/{hand}";

    public void SetAvailableActions(IReadOnlySet<string> keys)
    {
        bool Has(string file) => keys.Contains(Key(file, 1)) && keys.Contains(Key(file, -1));
        _actionNotice = null;
        _feedback = new(Singles.All(Has), Has("auto-quick-stop"));
        if (_state.Creation.UseDribbleMoves && !_feedback.DribblesAvailable)
            _actionNotice = "Install or update Dribble Moves to enable individual moves. Movement and pull-ups remain available.";
        else if (_state.Creation.QuickStop && !_feedback.QuickStopAvailable)
            _actionNotice = "Quick Stop is unavailable. Autopilot will ease off the stick to settle.";
    }

    public void ActionFinished(AutopilotActionResult result)
    {
        lock (_gate)
        {
            if (_pending?.Sequence != result.Sequence) return;
            bool done = result.Outcome == AutopilotActionOutcome.Completed;
            _lastOutcome = result.Outcome.ToString();
            _feedback = done ? _feedback with { CompletedSequence = result.Sequence }
                             : _feedback with { CancelledSequence = result.Sequence };
            _completedAt = done ? result.Ticks / (double)System.Diagnostics.Stopwatch.Frequency : null;
            _pending = null;
        }
    }

    // A move is leased for one fresh observation. Renew only while the same possession is visible.
    private AutopilotActionRequest? Dispatch(ref NbaAutopilotDecision decision, bool valid, CourtPoint? at,
        double now, bool observedBodies)
    {
        if (!valid || (_pending != null && _planner.Creation.Pending != _pending))
        {
            _completedAt = null;
            if (!valid)
            {
                _releaseGap = null;
                _gain = null;
                _actualLanding = null;
                _lastMove = null;
            }
            if (_pending != null || decision.Move != null)
            {
                _feedback = _feedback with { CancelledSequence = (_pending ?? decision.Move)!.Sequence };
                _lastOutcome = "Cancelled";
                _pending = null;
                decision = new(NbaAutopilotAction.Wait, decision.GoalKind, "Rechecking possession and court tracking.");
            }
            return null;
        }
        if (_completedAt is { } finished && _lastMove is { } last && at is { } position)
        {
            if (now - finished > .9 || decision.GoalKind != _moveGoal) _completedAt = null;
            else if (now - finished >= .18)
            {
                _actualLanding = position;
                _completedAt = null;
                if (observedBodies && _planner.Creation.Defender != null && !last.QuickStop)
                {
                    double gap = _planner.Creation.Gap(position);
                    _gain = gap - _before;
                    _planner.Creation.Performance.Record(_moveGoal, last.File, last.BallHand,
                        _planner.Creation.Lines.Eligible(_moveGoal, position, .6) && gap >= _state.Creation.SeparationFt, _gain.Value);
                }
            }
        }
        if (decision.Move is { } next && at is { } start && _pending == null)
        {
            _lastMove = _pending = next;
            _before = _planner.Creation.Gap(start);
            _moveGoal = decision.GoalKind;
            _lastOutcome = "Running";
            _actualLanding = null;
            _gain = _completedAt = null;
        }
        return _pending is { } move ? new(move.Sequence, Key(move.File, move.BallHand), move.Direction) : null;
    }
}
