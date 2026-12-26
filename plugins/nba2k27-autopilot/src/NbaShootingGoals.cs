using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Street Kings defense mode. Neither option relies on jersey colors or the defensive arrow.</summary>
internal enum NbaAutopilotDefenseMode
{
    /// <summary>Drift toward a fixed paint/high-post spot for fast possessions and zero teammate confusion.</summary>
    SagZone,
    /// <summary>Shade the opponent holding the ball (identified by floor name tag or ball signal).</summary>
    BallHandler,
}

internal enum NbaAutopilotAction
{
    Wait,
    BringUp,
    GetOpen,
    MoveToSpot,
    SettleAndShoot,
    Defend,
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
    CourtPoint? Target = null);

/// <summary>Tracks when the camera has flipped after a rebound or steal so shots never target the wrong hoop.</summary>
internal sealed class NbaAttack
{
    private const double Far = 30, Longest = 6;
    private double? _gained;
    private bool _turned;

    internal bool Update(double seconds, NbaAutopilotPhase phase, CourtPoint? me)
    {
        if (phase == NbaAutopilotPhase.TheirBall) (_gained, _turned) = (null, false);
        if (phase != NbaAutopilotPhase.OurBall) return false;
        _gained ??= seconds;
        _turned |= me is { Length: > Far } || seconds - _gained > Longest;
        return _turned;
    }
}

internal static class NbaMidRangeGoal
{
    internal const string Kind = "nba.midRange";
    internal const double Nearest = 10;
    private const double Closest = 12, Farthest = 20, Spot = 15, Room = 4, Hurry = 4;

    internal static bool Counts(NbaAutopilotMake make) => make is { Points: 2, Feet: >= Nearest };
    internal static bool InRange(CourtPoint at) => at.Length >= Nearest && !BeyondLine(at);
    internal static bool BeyondLine(CourtPoint at) => at.Length > 23.75 || Math.Abs(at.Across) > 22;
    internal static bool SafeBand(CourtPoint at) => at.Length is >= Closest and <= Farthest && !BeyondLine(at);

    internal static (CourtPoint At, double Quality) BestSpot(CourtPoint me, IReadOnlyList<CourtPoint> others) =>
        NbaGoalSpotPicker.Best(me, others, Spot, -75, 75, 15);

    internal static (PlayOption Option, CourtPoint? Target)[] Options(
        NbaAutopilotPhase phase, bool hasBall, int? clock, CourtPoint me, IReadOnlyList<CourtPoint> others)
    {
        var (spot, quality) = BestSpot(me, others);
        if (!hasBall)
            return [(Helps("getOpen", "A teammate has the ball. Get open in mid-range.", .4), spot)];

        double room = NbaGoalSpotPicker.Space(me, others);
        bool sure = SafeBand(me), open = room >= Room, late = clock <= Hurry;
        var shot = BeyondLine(me) ? new PlayOption("shootThree", "Beyond the three-point line.", .1) { Breaks = [Kind] }
            : !InRange(me) ? new PlayOption("shootClose", "Too close to the basket.", .1) { Breaks = [Kind] }
            : Helps("shootMidRange",
                late ? "Shot clock expiring in mid-range." : !sure ? "Near edge of mid-range." : open ? "Open in mid-range." : "Defender nearby.",
                late ? 1.0 : open && sure ? .7 + .3 * Fit(me) : .2);
        return [(shot, null), (Helps("moveToMidRange", "Move to an open mid-range spot.", .3 + .3 * quality), spot)];
    }

    private static PlayOption Helps(string id, string reason, double help) =>
        new(id, reason) { Helps = new Dictionary<string, double> { [Kind] = help } };

    private static double Fit(CourtPoint at) => Math.Clamp(1 - Math.Abs(at.Length - Spot) / 9, 0, 1);
}

internal static class NbaThreePointGoal
{
    internal const string Kind = "nba.threePoint";
    private const double Spot = 25.5, SafeMin = 24.5, SafeMax = 27.5, Room = 4, Hurry = 4;

    internal static bool Counts(NbaAutopilotMake make) => make.Points == 3;
    internal static bool InRange(CourtPoint at) => NbaMidRangeGoal.BeyondLine(at);
    internal static bool SafeBand(CourtPoint at) => InRange(at) && at.Length is >= SafeMin and <= SafeMax;

    internal static (CourtPoint At, double Quality) BestSpot(CourtPoint me, IReadOnlyList<CourtPoint> others) =>
        NbaGoalSpotPicker.Best(me, others, Spot, -75, 75, 15);

    internal static (PlayOption Option, CourtPoint? Target)[] Options(
        NbaAutopilotPhase phase, bool hasBall, int? clock, CourtPoint me, IReadOnlyList<CourtPoint> others)
    {
        var (spot, quality) = BestSpot(me, others);
        if (!hasBall)
            return [(Helps("getOpen", "A teammate has the ball. Space to the three-point line.", .4), spot)];

        double room = NbaGoalSpotPicker.Space(me, others);
        bool sure = SafeBand(me), open = room >= Room, late = clock <= Hurry;
        var shot = !InRange(me) ? new PlayOption("shootTwo", "Inside the three-point line.", .1) { Breaks = [Kind] }
            : Helps("shootThree",
                late ? "Shot clock expiring beyond the arc." : !sure ? "Near the three-point line edge." : open ? "Open beyond the arc." : "Defender nearby.",
                late ? 1.0 : open && sure ? .7 + .3 * Fit(me) : .2);
        return [(shot, null), (Helps("moveToThree", "Move to an open three-point spot.", .3 + .3 * quality), spot)];
    }

    private static PlayOption Helps(string id, string reason, double help) =>
        new(id, reason) { Helps = new Dictionary<string, double> { [Kind] = help } };

    private static double Fit(CourtPoint at) => Math.Clamp(1 - Math.Abs(at.Length - Spot) / 6, 0, 1);
}

internal static class NbaGoalSpotPicker
{
    internal static double Space(CourtPoint at, IReadOnlyList<CourtPoint> others) =>
        others.Count == 0 ? 20 : others.Min(o => (o - at).Length);

    internal static (CourtPoint At, double Quality) Best(
        CourtPoint me, IReadOnlyList<CourtPoint> others, double radius, int minAngle, int maxAngle, int step)
    {
        (CourtPoint At, double Quality) best = (new(0, radius), double.NegativeInfinity);
        for (int angle = minAngle; angle <= maxAngle; angle += step)
        {
            double a = angle * Math.PI / 180.0;
            var at = new CourtPoint(Math.Sin(a), Math.Cos(a)) * radius;
            double quality = .7 * Math.Min(1, Space(at, others) / 8) + .3 * Math.Max(0, 1 - (at - me).Length / 30);
            if (quality > best.Quality) best = (at, quality);
        }
        return best;
    }

    internal static (double StickX, double StickY) SteerToward(CourtPoint me, CourtPoint target, double settleRadius = 3.0)
    {
        var path = target - me;
        var stick = path.Unit() * Math.Min(1.0, path.Length / settleRadius);
        return (stick.Across, -stick.Out);
    }
}

/// <summary>Deterministic offline planner over GoalEngine + HUD OCR + BallHandSignal.
/// Uses no jersey colors and no defensive arrow.</summary>
internal sealed class NbaAutopilotPlanner
{
    private const double OcclusionGraceSeconds = 0.4;
    private const double CallForPassIntervalSeconds = 1.0;
    private static readonly CourtPoint SagAnchor = new(0, 10);

    private readonly GoalEngine _goals;
    private readonly NbaAttack _attack = new();
    private CourtPoint? _lastMe;
    private double _lastMeSeen = double.NegativeInfinity;
    private double _lastPassCall = double.NegativeInfinity;

    internal NbaAutopilotDefenseMode DefenseMode { get; set; }
    internal bool AutoRematch { get; set; }

    internal NbaAutopilotPlanner(
        int midRangeTarget = 600,
        int threePointTarget = 600,
        int midRangeDone = 0,
        int threePointDone = 0,
        NbaAutopilotDefenseMode defenseMode = NbaAutopilotDefenseMode.SagZone,
        bool autoRematch = true)
    {
        _goals = new GoalEngine([
            new PlayGoal(NbaMidRangeGoal.Kind, midRangeTarget, AcrossGames: true),
            new PlayGoal(NbaThreePointGoal.Kind, threePointTarget, AcrossGames: true),
        ]);
        if (midRangeDone > 0) _goals.Count(NbaMidRangeGoal.Kind, midRangeDone);
        if (threePointDone > 0) _goals.Count(NbaThreePointGoal.Kind, threePointDone);
        DefenseMode = defenseMode;
        AutoRematch = autoRematch;
    }

    internal int MidRangeDone => _goals.Progress(NbaMidRangeGoal.Kind);
    internal int ThreePointDone => _goals.Progress(NbaThreePointGoal.Kind);
    internal bool AllGoalsFinished => _goals.Finished;

    internal void RecordMake(NbaAutopilotMake make)
    {
        if (NbaMidRangeGoal.Counts(make)) _goals.Count(NbaMidRangeGoal.Kind);
        else if (NbaThreePointGoal.Counts(make)) _goals.Count(NbaThreePointGoal.Kind);
    }

    internal NbaAutopilotDecision Decide(
        double seconds,
        NbaAutopilotPhase phase,
        bool hudMine,
        double ballHandSignal,
        int? clock,
        CourtPoint? me,
        IReadOnlyList<CourtPoint> others,
        CourtPoint? ballHandler = null,
        bool rematchPromptVisible = false)
    {
        if (rematchPromptVisible && AutoRematch && phase is NbaAutopilotPhase.Unknown or NbaAutopilotPhase.Stopped)
            return new(NbaAutopilotAction.AdvanceMenu, "", "Advancing past post-game menu.", PressAdvanceMenu: true);

        if (me is { } visible)
        {
            _lastMe = visible;
            _lastMeSeen = seconds;
        }
        CourtPoint? trackedMe = me ?? (_lastMe is { } cached && seconds - _lastMeSeen <= OcclusionGraceSeconds ? cached : null);

        if (phase is NbaAutopilotPhase.Unknown or NbaAutopilotPhase.Stopped)
            return new(NbaAutopilotAction.Wait, "", "Ball is not in play.");

        if (phase == NbaAutopilotPhase.TheirBall)
        {
            _attack.Update(seconds, phase, trackedMe);
            if (trackedMe is null)
                return new(NbaAutopilotAction.Defend, "", "Defense: player temporarily hidden.");
            var anchor = DefenseMode == NbaAutopilotDefenseMode.BallHandler && ballHandler is { } handler
                ? handler.Unit() * Math.Max(4.0, handler.Length - 5.0)
                : SagAnchor;
            var (dx, dy) = NbaGoalSpotPicker.SteerToward(trackedMe.Value, anchor);
            string reason = DefenseMode == NbaAutopilotDefenseMode.BallHandler && ballHandler is not null
                ? "Shading opponent ball-handler (no jerseys or arrow)."
                : "Holding sag/paint zone for fast possessions (no jerseys or arrow).";
            return new(NbaAutopilotAction.Defend, "", reason, StickX: dx, StickY: dy, Target: anchor);
        }

        if (trackedMe is not { } player)
            return new(NbaAutopilotAction.Wait, "", "Your player is not visible.");

        bool attacking = _attack.Update(seconds, phase, player);
        if (!attacking)
            return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Bringing ball upcourt before shooting.", StickX: 0, StickY: 1);

        // Fuse 2 Hz HUD name-label check with ~12-15 Hz BallHandSignal wrist/ball check.
        bool hasBall = hudMine || ballHandSignal != 0;
        string goalKind = ActiveGoalKind();
        var candidates = goalKind == NbaThreePointGoal.Kind
            ? NbaThreePointGoal.Options(phase, hasBall, clock, player, others)
            : NbaMidRangeGoal.Options(phase, hasBall, clock, player, others);

        var choice = _goals.Choose(candidates.Select(c => c.Option).ToArray());
        if (choice is null)
            return new(NbaAutopilotAction.Wait, goalKind, "No valid action available.");

        var target = candidates.First(c => c.Option.Id == choice.Option.Id).Target;
        if (choice.Option.Id is "shootMidRange" or "shootThree")
            return new(NbaAutopilotAction.SettleAndShoot, goalKind, choice.Option.Reason, StickX: 0, StickY: 0, TriggerAutoGreen: true);

        if (choice.Option.Id == "getOpen" && target is { } openSpot)
        {
            var (gx, gy) = NbaGoalSpotPicker.SteerToward(player, openSpot);
            bool callPass = seconds - _lastPassCall >= CallForPassIntervalSeconds;
            if (callPass) _lastPassCall = seconds;
            return new(NbaAutopilotAction.GetOpen, goalKind, choice.Option.Reason,
                StickX: gx, StickY: gy, PressCallForPass: callPass, Target: openSpot);
        }

        if (target is { } moveSpot)
        {
            var (mx, my) = NbaGoalSpotPicker.SteerToward(player, moveSpot);
            return new(NbaAutopilotAction.MoveToSpot, goalKind, choice.Option.Reason,
                StickX: mx, StickY: my, Target: moveSpot);
        }

        return new(NbaAutopilotAction.Wait, goalKind, choice.Option.Reason);
    }

    private string ActiveGoalKind() =>
        _goals.Progress(NbaMidRangeGoal.Kind) < (_goals.Goals[0].Amount ?? int.MaxValue)
            ? NbaMidRangeGoal.Kind
            : NbaThreePointGoal.Kind;
}
