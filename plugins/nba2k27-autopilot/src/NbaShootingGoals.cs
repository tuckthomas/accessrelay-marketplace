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
    Inbound,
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
    CourtPoint? Target = null,
    bool PressInbound = false,
    bool Sprint = false);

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
        return seconds - _gained >= .55 && me is not null;
    }
}

internal enum ShotZone { OutsideCourt, Post, MidRange, ThreePoint }

internal static class OffensiveCourt
{
    internal static ShotZone Zone(CourtPoint point)
    {
        if (Math.Abs(point.Across) > 25 || point.Out is < -5.25 or > 88.75) return ShotZone.OutsideCourt;
        if (NbaMidRangeGoal.InKey(point)) return ShotZone.Post;
        return NbaMidRangeGoal.BeyondLine(point) ? ShotZone.ThreePoint : ShotZone.MidRange;
    }

    // Route around the expanded lane. Checking only the destination allows a cut
    // through the paint on the way from one wing to another.
    internal static CourtPoint Waypoint(CourtPoint at, CourtPoint target)
    {
        const double side = NbaMidRangeGoal.HalfLane + 3, top = NbaMidRangeGoal.FreeThrow + 3;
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
    private const double KeyClearance = 4.5;
    private const double Closest = 12, Farthest = 20, Spot = 19.5, Room = 4, Hurry = 4;
    internal static bool InKey(CourtPoint at, double margin = 0) =>
        Math.Abs(at.Across) <= HalfLane + margin && at.Out <= FreeThrow + margin;

    internal static bool Counts(NbaAutopilotMake make)
    {
        if (make.Points != 2 || make.PostShot || make.Feet is not (> 0 and <= 23.75)) return false;
        if (make.Release is { } at)
        {
            // Reconcile the projected direction with the actual banner distance.
            var reported = at.Unit() * make.Feet.Value;
            return InRange(at) && InRange(reported);
        }
        // Distance alone can rule out the entire key only beyond its farthest corner.
        return make.Feet * make.Feet > HalfLane * HalfLane + FreeThrow * FreeThrow;
    }

    internal static bool InRange(CourtPoint at) => OffensiveCourt.Zone(at) == ShotZone.MidRange;
    internal static bool BeyondLine(CourtPoint at) => at.Length > 23.75 || Math.Abs(at.Across) > 22;
    internal static bool SafeBand(CourtPoint at) => at.Length is >= Closest and <= Farthest && at.Out >= 0 && !InKey(at, KeyClearance) && !BeyondLine(at);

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
            : !InRange(me) || InKey(me, KeyClearance) ? new PlayOption("shootClose", "Inside or too close to the key.", .1) { Breaks = [Kind] }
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
    internal static bool InRange(CourtPoint at) => OffensiveCourt.Zone(at) == ShotZone.ThreePoint;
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
            if (Math.Abs(at.Across) > 22 || (radius < 22 && !NbaMidRangeGoal.SafeBand(at))) continue;
            double quality = .7 * Math.Min(1, Space(at, others) / 8) + .3 * Math.Max(0, 1 - (at - me).Length / 30);
            if (quality > best.Quality) best = (at, quality);
        }
        return best;
    }

    internal static (double StickX, double StickY) SteerToward(CourtPoint me, CourtPoint target, double settleRadius = 3.0)
    {
        var path = OffensiveCourt.Waypoint(me, target) - me;
        var stick = path.Unit() * Math.Min(1.0, path.Length / settleRadius);
        return (stick.Across, -stick.Out);
    }
}

/// <summary>Deterministic offline planner over GoalEngine + HUD OCR + BallHandSignal.
/// Uses no jersey colors and no defensive arrow.</summary>
internal sealed class NbaAutopilotPlanner
{
    private const double CallForPassIntervalSeconds = 1.0;
    private readonly GoalEngine _goals;
    private readonly NbaAttack _attack = new();
    private double? _inboundSince;
    private double _lastInboundPass = double.NegativeInfinity;
    private int _inboundAttempts;
    private double _returnUntil;
    private double _backcourtUntil;
    private CourtPoint? _previousOffense;
    private double _observedAt;
    private double _lastPassCall = double.NegativeInfinity;

    internal bool AutoRematch { get; set; }

    internal NbaAutopilotPlanner(
        int midRangeTarget = 600,
        int threePointTarget = 600,
        int midRangeDone = 0,
        int threePointDone = 0,
        bool autoRematch = true)
    {
        _goals = new GoalEngine([
            new PlayGoal(NbaMidRangeGoal.Kind, midRangeTarget, AcrossGames: true),
            new PlayGoal(NbaThreePointGoal.Kind, threePointTarget, AcrossGames: true),
        ]);
        if (midRangeDone > 0) _goals.Count(NbaMidRangeGoal.Kind, midRangeDone);
        if (threePointDone > 0) _goals.Count(NbaThreePointGoal.Kind, threePointDone);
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
        bool rematchPromptVisible = false,
        bool inbound = false,
        VisionMovementDecision? movement = null)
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
        if (inbound)
        {
            _inboundSince ??= seconds;
            bool pass = seconds - _inboundSince >= .45 && seconds - _lastInboundPass >= 1.25 && _inboundAttempts < 2;
            if (pass) { _lastInboundPass = seconds; _inboundAttempts++; }
            return new(NbaAutopilotAction.Inbound, "", pass ? "Passing the ball in." : "Waiting for the inbound pass.",
                PressInbound: pass);
        }
        if (phase == NbaAutopilotPhase.OurBall && clock is < 24 && _inboundSince.HasValue)
        {
            if (_inboundAttempts > 0 && seconds - _lastInboundPass <= 8)
            {
                _returnUntil = seconds + .75;
            }
            _inboundSince = null;
            _inboundAttempts = 0;
        }
        if (me != null || phase != NbaAutopilotPhase.OurBall || clock is null or 24) _returnUntil = 0;
        if (seconds < _returnUntil)
            return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Returning after the inbound.", StickY: 1,
                PressCallForPass: !hudMine && ballHandSignal == 0 && CallForPass(seconds), Sprint: true);
        if (clock != 24)
        {
            _inboundSince = null;
            _inboundAttempts = 0;
        }

        if (phase is NbaAutopilotPhase.Unknown or NbaAutopilotPhase.Stopped)
            return new(NbaAutopilotAction.Wait, "", "Ball is not in play.");

        if (clock == 24)
            return new(NbaAutopilotAction.Wait, "", "Waiting for the clock to restart.");

        if (phase == NbaAutopilotPhase.TheirBall)
            return movement is { Tracked: true, ReleaseRequired: false } guard
                ? new(NbaAutopilotAction.Defend, "", guard.Status, StickX: guard.X, StickY: guard.Y,
                    Sprint: guard.Sprint)
                : new(NbaAutopilotAction.Wait, "", movement?.Status ?? "Waiting for Lockdown Defender.");

        bool hasBall = hudMine || ballHandSignal != 0;
        if (me is not { } player)
        {
            if (clock is > 0 and < 24 && seconds < _backcourtUntil)
                return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Reacquiring in the backcourt.",
                    StickY: 1, PressCallForPass: !hasBall && CallForPass(seconds), Sprint: true);
            return new(NbaAutopilotAction.Wait, "", "Your player is not visible.");
        }
        _backcourtUntil = 0;
        if (!attacking)
            return new(NbaAutopilotAction.Wait, "", "Waiting for the camera to settle.");
        // Project a short stopping distance. Do not extrapolate across camera cuts.
        if (previous is { } prior && dt is > .015 and <= .35 && player.Out > 0 &&
            !NbaMidRangeGoal.InKey(player, 3) && (prior - player).Length < 10)
        {
            var delta = player - prior;
            var coast = delta.Unit() * Math.Min(7, delta.Length * .32 / dt);
            if (coast.Length > 1 && NbaMidRangeGoal.InKey(player + coast, 4.5) &&
                (player + coast).Length < player.Length)
            {
                var brake = coast.Unit() * Math.Min(.75, coast.Length / 6);
                return new(hasBall ? NbaAutopilotAction.MoveToSpot : NbaAutopilotAction.GetOpen, ActiveGoalKind(),
                    "Slowing before the key.", StickX: -brake.Across, StickY: brake.Out);
            }
        }
        if (player.Out > 30)
        {
            var (x, y) = NbaGoalSpotPicker.SteerToward(player, new(0, 24), 10);
            if (player.Out > 42 && Math.Abs(player.Across) < 22) _backcourtUntil = seconds + .65;
            return new(NbaAutopilotAction.BringUp, ActiveGoalKind(), "Running upcourt.", StickX: x, StickY: y,
                PressCallForPass: !hasBall && CallForPass(seconds), Sprint: player.Out > 42);
        }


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
            var (gx, gy) = NbaGoalSpotPicker.SteerToward(player, openSpot, 7);
            bool callPass = CallForPass(seconds);
            return new(NbaAutopilotAction.GetOpen, goalKind, choice.Option.Reason,
                StickX: gx, StickY: gy, PressCallForPass: callPass, Target: openSpot);
        }

        if (target is { } moveSpot)
        {
            var (mx, my) = NbaGoalSpotPicker.SteerToward(player, moveSpot, 7);
            return new(NbaAutopilotAction.MoveToSpot, goalKind, choice.Option.Reason,
                StickX: mx, StickY: my, Target: moveSpot);
        }

        return new(NbaAutopilotAction.Wait, goalKind, choice.Option.Reason);
    }

    private bool CallForPass(double seconds)
    {
        if (seconds - _lastPassCall < CallForPassIntervalSeconds) return false;
        _lastPassCall = seconds;
        return true;
    }

    private string ActiveGoalKind() =>
        _goals.Progress(NbaMidRangeGoal.Kind) < (_goals.Goals[0].Amount ?? int.MaxValue)
            ? NbaMidRangeGoal.Kind
            : NbaThreePointGoal.Kind;
}
