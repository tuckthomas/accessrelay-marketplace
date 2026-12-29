using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Fallback coverage when a defensive assignment cannot be tracked.</summary>
internal enum NbaAutopilotDefenseMode
{
    /// <summary>Protect the paint when no assignment is available.</summary>
    SagZone,
    /// <summary>Shade the ball handler when no assignment is available.</summary>
    BallHandler,
}

internal enum NbaAutopilotAction
{
    Wait,
    Inbound,
    BringUp,
    GetOpen,
    MoveToSpot,
    CreateSpace,
    SettleAndShoot,
    Defend,
    Rebound,
    Steal,
    AdvanceMenu,
}

internal sealed record NbaAutopilotDecision(
    NbaAutopilotAction Action,
    string GoalKind,
    string Reason,
    double StickX = 0,
    double StickY = 0,
    bool PressCallForPass = false,
    bool PressAdvanceMenu = false,
    bool TriggerAutoGreen = false,
    CourtPoint? Target = null,
    bool PressInbound = false,
    bool Sprint = false,
    bool Jump = false,
    NbaMoveRequest? Move = null,
    bool RepeatTap = false,
    bool Clamp = false,
    bool HandsUp = false,
    int Shade = 0,
    bool HoldScreen = false);

/// <summary>Tracks when the camera has flipped after a rebound or steal so shots never target the wrong hoop.</summary>
internal sealed class NbaAttack
{
    private double? _gained;

    internal bool Update(double seconds, NbaAutopilotPhase phase, CourtPoint? me)
    {
        if (phase != NbaAutopilotPhase.OurBall)
        {
            _gained = null;
            return false;
        }
        _gained ??= seconds;
        // Let a camera cut settle with the stick centered. Never run upcourt on a timer.
        return me is { } player && seconds - _gained >= (player.Out > 42 ? .15 : .4);
    }
}

internal enum ShotZone { OutsideCourt, Post, MidRange, ThreePoint }

internal static class OffensiveCourt
{
    internal static ShotZone Zone(CourtPoint point) => default(NbaCourtLines).Zone(point);
    internal static bool Eligible(string goal, CourtPoint at, double margin) => default(NbaCourtLines).Eligible(goal, at, margin);
    internal static double Clearance(string goal, CourtPoint at) => default(NbaCourtLines).Clearance(goal, at);
    internal static CourtPoint Waypoint(CourtPoint at, CourtPoint target) => default(NbaCourtLines).Waypoint(at, target);
}

internal readonly partial struct NbaCourtLines
{
    internal ShotZone Zone(CourtPoint point)
    {
        if (!double.IsFinite(point.Length) || Math.Abs(point.Across) > 25 || point.Out is < -5.25 or > 88.75) return ShotZone.OutsideCourt;
        if (InPaint(point)) return ShotZone.Post;
        return ThreeGap(point) > 0 ? ShotZone.ThreePoint : ShotZone.MidRange;
    }

    // Signed clearance from the nearest disqualifying line, in feet.
    internal double Clearance(string goal, CourtPoint at)
    {
        double x = Math.Abs(at.Across);
        double edges = Math.Min(25 - x, 5.25 + at.Out);
        double three = ThreeGap(at);
        double lane = PaintGap(at);
        return goal == NbaMidRangeGoal.Kind
            ? Math.Min(edges, Math.Min(-three, lane))
            : Math.Min(edges, Math.Min(three, 41.75 - at.Out));
    }

    internal bool Eligible(string goal, CourtPoint at, double margin) =>
        Clearance(goal, at) > margin && (goal == NbaMidRangeGoal.Kind
            ? Zone(at) == ShotZone.MidRange
            : goal == NbaThreePointGoal.Kind && Zone(at) == ShotZone.ThreePoint);

    // Route around the expanded lane. Checking only the destination allows a cut
    // through the paint on the way from one wing to another.
    internal CourtPoint Waypoint(CourtPoint at, CourtPoint target)
    {
        double buffer = Math.Clamp(PaintGap(target) - .05, .25, 3);
        double side = Math.Max(Lane(-1), Lane(1)) + buffer, top = Top + buffer;
        double sign = at.Across < 0 ? -1 : 1;
        if (Math.Abs(at.Across) < side && at.Out < top)
        {
            if (side - Math.Abs(at.Across) < top - at.Out)
                return new(sign * (side + 3), Math.Max(2, at.Out));
            return new(at.Across, top + 3);
        }
        if (at.Out >= top && target.Out >= top) return target;
        if (sign * at.Across >= side && sign * target.Across >= side) return target;
        // Find the x interval of the part of the segment below the free throw line.
        double x0 = at.Across, x1 = target.Across;
        if (at.Out >= top || target.Out >= top)
        {
            double crossing = x0 + (x1 - x0) * (top - at.Out) / (target.Out - at.Out);
            if (at.Out >= top) x0 = crossing; else x1 = crossing;
        }
        if (Math.Min(x0, x1) >= side || Math.Max(x0, x1) <= -side) return target;
        return new((at.Out < top ? sign : Math.Sign(target.Across)) * (side + 2), top + 2);
    }
}

internal static class NbaMidRangeGoal
{
    internal const string Kind = "nba.midRange";
    // Measurements from the rim, 5.25 ft inside the baseline. The lane includes its lines.
    internal const double HalfLane = 8, FreeThrow = 19 - 5.25;
    internal static bool InKey(CourtPoint at, double margin = 0) =>
        Math.Abs(at.Across) <= HalfLane + margin && at.Out <= FreeThrow + margin;

    internal static bool Counts(NbaAutopilotMake make)
    {
        if (make.Points != 2 || make.PostShot || make.Feet is not (> 0 and <= 23.75)) return false;
        if (make.Release is { } at)
        {
            // Reconcile the projected direction with the actual banner distance.
            var reported = at.Unit() * make.Feet.Value;
            return make.Lines.Zone(at) == ShotZone.MidRange && InRange(reported);
        }
        // Distance alone can rule out the entire key only beyond its farthest corner.
        return make.Feet * make.Feet > HalfLane * HalfLane + FreeThrow * FreeThrow;
    }

    internal static bool InRange(CourtPoint at) => OffensiveCourt.Zone(at) == ShotZone.MidRange;
    internal static bool BeyondLine(CourtPoint at) => at.Length > 23.75 || Math.Abs(at.Across) > 22;
    internal static bool SafeBand(CourtPoint at) => OffensiveCourt.Eligible(Kind, at, .6);
}

internal static class NbaThreePointGoal
{
    internal const string Kind = "nba.threePoint";
    internal static bool Counts(NbaAutopilotMake make) =>
        make.Points == 3 && !make.PostShot && make.Feet is not <= 22 &&
        (make.Release is not { } at || make.Lines.Zone(at) == ShotZone.ThreePoint && (make.Feet is not { } ft || InRange(at.Unit() * ft)));
    internal static bool InRange(CourtPoint at) => OffensiveCourt.Zone(at) == ShotZone.ThreePoint;
}

internal static class NbaGoalSpotPicker
{
    internal static (double StickX, double StickY) SteerToward(CourtPoint me, CourtPoint target, double settleRadius = 3.0)
    {
        var path = OffensiveCourt.Waypoint(me, target) - me;
        var stick = path.Unit() * Math.Min(1.0, path.Length / settleRadius);
        return (stick.Across, -stick.Out);
    }
}

/// <summary>Deterministic offline planner over GoalEngine + HUD OCR + BallHandSignal.
/// Defensive assignment tracking is delegated to Lockdown Defender.</summary>
internal sealed class NbaAutopilotPlanner
{
    internal const int InboundTapMs = 70;
    private readonly double _callForPassIntervalSeconds;
    private readonly GoalEngine _goals;
    private readonly string _selection;
    private readonly NbaShotCreation _creation;
    internal NbaShotCreation Creation => _creation;
    internal string? LastPlanningError { get; private set; }
    internal int PlanningErrors { get; private set; }
    private readonly NbaAttack _attack = new();
    private double _lastInboundPass = double.NegativeInfinity;
    private bool _inboundSent, _retriedInbound, _received;
    private double _lastInboundWindow = double.NegativeInfinity;
    private double _lastOpponentClock = double.NegativeInfinity;
    private double _frontcourtSince = double.NaN;
    private double _recoverUntil;
    private bool _onDefense, _wasOnOffense;
    private double _returnUntil;
    private double _lastPossession = double.NegativeInfinity;
    private readonly bool _dontPass;
    private readonly NbaDefensiveActions _defense;
    private double _backcourtUntil;
    private CourtPoint? _previousOffense;
    private double _observedAt;
    private readonly Queue<(double Time, CourtPoint Point)> _motion = new();
    private readonly NbaMomentum _momentum = new();
    private CourtPoint _coast;
    private double _lastPassCall = double.NegativeInfinity;
    private double _possibleCatchUntil = double.NegativeInfinity;
    internal int ReturnCalls { get; private set; }
    internal bool CallDue(double seconds) => seconds - _lastPassCall + 1e-6 >= _callForPassIntervalSeconds;

    internal bool AutoRematch { get; set; }
    internal bool PassCallsBlockedByCatch => _dontPass && _received;

    internal NbaAutopilotPlanner(
        int midRangeTarget = 600,
        int threePointTarget = 600,
        int midRangeDone = 0,
        int threePointDone = 0,
        bool autoRematch = true,
        bool dontPass = true,
        bool rebound = true,
        bool attemptSteals = false,
        string shotSelection = ShotSelection.Sequential,
        ShotCreationSettings? options = null,
        double callForPassIntervalSeconds = 2, bool smartLt = true, bool handsUp = true, bool sitPaint = false)
    {
        _selection = ShotSelection.Validate(shotSelection);
        _creation = new(options ?? new());
        _goals = new GoalEngine([
            new PlayGoal(NbaMidRangeGoal.Kind, midRangeTarget, AcrossGames: true),
            new PlayGoal(NbaThreePointGoal.Kind, threePointTarget, AcrossGames: true),
        ]);
        if (midRangeDone > 0) _goals.Count(NbaMidRangeGoal.Kind, midRangeDone);
        if (threePointDone > 0) _goals.Count(NbaThreePointGoal.Kind, threePointDone);
        AutoRematch = autoRematch;
        _dontPass = dontPass;
        _callForPassIntervalSeconds = Math.Clamp(callForPassIntervalSeconds, .5, 10);
        _defense = new(rebound, attemptSteals, smartLt, handsUp, sitPaint);
    }

    internal int MidRangeDone => _goals.Progress(NbaMidRangeGoal.Kind);
    internal int ThreePointDone => _goals.Progress(NbaThreePointGoal.Kind);
    internal bool AllGoalsFinished => _selection switch
    {
        ShotSelection.MidRange => MidRangeDone >= _goals.Goals[0].Amount,
        ShotSelection.ThreePoint => ThreePointDone >= _goals.Goals[1].Amount,
        _ => _goals.Finished
    };

    // The feedback banner can arrive before a score change, or on a miss.
    internal bool CheckRelease(CourtPoint release, double feet, bool post, NbaCourtLines lines = default)
    {
        var reported = release.Unit() * feet;
        var goal = ActiveGoalKind();
        if (!post && (goal == NbaMidRangeGoal.Kind
            ? lines.Zone(release) == ShotZone.MidRange && NbaMidRangeGoal.InRange(reported)
            : lines.Zone(release) == ShotZone.ThreePoint && NbaThreePointGoal.InRange(reported))) return true;
        PlanningErrors++;
        LastPlanningError = $"Out-of-zone release for {goal} at {release}, reported {feet} ft, post shot {post}.";
        return false;
    }

    internal void RecordMake(NbaAutopilotMake make)
    {
        if (AllGoalsFinished || make.Points is not (2 or 3)) return;
        string? kind = NbaMidRangeGoal.Counts(make) ? NbaMidRangeGoal.Kind :
            NbaThreePointGoal.Counts(make) ? NbaThreePointGoal.Kind : null;
        // Legacy sequential profiles can receive a confirmed HUD make without a tracked release.
        if (kind != ActiveGoalKind() && (_selection != ShotSelection.Sequential || make.Release.HasValue))
        {
            PlanningErrors++;
            LastPlanningError = $"Rejected {make.Points}-point make at {make.Feet} ft for {ActiveGoalKind()} (release {make.Release}).";
            return;
        }
        if (kind != null) _goals.Count(kind);
    }

    internal NbaAutopilotDecision Decide(
        double seconds,
        NbaAutopilotPhase phase,
        bool hudMine,
        double ballHandSignal,
        int? clock,
        CourtPoint? me,
        IReadOnlyList<CourtPoint> others,
        bool rematchPromptVisible = false,
        bool inbound = false,
        VisionMovementDecision? movement = null,
        DefensiveCue cue = DefensiveCue.None,
        NbaMoveFeedback moves = default,
        double projectionError = .6,
        bool inboundWindow = false, bool teammateHasBall = false, bool outOfBounds = false, bool defensiveReset = false, bool ballNearHands = false, HandlerRead handler = default, CourtPoint? passer = null,
        bool deepView = false, bool frontView = false, NbaOffenseFrame observation = default,
        ThrowIn throwIn = ThrowIn.Ours)
    {
        if (AllGoalsFinished) return new(NbaAutopilotAction.Wait, "", "Selected shooting goals completed.");
        if (!double.IsFinite(ballHandSignal)) ballHandSignal = 0;
        if (phase != NbaAutopilotPhase.OurBall || clock is null or <= 0 or >= 24 || inbound ||
            me is not { Out: <= 30 } || seconds <= _observedAt ||
            (_previousOffense is { } last && (last - me.Value).Length > 10))
        {
            _creation.Reset();
            _motion.Clear();
            _momentum.Reset();
        }
        bool carom = phase == NbaAutopilotPhase.TheirBall && clock == 24 && cue == DefensiveCue.Carom &&
            !defensiveReset && !inbound && !inboundWindow;
        if (phase != NbaAutopilotPhase.TheirBall || (!carom && clock is not (> 0 and < 24)) || inbound)
            _defense.Reset();
        if (phase != NbaAutopilotPhase.OurBall || clock is null or <= 0 or 24)
            _lastPossession = double.NegativeInfinity;
        else if (hudMine || ballHandSignal != 0)
            _lastPossession = seconds;
        bool hasBall = hudMine || ballHandSignal != 0 || seconds - _lastPossession is >= 0 and <= .45;
        // A is also a pass. A lost wrist or a misread name must never authorize
        // another call after a catch. This latch does not authorize a shot.
        bool defense = !outOfBounds && (defensiveReset || carom ||
            (phase == NbaAutopilotPhase.TheirBall && clock is > 0 and < 24));
        if (defense && !_onDefense)
            _recoverUntil = defensiveReset || _wasOnOffense || _inboundSent ? seconds + 1.5 : 0;
        if (defense || outOfBounds) _wasOnOffense = false;
        else if (phase == NbaAutopilotPhase.OurBall) _wasOnOffense = true;
        _onDefense = defense;
        if (defense)
        {
            _received = false;
            _lastPassCall = _possibleCatchUntil = double.NegativeInfinity;
        }
        if (phase == NbaAutopilotPhase.OurBall && clock is > 0)
        {
            if (hudMine || ballHandSignal != 0) _received = true;
            // A dark patch at a wrist or one missing name pauses a due call.
            // Keep the deadline so it fires when the observation clears.
            if (ballNearHands) _possibleCatchUntil = seconds + .25;
        }
        // Possession grace can bridge a missed wrist for movement, never for LB.
        if (!hudMine && ballHandSignal == 0) observation = observation with { BlockScreen = true };
        _coast = default;
        var choice = PlanMovement(seconds, phase, hasBall, ballHandSignal, clock, me, others,
            rematchPromptVisible, inbound, movement, cue, moves, projectionError, inboundWindow, outOfBounds, defensiveReset, handler, passer, deepView, frontView, observation, throwIn);
        if (me is { } position && phase == NbaAutopilotPhase.OurBall && !outOfBounds &&
            choice.Action is NbaAutopilotAction.BringUp or NbaAutopilotAction.MoveToSpot or NbaAutopilotAction.GetOpen)
            choice = StayInBounds(choice, position, position + _coast);
        _momentum.Sent(seconds, choice);

        // Queue both presses with the sprint. Studio releases only A between
        // them, independent of how long the next pose takes.
        if (choice.PressInbound)
        {
            _received = false;
            _possibleCatchUntil = _lastPossession = double.NegativeInfinity;
            _lastPassCall = seconds + InboundTapMs / 1000.0 + .020;
            return choice with { PressCallForPass = true, RepeatTap = true };
        }

        if (hasBall || PassCallsBlockedByCatch || choice.PressAdvanceMenu || choice.TriggerAutoGreen || choice.Move != null)
            return choice;

        // Keep the second edge queued across fresh poses during the A-up gap.
        if (seconds < _possibleCatchUntil) return choice;
        // One call only. A second A could arrive with the pass and give the ball away.
        if (choice.Action == NbaAutopilotAction.GetOpen && throwIn == ThrowIn.CallTeammate)
        {
            _lastPassCall = seconds;
            return choice with { PressCallForPass = true, Reason = "Calling for a teammate's throw-in." };
        }
        if (choice.Action == NbaAutopilotAction.BringUp && seconds - _lastInboundPass is >= 0 and <= .21)
            return choice with { RepeatTap = true };
        // A also passes the ball. Unknown ownership never authorizes a tap.
        // Keep the deadline pending through a blocked lane or missing label.
        bool live = phase == NbaAutopilotPhase.OurBall && clock is > 0 and < 24;
        if (!live || outOfBounds || !teammateHasBall || !CallDue(seconds)) return choice;
        if (!_dontPass && (choice.Action is not (NbaAutopilotAction.BringUp or NbaAutopilotAction.GetOpen) ||
            (passer is { } from && (me is not { } at || !NbaPassingLane.Open(from, at, others)))))
            return choice;

        _lastPassCall = seconds;
        ReturnCalls++;
        return choice with { PressCallForPass = true, Reason = $"Calling for the ball. {choice.Reason}" };
    }

    private static NbaAutopilotDecision StayInBounds(NbaAutopilotDecision choice, CourtPoint position, CourtPoint ahead)
    {
        // Brake before a baseline or sideline, including while the return
        // timer is running. Judge the place where the player comes to rest. By the
        // time the feet are near the line it is too late to stop, and a push
        // back held until they return carries the player across the corner.
        // Preserve the component parallel to the boundary.
        double x = choice.StickX, y = choice.StickY;
        double sideRoom = 25 - Math.Abs(ahead.Across);
        if (sideRoom < 3 && x * ahead.Across > 0)
        {
            bool corner = choice.GoalKind == NbaThreePointGoal.Kind && choice.Target is { Out: <= 10 } target &&
                Math.Abs(target.Across) >= 22;
            double cap = corner ? Math.Clamp((sideRoom - 1.05) / 1.25, 0, 1)
                : Math.Clamp((sideRoom - 1.5) / 1.5, 0, 1);
            x = choice.GoalKind == NbaThreePointGoal.Kind
                ? Math.CopySign(Math.Min(Math.Abs(x), cap), x) : x * cap;
        }
        if (sideRoom < .75) x = -Math.Sign(ahead.Across) * .45;
        if (ahead.Out < 3 && y > 0) y *= Math.Clamp(ahead.Out / 3, 0, 1);
        if (ahead.Out < -1) y = Math.Min(-.45, y);
        if (position.Out > 86 && y < 0) y = 0;
        bool cornerRun = choice.GoalKind == NbaThreePointGoal.Kind && choice.Target.HasValue &&
            position.Out > 10 && sideRoom >= 4;
        return choice with { StickX = x, StickY = y, Sprint = choice.Sprint && (position.Out > 25 || cornerRun) && sideRoom >= 1.5 };
    }

    private NbaAutopilotDecision PlanMovement(double seconds, NbaAutopilotPhase phase, bool hasBall,
        double ballHandSignal, int? clock, CourtPoint? me, IReadOnlyList<CourtPoint> others,
        bool rematchPromptVisible, bool inbound, VisionMovementDecision? movement, DefensiveCue cue,
        NbaMoveFeedback moves, double projectionError, bool inboundWindow, bool outOfBounds, bool defensiveReset, HandlerRead handler, CourtPoint? passer, bool deepView, bool frontView, NbaOffenseFrame observation, ThrowIn throwIn)
    {
        if (rematchPromptVisible && AutoRematch && phase is NbaAutopilotPhase.Unknown or NbaAutopilotPhase.Stopped)
            return new(NbaAutopilotAction.AdvanceMenu, "", "Advancing past post-game menu.", PressAdvanceMenu: true);

        bool attacking = _attack.Update(seconds, phase, me);
        var previous = _previousOffense;
        double dt = seconds - _observedAt;
        _observedAt = seconds;
        _previousOffense = phase == NbaAutopilotPhase.OurBall && clock is > 0 and < 24 ? me : null;
        if (phase != NbaAutopilotPhase.OurBall || clock is null or <= 0 or 24)
            _backcourtUntil = 0;
        // The pass animation can outlast both the baseline pose and the right
        // clock. Keep sending forward + RT across the camera flip on fresh video.
        bool liveOffense = phase == NbaAutopilotPhase.OurBall && clock is > 0;
        bool reset = clock == 24 && (inbound || inboundWindow) && !liveOffense;
        bool turnover = _onDefense;
        if (rematchPromptVisible || outOfBounds || clock == 0)
            _lastOpponentClock = double.NegativeInfinity;
        else if (phase == NbaAutopilotPhase.TheirBall && clock > 0)
            _lastOpponentClock = seconds;
        if (outOfBounds || turnover || clock == 0 || seconds < _lastInboundPass || rematchPromptVisible)
        {
            _inboundSent = false;
            _returnUntil = _backcourtUntil = 0;
            _lastInboundWindow = double.NegativeInfinity;
        }
        else if (reset && phase != NbaAutopilotPhase.Unknown)
        {
            _lastInboundWindow = seconds;
            if (throwIn != ThrowIn.Ours)
            {
                // The defense has run back. Stay in reach until the clock starts with the catch.
                _inboundSent = false;
                _returnUntil = 0;
                return new(NbaAutopilotAction.GetOpen, ActiveGoalKind(), "Waiting for a teammate's throw-in.");
            }
            // A first tap can land before the inbound animation accepts it.
            // Retry once only with fresh baseline AND scoreboard evidence.
            if (inbound && (!_inboundSent || (inboundWindow && !_retriedInbound &&
                seconds - _lastInboundPass >= Math.Max(2, _callForPassIntervalSeconds))))
            {
                _retriedInbound = _inboundSent;
                _inboundSent = true;
                _lastInboundPass = seconds;
                _returnUntil = seconds + 3.5;
                _frontcourtSince = double.NaN;
                return new(NbaAutopilotAction.Inbound, ActiveGoalKind(), "Inbounding, sprinting and calling for the ball.",
                    StickY: 1, PressInbound: true, Sprint: true);
            }
        }
        else if (liveOffense)
        {
            // A teammate can inbound or recover a rebound between HUD samples.
            // Start the return on the clock flip even without a baseline pose.
            bool newPossession = seconds - _lastOpponentClock is >= 0 and <= 1.25;
            if (clock >= 22 && (newPossession || seconds - _lastInboundWindow is >= 0 and <= 2) &&
                (_inboundSent || me is null or { Out: > 30 }))
            {
                _returnUntil = Math.Max(_returnUntil, seconds + 3.25);
                _frontcourtSince = double.NaN;
            }
            _lastOpponentClock = _lastInboundWindow = double.NegativeInfinity;
            _inboundSent = false;
        }

        // Ignore a single bad projection of the near hoop during the cut.
        if (liveOffense && clock < 24 && (me is { Out: < 20 } || (me is null && frontView)))
            _returnUntil = _backcourtUntil = 0;
        if (seconds < _returnUntil && liveOffense && clock < 24 && me is { Out: >= 0 and <= 30 })
        {
            if (double.IsNaN(_frontcourtSince)) _frontcourtSince = seconds;
            if (ActiveGoalKind() == NbaThreePointGoal.Kind || seconds - _frontcourtSince >= .12)
                _returnUntil = _backcourtUntil = 0;
        }
        else _frontcourtSince = double.NaN;
        // The wide camera can hide the marker longer than the inbound
        // animation. Bridge only fresh, early-clock frames, never a video gap.
        bool hiddenReturn = _returnUntil > 0 && seconds < _returnUntil + 1.25 &&
            dt is > 0 and <= .35 && liveOffense && clock is >= 19 and < 24 && me is null;
        if (seconds < _returnUntil || hiddenReturn)
        {
            if (liveOffense && me is { Out: > 42 }) _backcourtUntil = seconds + .65;
            double x = liveOffense && me is { Out: > 30 } back ? Math.Clamp(-back.Across / 30, -.55, .55) : 0;
            if (!hasBall && passer is { } source && me is { Out: > 30 } receiver)
                x = NbaPassingLane.RunX(receiver, source, others);
            return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Sprinting after the inbound.",
                StickX: x, StickY: 1, Sprint: true);
        }

        if (outOfBounds || phase is NbaAutopilotPhase.Unknown or NbaAutopilotPhase.Stopped)
            return new(NbaAutopilotAction.Wait, "", "Ball is not in play.");

        if (_onDefense)
        {
            if (me is { Out: <= 30 }) _recoverUntil = 0;
            if (me is { Out: > 30 } deepCourt)
            {
                _recoverUntil = Math.Max(_recoverUntil, seconds + .4);
                double lateral = movement is { Tracked: true, ReleaseRequired: false, Target: not null } coverage
                    ? coverage.X : -deepCourt.Across / 27;
                return new(NbaAutopilotAction.Defend, "", "Recovering toward the assigned lane.",
                    Math.Clamp(lateral, -.65, .65), 1, Sprint: true);
            }
            if (me is null && seconds < _recoverUntil && movement is not { ReleaseRequired: true })
                return new(NbaAutopilotAction.Defend, "", "Sprinting back through the camera turn.",
                    StickY: 1, Sprint: true);
            return _defense.Decide(seconds, me, movement, defensiveReset ? DefensiveCue.None : cue, handler);
        }

        // The first live frame can still show 24. Only run on a tracked return
        // from deep court, never shoot, call or reach during a clock reset.
        if (clock == 24 && me is { Out: > 42 } deep)
        {
            if (phase == NbaAutopilotPhase.TheirBall &&
                movement is { Tracked: true, ReleaseRequired: false, Y: > .5 } recovery)
                return new(NbaAutopilotAction.Defend, "", "Recovering on defense.",
                    recovery.X, recovery.Y, Sprint: true);
            if (attacking)
                return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Running upcourt.",
                    Math.Clamp(-deep.Across / 30, -.55, .55), 1, Sprint: true);
        }
        if (clock is null or <= 0 or 24)
            return new(NbaAutopilotAction.Wait, "", "Waiting for the clock to restart.");

        if (me is not { } player || !double.IsFinite(player.Length))
        {
            // From the baseline the scoreboard covers the player completely.
            // A current distant hoop and live attack clock independently show
            // that running forward is safe, even after a missed inbound.
            if (deepView && liveOffense && clock < 24)
                return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Leaving the baseline under the scoreboard.",
                    StickY: 1, Sprint: true);
            if (clock is > 0 and < 24 && seconds < _backcourtUntil)
                return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Reacquiring in the backcourt.",
                    StickY: 1, Sprint: true);
            return new(NbaAutopilotAction.Wait, "", "Your player is not visible.");
        }
        _backcourtUntil = 0;
        // Clear the lane before settling, coasting, calling a move or shooting.
        // Do this even on the first frame after reacquiring the controlled player.
        if (_creation.Lines.InPaint(player, Math.Max(1, projectionError)))
        {
            _creation.Reset();
            _motion.Clear();
            bool side = _creation.Lines.SideExit(player);
            int direction = player.Across < 0 ? -1 : 1;
            bool mid = ActiveGoalKind() == NbaMidRangeGoal.Kind;
            CourtPoint exit = _creation.Lines.ShootingSpot(side
                ? new(direction * _creation.Lines.Lane(direction), Math.Max(0, player.Out))
                : new(player.Across, _creation.Lines.Top), mid);
            return new(hasBall ? NbaAutopilotAction.MoveToSpot : NbaAutopilotAction.GetOpen,
                ActiveGoalKind(), "Clearing the paint.", side ? direction : 0, side ? 0 : -1, Target: exit);
        }
        if (!attacking)
            return new(NbaAutopilotAction.Wait, "", "Waiting for the camera to settle.");
        if (player.Out > 30)
        {
            var (x, y) = NbaGoalSpotPicker.SteerToward(player, new(0, 24), 10);
            if (!hasBall && passer is { } source) x = NbaPassingLane.RunX(player, source, others);
            if (player.Out > 42 && Math.Abs(player.Across) < 22) _backcourtUntil = seconds + .65;
            return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Running upcourt.", StickX: x,
                StickY: Math.Max(.5, y), Sprint: true);
        }

        if (previous is { } prior && dt is > 0 and <= .35 && (prior - player).Length > 28 * dt + .75)
        {
            _creation.Reset();
            _motion.Clear();
            _momentum.Reset();
            if (player.Out < 0)
                return new(NbaAutopilotAction.MoveToSpot, ActiveGoalKind(), "Recovering from the baseline.",
                    StickX: -Math.Sign(player.Across) * .35, StickY: -.65);
            return new(NbaAutopilotAction.Wait, ActiveGoalKind(), "Rechecking position after a camera cut.");
        }
        // Fit speed through every recent position. The difference between two
        // readings swings by several ft/s when the marker wobbles by inches.
        while (_motion.TryPeek(out var old) && seconds - old.Time > (_motion.Count > 1 ? .22 : .35)) _motion.Dequeue();
        _motion.Enqueue((seconds, player));
        var velocity = NbaMomentum.Speed(_motion);
        _coast = _momentum.Coast(seconds, velocity);
        return _creation.Decide(seconds, ActiveGoalKind(), player, velocity, others, hasBall,
            Math.Sign(ballHandSignal), clock.Value, moves, projectionError, passer, observation, _coast);
    }

    private string ActiveGoalKind() => _selection switch
    {
        ShotSelection.MidRange => NbaMidRangeGoal.Kind,
        ShotSelection.ThreePoint => NbaThreePointGoal.Kind,
        _ => MidRangeDone < _goals.Goals[0].Amount ? NbaMidRangeGoal.Kind : NbaThreePointGoal.Kind
    };
}
