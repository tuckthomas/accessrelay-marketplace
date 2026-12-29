namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed class NbaShotCreation(ShotCreationSettings options)
{
    private readonly NbaCourtRead _read = new();
    private readonly NbaBallScreen _screen = new(options);
    internal CourtPoint? Corner { get; private set; }
    internal bool ScreenActive => _screen.Active;
    internal bool TallerDefender => _read.TallerDefender;
    internal double? PlayerHeightFt => _read.PlayerHeightFt;
    internal bool WithinRange(string goal, CourtPoint point) => point.Length <= options.Limit(goal);
    internal MovePerformance Performance { get; set; } = new();
    internal NbaCourtLines Lines { get; set; }
    internal bool VerifyCoverage { get; set; }
    internal NbaCourtRead.Body? Defender => _read.Defender;
    internal double Gap(CourtPoint at) => _read.Gap(at, 0);
    internal NbaMoveRequest? Pending => _pending;
    private CourtPoint? _route;
    private CourtPoint? _cutFrom;
    private double _cutStarted;
    private bool _hadBall;
    private int _possession;
    private int _moves;
    private long _sequence;
    private NbaMoveRequest? _pending;
    private double _issuedAt;
    private double _observeUntil;
    private bool _usedStop;
    private string? _goal;
    private double _cornerClear;
    private double _cornerArrival = double.NaN;
    private bool _leaveCorner;
    private double Horizon => options.PredictionMs / 1000.0;

    internal void Reset()
    {
        _read.Reset();
        _screen.Reset();
        Corner = null;
        _route = null;
        _cutFrom = null;
        _pending = null;
        _moves = 0;
        _observeUntil = 0;
        _hadBall = _usedStop = false;
        _cornerArrival = double.NaN;
        _leaveCorner = false;
        _goal = null;
    }

    internal NbaAutopilotDecision Decide(double now, string goal, CourtPoint at, CourtPoint velocity,
        IReadOnlyList<CourtPoint> others, bool hasBall, int hand, int clock, NbaMoveFeedback moves, double error,
        CourtPoint? passer = null, NbaOffenseFrame observation = default, CourtPoint? momentum = null)
    {
        if (goal != _goal || hasBall != _hadBall)
        {
            Reset();
            _goal = goal;
            _hadBall = hasBall;
            if (hasBall) _possession++;
        }
        _read.Observe(now, at, velocity, others, observation.OwnHeightFt, observation.Heights);
        if (_pending is { } pending)
        {
            if (moves.CancelledSequence == pending.Sequence || now - _issuedAt > 2)
            {
                _pending = null;
                _moves = options.MaxMoves;
                return new(NbaAutopilotAction.Wait, goal, "Move cancelled or overdue. Rechecking the floor.");
            }
            if (moves.CompletedSequence != pending.Sequence)
                return new(NbaAutopilotAction.Wait, goal, $"Waiting for {pending.File} to finish.");
            _pending = null;
            _route = null;
            // A finished script can precede the end of the on-court animation.
            _observeUntil = now + (pending.QuickStop ? 0 : .18);
            // Discard the predicted landing. Only a fresh observation can authorize the next input.
            return new(NbaAutopilotAction.Wait, goal, WithinRange(goal, at) && Lines.Eligible(goal, at, error)
                ? "Move complete. Checking balance and separation." : "Landing outside the selected zone.");
        }

        double speed = velocity.Length;
        var coast = momentum ?? velocity * NbaMomentum.Release;
        var stop = at + coast;
        double margin = error + Math.Min(1.2, speed * .055);
        bool legal = Lines.Eligible(goal, at, margin);
        bool safeStop = WithinRange(goal, stop) && Lines.Eligible(goal, stop, margin);
        bool three = goal == NbaThreePointGoal.Kind;
        // A taller closing defender can reach the release after the initial
        // stop. Check the extra travel only for a confirmed size disadvantage.
        double lookahead = TallerDefender ? Math.Min(1, Horizon + .2) : Horizon;
        double gap = _read.Gap(stop, lookahead);
        bool open = gap >= options.SeparationFt;
        bool urgent = clock <= options.UrgencySeconds;
        bool balanced = speed <= 3;
        bool inRange = WithinRange(goal, at);
        bool atCorner = three && Lines.InCorner(at);
        bool cornerShot = atCorner || three && Lines.InCorner(stop);
        bool feetClear = !cornerShot || observation.Feet.Clear(Lines, at, coast);
        // Do not keep nudging against a defender or a hidden stripe. If the
        // stance cannot be confirmed, find a wing for this possession.
        if (!atCorner || !hasBall || Math.Abs(at.Across) < 21) _cornerArrival = double.NaN;
        else if (double.IsNaN(_cornerArrival)) _cornerArrival = now;
        else if (now - _cornerArrival >= 2.5 && !feetClear) _leaveCorner = true;
        bool useCorners = options.CornerThreePreference > 0 && !_leaveCorner;
        if (!useCorners) Corner = null;
        bool ready = inRange && legal && safeStop && balanced &&
            (!cornerShot || options.CornerThreePreference > 0 && feetClear);
        // Keep an established corner run through a momentary opening on the
        // wing. A catch, a blocked corner or a short clock can change the plan.
        bool runningCorner = !urgent && Corner is { } prior && (at - prior).Length > 2 &&
            (stop - prior).Length > 1.5 && _read.Gap(prior, Horizon) >= Math.Max(6, options.SeparationFt);
        if (clock <= 6 || urgent || !hasBall || observation.BlockScreen || open) _screen.Cancel();
        // The pose model can merge a defender with the shooter. A clear view
        // of distant players alone does not prove the release is open.
        bool blind = VerifyCoverage && hasBall && goal == NbaMidRangeGoal.Kind && options.CreateSpace &&
            options.AvoidContestedShots && !urgent && _read.Gap(at, 0) > 10;
        if (blind && legal && safeStop && balanced && !_cutFrom.HasValue)
        {
            _cutFrom = at;
            _cutStarted = now;
            _route = null;
        }
        // Require observed lateral travel, never count requested stick time as
        // distance. Bound the attempt if contact or a screen stops movement.
        bool cut = blind && _cutFrom is { } start && now - _cutStarted < 1.6 &&
            Lateral(start, at) < Math.Min(3.5, options.SeparationFt * .75);
        if (cut) open = false;
        bool preferred = PreferenceCost(goal, at) == 0;
        bool take = clock <= Math.Min(2, options.UrgencySeconds) || ((options.ShootWhenOpen || preferred || urgent) &&
            (open || (!options.AvoidContestedShots && gap >= 1.5)));
        if (hasBall && !runningCorner && ready && take && (now >= _observeUntil || others.Count > 0 || urgent))
        {
            Corner = null;
            return new(NbaAutopilotAction.SettleAndShoot, goal,
                urgent ? "Taking a legal pull-up before the buzzer." : "Balanced pull-up at the current opening.",
                TriggerAutoGreen: true);
        }

        if (now < _observeUntil && !urgent)
            return new(NbaAutopilotAction.Wait, goal, "Reading the defender after the move.");

        if (atCorner && useCorners && hasBall && balanced && (open || urgent) &&
            Math.Abs(at.Across) >= 21 && (!feetClear || !legal || !safeStop || !inRange))
        {
            var pocket = CornerSpot(Math.Sign(at.Across));
            if (Lines.Eligible(goal, pocket, error))
            {
                // Correct across the line, not toward the rim. A tiny stick
                // value disappears in the controller deadzone. Center as soon
                // as movement already in flight will reach the pocket.
                double dx = pocket.Across - stop.Across;
                double x = Math.Abs(dx) < .18 || dx * (pocket.Across - at.Across) <= 0
                    ? 0 : Math.CopySign(Math.Clamp(Math.Abs(dx) / 3.5, .26, .55), dx);
                double y = !inRange || stop.Out < -3 ? Math.Clamp((stop.Out - pocket.Out) / 4, -.55, .55) : 0;
                return new(NbaAutopilotAction.MoveToSpot, goal, "Setting both feet behind the corner line.",
                    x, y, Target: pocket);
            }
        }

        if (hasBall && !runningCorner && !balanced && legal && !_usedStop && options.QuickStop && moves.QuickStopAvailable &&
            hand != 0 && clock > 1 && _read.Gap(at, lookahead) >= options.SeparationFt &&
            (!safeStop || !open || coast.Length > 2))
        {
            var landing = at + velocity * .065;
            if ((!three || useCorners || !Lines.InCorner(landing)) &&
                WithinRange(goal, landing) && Lines.Eligible(goal, landing, margin) &&
                _read.Gap(landing, lookahead) >= options.SeparationFt)
            {
                _screen.Cancel();
                _usedStop = true;
                return Request(now, goal, "auto-quick-stop", hand, -hand, landing);
            }
        }
        if (!balanced && Lines.InPaint(stop, margin + .75))
        {
            // Brake before momentum carries a drive across a lane line.
            bool side = Lines.SideExit(at);
            return new(hasBall ? NbaAutopilotAction.MoveToSpot : NbaAutopilotAction.GetOpen,
                goal, "Braking outside the paint.", side ? Math.Sign(at.Across) * .7 : 0, side ? 0 : -.7);
        }
        if (hasBall && !runningCorner && !balanced && safeStop && (open || urgent) && (!cornerShot || useCorners))
            return new(NbaAutopilotAction.MoveToSpot, goal, "Coasting into the opening.", Target: stop);

        // Do not launch a deep three just because we entered the frontcourt.
        // Approach the arc while it is clear, braking before crossing the line.
        if (three && hasBall && !runningCorner && legal && open && !inRange)
        {
            var arc = options.WithinLimit(goal, Lines.ShootingSpot(at, false));
            if ((useCorners || !Lines.InCorner(arc)) && Lines.Eligible(goal, arc, error) && _read.Gap(arc, lookahead) >= options.SeparationFt)
            {
                var stickToArc = (arc - at).Unit() * Math.Clamp(
                    ((arc - at).Length + velocity.Dot(at.Unit()) * .28) / 4, balanced ? .3 : 0, 1);
                return new(NbaAutopilotAction.MoveToSpot, goal, "Approaching the open three-point line.",
                    stickToArc.Across, -stickToArc.Out, Target: arc);
            }
        }
        if (three && hasBall && !runningCorner && !balanced && !urgent && inRange && legal && open && !safeStop && velocity.Dot(at) < 0)
            return new(NbaAutopilotAction.MoveToSpot, goal, "Braking behind the three-point line.", Target: at);

        // One misplaced body must not send a player who is nearly there to the
        // other side of the court, and a short clock is no reason to leave.
        var held = three && hasBall && Corner is { } near && (near - at).Length < 12 ? Corner : null;
        Corner = three && useCorners && (!urgent || held.HasValue)
            ? PickCorner(at, error, clock, hasBall ? null : passer, others) : null;
        if (held is not { } spot || (Corner is { } chosen && chosen.Across * spot.Across > 0)) _cornerClear = now;
        else if (urgent) Corner = null;
        else if (now - _cornerClear < .5) Corner = spot;

        // Rank the best open corner alongside wings and the top of the arc.
        // Keep an established cut stable instead of rolling a die per frame.
        CourtPoint? route = null;
        if (Corner is { } candidate && options.CornerThreePreference < 100 && !runningCorner && !held.HasValue)
        {
            // Compare destinations at rest. The current sprint margin can be
            // wider than every proposed arc spot, unfairly forcing a corner.
            route = PickRoute(goal, at, stop, error, clock, hasBall ? null : passer, others, null, candidate);
            if (route != candidate) Corner = null;
        }
        if (hasBall && !open && !urgent && clock > 6 && !observation.BlockScreen &&
            options.CreateSpace && options.UseScreens && !cut)
        {
            bool callPick = _moves == 0 && speed <= 7 && Lines.Clearance(goal, at) >= -2 && _read.Defender is { } guard &&
                (guard.Position + guard.Velocity * lookahead - at).Length <= options.SeparationFt + 1.5 &&
                (TallerDefender || others.Count >= 2 || guard.Samples >= 6) &&
                (Corner is not { } corner || TallerDefender || _read.Congestion(at, Lines.Waypoint(at, corner)) > 1);
            if (_screen.Plan(now, goal, at, _read, Lines, error + .15, callPick, observation.RingOnly) is { } pick)
                return pick;
        }
        else _screen.Cancel();

        if (!Corner.HasValue && hasBall && !open && hand != 0 && !urgent && options.CreateSpace && options.UseDribbleMoves &&
            moves.DribblesAvailable && _moves < options.MaxMoves && (_moves == 0 || options.AllowCounters) &&
            _read.Defender is { } defender &&
            CreateSpace(now, goal, at, velocity, defender, hand, margin) is { } move)
            return move;

        var action = hasBall ? NbaAutopilotAction.MoveToSpot : NbaAutopilotAction.GetOpen;
        _route = Corner ?? route ?? PickRoute(goal, at, stop, margin, clock, hasBall ? null : passer, others, cut ? _cutFrom : null);
        if (!_route.HasValue && margin > error)
            _route = PickRoute(goal, at, stop, error, clock, hasBall ? null : passer, others, cut ? _cutFrom : null);
        if (_route is not { } target)
            return new(NbaAutopilotAction.Wait, goal, "No safe landing inside the selected zone.");
        if (urgent && hasBall && ready &&
            (_read.Gap(target, Horizon) < gap + 1 || (target - at).Length / 14 + 1 >= clock))
            return new(NbaAutopilotAction.SettleAndShoot, goal, "Best remaining legal pull-up.", TriggerAutoGreen: true);
        var path = Lines.Waypoint(at, target) - at;
        // Steer from where the player comes to rest, so sideways drift is
        // corrected too. Keep running through a turn on the way there.
        if (Lines.Waypoint(at, target) == target && (target - stop).Dot(path) > 0) path = target - stop;
        else path = path.Unit() * Math.Max(0, path.Length - Math.Max(0, coast.Dot(path.Unit())));
        double remaining = path.Length;
        // A small correction back inside a hard limit must clear the stick
        // deadzone even when the target is only a few inches away.
        var stick = path.Unit() * Math.Clamp(remaining / (Corner.HasValue ? 3.5 : 6),
            balanced && !inRange ? .3 : 0, 1);
        // Shed momentum by centering. Remove a backwards component unless already past the opening.
        if (!balanced && stick.Dot(velocity) < 0 && Lines.Eligible(goal, at, 0))
            stick -= velocity.Unit() * stick.Dot(velocity.Unit());
        string reason = Corner.HasValue ? ((target - at).Length < 1 ? "Spacing in the open corner." : "Running to the open corner.") :
            !hasBall ? (passer.HasValue ? "Moving into a clear passing lane." : "Spacing for a pass.") :
            cut ? "Creating lateral space before rechecking coverage." :
            urgent ? "No balanced shot in the selected zone. Seeking a legal pull-up." :
            !open && options.UseDribbleMoves && !moves.DribblesAvailable ? "Dribble Moves unavailable. Finding space on foot." :
            "Moving to a clear pull-up.";
        return new(action, goal, reason, stick.Across, -stick.Out, Target: target,
            Sprint: Corner.HasValue && remaining > 12 && stick.Out < -.25);
    }

    private CourtPoint CornerSpot(int side)
    {
        // Leave space for the inside shoe and for the sideline. Short
        // distance limits can only be used with a directly observed stance.
        double x = Math.Min(23.85, Lines.Corner(side) + 1.8);
        double depth = Math.Sqrt(Math.Max(0, Math.Pow(options.MaxThreePointShotFt - .1, 2) - x * x));
        return options.WithinLimit(NbaThreePointGoal.Kind, new CourtPoint(side * x, Math.Min(3.5, depth)));
    }

    private CourtPoint? PickCorner(CourtPoint at, double error, int clock, CourtPoint? passer,
        IReadOnlyList<CourtPoint> bodies)
    {
        CourtPoint? pick = null;
        double best = double.PositiveInfinity;
        for (int side = -1; side <= 1; side += 2)
        {
            // Once the ball is in the corner, a defender closing to normal
            // shooting distance must not send the player across the baseline.
            if (_hadBall && Lines.InCorner(at) && at.Across * side < 0) continue;
            var p = CornerSpot(side);
            if (!Lines.Eligible(NbaThreePointGoal.Kind, p, error + .15)) continue;
            double gap = _read.Gap(p, Math.Max(.45, Horizon));
            double needed = _hadBall && (at - p).Length <= 5 ? options.SeparationFt : Math.Max(6, options.SeparationFt);
            if (gap < needed || passer is { } from && (from - p).Length < 7) continue;
            var waypoint = Lines.Waypoint(at, p);
            double travel = (waypoint - at).Length + (p - waypoint).Length;
            if (travel / 12 + 1.2 >= clock) continue;
            double cost = travel * .25 + _read.Congestion(at, waypoint) + _read.Congestion(waypoint, p)
                - Math.Min(10, gap) * .25;
            if (passer is { } handler)
                cost += NbaPassingLane.Penalty(handler, p, bodies);
            if (Corner is { } last && last.Across * side > 0) cost -= 3;
            if (cost < best) (best, pick) = (cost, p);
        }
        return pick;
    }

    private double PreferenceCost(string goal, CourtPoint p)
    {
        double low = goal == NbaMidRangeGoal.Kind ? options.MinDistanceFt : 23;
        double high = goal == NbaMidRangeGoal.Kind ? options.MaxDistanceFt : options.MaxThreePointShotFt;
        return Math.Max(0, Math.Max(low - p.Length, p.Length - high));
    }

    private static double Lateral(CourtPoint from, CourtPoint to) =>
        Math.Abs((to - from).Dot(new CourtPoint(from.Out, -from.Across).Unit()));

    private CourtPoint? PickRoute(string goal, CourtPoint at, CourtPoint stop, double margin, int clock, CourtPoint? passer,
        IReadOnlyList<CourtPoint> bodies, CourtPoint? cutFrom, CourtPoint? corner = null)
    {
        double best = double.NegativeInfinity;
        CourtPoint? pick = null;
        void Consider(CourtPoint p, bool retained = false, bool openCorner = false)
        {
            p = options.WithinLimit(goal, p);
            // Only PickCorner can supply a straight-line candidate. Generic
            // samples, passer cuts and retained routes must respect the slider.
            if (!Lines.Eligible(goal, p, margin) ||
                !openCorner && goal == NbaThreePointGoal.Kind && Lines.InCorner(p)) return;
            var waypoint = Lines.Waypoint(at, p);
            var path = waypoint - at;
            double travel = path.Length + (waypoint - p).Length;
            double eta = travel / 14 + .3;
            double gap = _read.Gap(p, Math.Min(Horizon, eta));
            double congestion = _read.Congestion(at, waypoint) + _read.Congestion(waypoint, p);
            double clearance = Lines.Clearance(goal, p);
            double balance = (stop - p).Length;
            double score = Math.Min(gap, options.SeparationFt + 2) - congestion * 1.4
                - Math.Max(0, 2.5 - clearance) - PreferenceCost(goal, p) * .38
                - balance * .12 - travel * .14 - eta * (options.Aggressiveness / 100.0)
                - Math.Max(0, eta - clock) * 5;
            if (goal == NbaMidRangeGoal.Kind)
                score -= Math.Abs(p.Length - Lines.ShootingSpot(p, true).Length) * .22;
            if (openCorner) score += (options.CornerThreePreference - 40) * .18;
            if (passer is { } teammate)
            {
                score -= NbaPassingLane.Penalty(teammate, p, bodies);
                if (NbaPassingLane.Open(teammate, p, bodies)) score += 5;
            }
            if (travel < 1 && gap < options.SeparationFt) score -= 2;
            if (cutFrom is { } origin)
                score += 2 * Math.Min(5, Lateral(origin, p)) - Math.Abs(p.Length - origin.Length) * .4;
            if (!options.ShootWhenOpen && PreferenceCost(goal, p) > 0) score -= 2;
            if (retained && gap >= options.SeparationFt && congestion < 1) score += 1.1;
            if (options.VaryShotLocations) score += .24 * Math.Sin(_possession * 2.4 + p.Across * .47 + p.Out * .3);
            if (score > best) { best = score; pick = p; }
        }

        if (corner is { } spot) Consider(spot, _route == spot, openCorner: true);
        if (passer is { } handler)
        {
            // Sample catch locations around the actual passer, including short
            // lateral cuts around a defender standing in the direct lane.
            for (int i = 0; i < 16; i++)
            {
                double angle = i * Math.PI / 8;
                var ray = new CourtPoint(Math.Cos(angle), Math.Sin(angle));
                Consider(handler + ray * 10);
                Consider(handler + ray * 16);
            }
        }
        if (_route is { } held) Consider(held, true);
        if (cutFrom is { } start)
        {
            var tangent = new CourtPoint(start.Out, -start.Across).Unit() * 5;
            Consider(start + tangent);
            Consider(start - tangent);
            Consider(start + tangent - start.Unit() * 1.5);
            Consider(start - tangent - start.Unit() * 1.5);
        }
        Consider(at);
        Consider(stop);
        for (int side = -1; side <= 1; side += 2)
        {
            Consider(stop + new CourtPoint(side * 4, 0));
            Consider(stop + new CourtPoint(side * 5, -3));
            Consider(stop + new CourtPoint(side * 4, 3));
            for (int i = 1; i <= 5; i++)
                Consider(Lines.ShootingSpot(NbaCourtLines.Direction(side * i * Math.PI / 10), goal == NbaMidRangeGoal.Kind));
        }
        Consider(Lines.ShootingSpot(new(0, 1), goal == NbaMidRangeGoal.Kind));
        return pick;
    }

    private NbaAutopilotDecision Request(double now, string goal, string file, int hand, int direction, CourtPoint landing)
    {
        _issuedAt = now;
        _pending = new(++_sequence, file, hand, direction, landing);
        if (!_pending.QuickStop) _moves++;
        return new(NbaAutopilotAction.CreateSpace, goal, $"Requesting {file}.", Target: landing, Move: _pending);
    }

    private NbaAutopilotDecision? CreateSpace(double now, string goal, CourtPoint at, CourtPoint velocity,
        NbaCourtRead.Body defender, int hand, double margin)
    {
        var relative = defender.Position - at;
        double closing = (velocity - defender.Velocity).Dot(relative.Unit());
        double lateral = defender.Velocity.Across;
        double before = _read.Gap(at, Horizon);
        var start = at + velocity * .1;
        string? choice = null;
        CourtPoint landing = default;
        int direction = 0;
        double best = double.NegativeInfinity;
        void Try(string file, int side, double across, double forward, double priority)
        {
            var end = start + new CourtPoint(side * across, -forward);
            if (goal == NbaThreePointGoal.Kind && Lines.InCorner(end) ||
                !WithinRange(goal, end) || !Lines.Eligible(goal, end, margin + .35) ||
                Lines.InPaint((at + end) * .5, margin) || _read.Congestion(at, end) > 1) return;
            double gap = _read.Gap(end, Horizon);
            if (gap < before + (_moves > 0 ? 1 : .4)) return;
            double score = gap + priority - PreferenceCost(goal, end) * .35 + Performance.Bonus(goal, file, hand);
            if (score <= best) return;
            best = score;
            choice = file;
            landing = end;
            direction = side;
        }

        if (options.AllowStepbacks && velocity.Out < -2 && defender.Velocity.Out < -3 && relative.Out <= 0)
            Try("stepback", hand, 0, -4, 4);
        if (Math.Abs(lateral) > 3 && Math.Sign(lateral) == hand)
            Try("crossover", -hand, 4, 1, 4);
        if (closing > 4 && options.AllowHesitations)
        {
            Try("hesitation", hand, 3, .5, 3);
            Try("in-and-out", hand, 4, 1.5, 2);
        }
        if (_moves > 0 || velocity.Dot(relative.Unit()) > 3)
        {
            Try("behind-back", -hand, 4, -.5, 2);
            Try("between-legs", -hand, 3, .5, 2);
        }
        if (relative.Length < 3 || _moves > 0)
        {
            Try("escape", -hand, 4.5, 0, 1);
            Try("escape", hand, 4.5, 0, 1);
        }
        if (Math.Abs(lateral) <= 3 && closing <= 4) Try("size-up", hand, 2, 0, 0);
        return choice == null ? null : Request(now, goal, choice, hand, direction, landing);
    }
}
