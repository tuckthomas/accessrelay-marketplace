namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed class NbaShotCreation(ShotCreationSettings options)
{
    private readonly NbaCourtRead _read = new();
    internal MovePerformance Performance { get; set; } = new();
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
    private double Horizon => options.PredictionMs / 1000.0;

    internal void Reset()
    {
        _read.Reset();
        _route = null;
        _cutFrom = null;
        _pending = null;
        _moves = 0;
        _observeUntil = 0;
        _hadBall = _usedStop = false;
        _goal = null;
    }

    internal NbaAutopilotDecision Decide(double now, string goal, CourtPoint at, CourtPoint velocity,
        IReadOnlyList<CourtPoint> others, bool hasBall, int hand, int clock, NbaMoveFeedback moves, double error, CourtPoint? passer = null)
    {
        if (goal != _goal || hasBall != _hadBall)
        {
            Reset();
            _goal = goal;
            _hadBall = hasBall;
            if (hasBall) _possession++;
        }
        _read.Observe(now, at, velocity, others);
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
            return new(NbaAutopilotAction.Wait, goal, OffensiveCourt.Eligible(goal, at, error)
                ? "Move complete. Checking balance and separation." : "Landing outside the selected zone.");
        }

        double speed = velocity.Length;
        var coast = velocity.Unit() * Math.Min(7, speed * .28);
        var stop = at + coast;
        double margin = error + Math.Min(1.2, speed * .055);
        bool legal = OffensiveCourt.Eligible(goal, at, margin);
        bool safeStop = OffensiveCourt.Eligible(goal, stop, margin);
        double gap = _read.Gap(stop, Horizon);
        bool open = gap >= options.SeparationFt;
        bool urgent = clock <= options.UrgencySeconds;
        bool balanced = speed <= 3;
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
        if (hasBall && legal && safeStop && balanced && take && (now >= _observeUntil || others.Count > 0 || urgent))
            return new(NbaAutopilotAction.SettleAndShoot, goal,
                urgent ? "Taking a legal pull-up before the buzzer." : "Balanced pull-up at the current opening.",
                TriggerAutoGreen: true);

        if (now < _observeUntil && !urgent)
            return new(NbaAutopilotAction.Wait, goal, "Reading the defender after the move.");

        if (hasBall && !balanced && legal && !_usedStop && options.QuickStop && moves.QuickStopAvailable &&
            hand != 0 && clock > 1 && _read.Gap(at, Horizon) >= options.SeparationFt &&
            (!safeStop || !open || coast.Length > 2))
        {
            var landing = at + velocity * .065;
            if (OffensiveCourt.Eligible(goal, landing, margin) && _read.Gap(landing, Horizon) >= options.SeparationFt)
            {
                _usedStop = true;
                return Request(now, goal, "auto-quick-stop", hand, -hand, landing);
            }
        }
        if (!balanced && NbaMidRangeGoal.InKey(stop, margin + .75))
        {
            // Brake before momentum carries a drive across a lane line.
            bool side = Math.Abs(at.Across) - NbaMidRangeGoal.HalfLane > at.Out - NbaMidRangeGoal.FreeThrow;
            return new(hasBall ? NbaAutopilotAction.MoveToSpot : NbaAutopilotAction.GetOpen,
                goal, "Braking outside the paint.", side ? Math.Sign(at.Across) * .7 : 0, side ? 0 : -.7);
        }
        if (hasBall && !balanced && safeStop && (open || urgent))
            return new(NbaAutopilotAction.MoveToSpot, goal, "Coasting into the opening.", Target: stop);

        if (hasBall && !open && hand != 0 && !urgent && options.CreateSpace && options.UseDribbleMoves &&
            moves.DribblesAvailable && _moves < options.MaxMoves && (_moves == 0 || options.AllowCounters) &&
            _read.Defender is { } defender &&
            CreateSpace(now, goal, at, velocity, defender, hand, margin) is { } move)
            return move;

        var action = hasBall ? NbaAutopilotAction.MoveToSpot : NbaAutopilotAction.GetOpen;
        _route = PickRoute(goal, at, stop, margin, clock, hasBall ? null : passer, others, cut ? _cutFrom : null);
        if (_route is not { } target)
            return new(NbaAutopilotAction.Wait, goal, "No safe landing inside the selected zone.");
        if (urgent && hasBall && legal && safeStop && balanced &&
            (_read.Gap(target, Horizon) < gap + 1 || (target - at).Length / 14 + 1 >= clock))
            return new(NbaAutopilotAction.SettleAndShoot, goal, "Best remaining legal pull-up.", TriggerAutoGreen: true);
        var path = OffensiveCourt.Waypoint(at, target) - at;
        double remaining = path.Length - Math.Max(0, coast.Dot(path.Unit()));
        var stick = path.Unit() * Math.Clamp(remaining / 6, 0, 1);
        // Shed momentum by centering. Remove a backwards component unless already past the opening.
        if (!balanced && stick.Dot(velocity) < 0 && OffensiveCourt.Eligible(goal, at, 0))
            stick -= velocity.Unit() * stick.Dot(velocity.Unit());
        string reason = !hasBall ? (passer.HasValue ? "Moving into a clear passing lane." : "Spacing for a pass.") :
            cut ? "Creating lateral space before rechecking coverage." :
            urgent ? "No balanced shot in the selected zone. Seeking a legal pull-up." :
            !open && options.UseDribbleMoves && !moves.DribblesAvailable ? "Dribble Moves unavailable. Finding space on foot." :
            "Moving to a clear pull-up.";
        return new(action, goal, reason, stick.Across, -stick.Out, Target: target);
    }

    private double PreferenceCost(string goal, CourtPoint p)
    {
        double low = goal == NbaMidRangeGoal.Kind ? options.MinDistanceFt : 23;
        double high = goal == NbaMidRangeGoal.Kind ? options.MaxDistanceFt : 27.5;
        return Math.Max(0, Math.Max(low - p.Length, p.Length - high));
    }

    private static double Lateral(CourtPoint from, CourtPoint to) =>
        Math.Abs((to - from).Dot(new CourtPoint(from.Out, -from.Across).Unit()));

    private CourtPoint? PickRoute(string goal, CourtPoint at, CourtPoint stop, double margin, int clock, CourtPoint? passer,
        IReadOnlyList<CourtPoint> bodies, CourtPoint? cutFrom)
    {
        double best = double.NegativeInfinity;
        CourtPoint? pick = null;
        void Consider(CourtPoint p, bool retained = false)
        {
            if (!OffensiveCourt.Eligible(goal, p, margin)) return;
            var waypoint = OffensiveCourt.Waypoint(at, p);
            var path = waypoint - at;
            double travel = path.Length + (waypoint - p).Length;
            double eta = travel / 14 + .3;
            double gap = _read.Gap(p, Math.Min(Horizon, eta));
            double congestion = _read.Congestion(at, waypoint) + _read.Congestion(waypoint, p);
            double clearance = OffensiveCourt.Clearance(goal, p);
            double balance = (stop - p).Length;
            double score = Math.Min(gap, options.SeparationFt + 2) - congestion * 1.4
                - Math.Max(0, 2.5 - clearance) - PreferenceCost(goal, p) * .38
                - balance * .12 - travel * .14 - eta * (options.Aggressiveness / 100.0)
                - Math.Max(0, eta - clock) * 5;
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
            if (goal == NbaMidRangeGoal.Kind)
            {
                Consider(new(side * 10, 15.5));
                Consider(new(side * 16, 8));
                Consider(new(side * 14, 3));
                Consider(new(side * 6, 19));
            }
            else
            {
                Consider(new(side * 23.5, 3));
                Consider(new(side * 19, 17));
                Consider(new(side * 10, 24));
            }
        }
        Consider(new(0, goal == NbaMidRangeGoal.Kind ? 18 : 26));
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
            if (!OffensiveCourt.Eligible(goal, end, margin + .35) ||
                NbaMidRangeGoal.InKey((at + end) * .5, margin) || _read.Congestion(at, end) > 1) return;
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
