namespace AccessRelayStudio.Packs.Nba2K27;

// One bounded pick per catch. Street Kings has no reliable team uniform.
// Follow a new arrival at the defender's flank, never a static bystander.
internal sealed class NbaBallScreen(ShotCreationSettings options)
{
    private readonly Dictionary<int, double> _initialRange = [];
    private double _called, _turned, _lastFrame;
    private int _defender, _candidate;
    private bool _used;
    private CourtPoint? _exit;
    internal bool Active { get; private set; }

    internal void Reset()
    {
        Active = _used = false;
        _candidate = 0;
        _exit = null;
        _initialRange.Clear();
    }

    internal void Cancel() => Active = false;

    internal NbaAutopilotDecision? Plan(double now, string goal, CourtPoint at, NbaCourtRead read,
        NbaCourtLines lines, double margin, bool start, CourtPoint? ringOnly)
    {
        if (!Active)
        {
            if (!start || _used || read.Defender is not { } guard) return null;
            _defender = guard.Id;
            _called = _lastFrame = now;
            _used = Active = true;
        }
        double elapsed = now - _called;
        if (now - _lastFrame > .2 || now < _lastFrame || elapsed > 3.2)
        {
            Cancel();
            return null;
        }
        _lastFrame = now;
        if (_exit == null)
        {
            var guard = read.Bodies.FirstOrDefault(b => b.Id == _defender && b.SeenAt == now);
            if (guard.Id == 0 || elapsed > 2.1 || (guard.Position - at).Length > 8)
            {
                Cancel();
                return null;
            }
            var outward = at.Unit();
            var tangent = new CourtPoint(outward.Out, -outward.Across);
            int candidate = 0;
            CourtPoint exit = default;
            double best = double.PositiveInfinity;
            foreach (var body in read.Bodies)
            {
                if (body.Id == _defender || body.SeenAt != now || body.Position == ringOnly) continue;
                var offset = body.Position - at;
                _initialRange.TryAdd(body.Id, offset.Length);
                double across = offset.Dot(tangent);
                double range = (body.Position - guard.Position).Length;
                if (elapsed + 1e-6 < .4 || body.Samples < 2 || _initialRange[body.Id] - offset.Length < 1.25 ||
                    range is < 1.4 or > 5 || Math.Abs(across) is < 1.6 or > 5.5 ||
                    offset.Dot(outward) is < -5 or > .75 || body.Velocity.Length > 10) continue;
                // Brush past the outside shoulder. Stay on the perimeter for
                // threes and keep the landing inside the lane-to-arc band for twos.
                var direction = tangent * Math.Sign(across);
                var turn = body.Position + direction * 3.5 + outward * 1.6;
                var landing = options.WithinLimit(goal, lines.Eligible(goal, turn, margin)
                    ? turn : lines.ShootingSpot(turn, goal == NbaMidRangeGoal.Kind));
                var path = landing - at;
                if (goal == NbaThreePointGoal.Kind && lines.InCorner(landing) ||
                    !lines.Eligible(goal, landing, margin) || path.Dot(direction) < 3 ||
                    path.Length > 11 || lines.Waypoint(at, landing) != landing ||
                    read.Gap(landing, .25) < 2.5) continue;
                double score = range + read.Congestion(at, landing) - .3 * read.Gap(landing, .25);
                if (score >= best) continue;
                best = score;
                candidate = body.Id;
                exit = landing;
            }
            if (candidate == 0 || candidate != _candidate)
            {
                _candidate = candidate;
                return new(NbaAutopilotAction.MoveToSpot, goal, "Holding LB for a pick.", HoldScreen: true);
            }
            _exit = exit;
            _turned = now;
        }

        var route = _exit.Value - at;
        if (route.Length < 1.25 || now - _turned > 1.1 || read.Gap(_exit.Value, .2) < 1.5)
        {
            Cancel();
            return null;
        }
        var steer = route.Unit() * Math.Clamp(route.Length / 4, .35, 1);
        return new(NbaAutopilotAction.MoveToSpot, goal, "Turning around the pick.",
            steer.Across, -steer.Out, Target: _exit, HoldScreen: now - _turned < .18);
    }
}
