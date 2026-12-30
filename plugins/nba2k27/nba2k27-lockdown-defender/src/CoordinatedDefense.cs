using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Runs only during live defensive possessions. Studio still owns all controller output.
internal sealed class CoordinatedDefense(bool onBall, DefenseOptions? preferences = null, BallComparison? comparison = null)
    : ICoordinatedMovementTracker
{
    private readonly ControlledPlayer _player = new();
    private readonly MatchupArrows _arrows = new();
    private readonly DefenseOptions _options = preferences ?? new();
    private CourtPoint? _assigned, _lastAssignment;
    private CourtPoint _correction;
    private double _assignedAt = double.NegativeInfinity;

    private double _baselineSeen = double.NegativeInfinity, _returnUntil, _baselineX;
    private bool _starting;

    // During a dead ball the scoreboard can obscure the foot marker. Retain only
    // evidence that the player was at the near baseline, never a previous stick.
    public VisionPersonPose? ObserveSubject(in VisionSceneInput scene, VisionPoint? marker, bool paused)
    {
        var pose = _player.Observe(scene, marker);
        if (!paused) _baselineSeen = double.NegativeInfinity;
        else if (marker.HasValue || pose != null)
        {
            var foot = marker ?? new VisionPoint(pose!.Bounds.Left + pose.Bounds.Width / 2, pose.Bounds.Top + pose.Bounds.Height);
            _baselineX = foot.X;
            _baselineSeen = foot.Y > .79 && foot.X is > .26 and < .74
                ? scene.Sample.CaptureTicks / (double)Stopwatch.Frequency : double.NegativeInfinity;
        }
        return pose;
    }

    private readonly NbaBallHandDetector _ball = new();
    // Auto uses the first one. Shadow compare keeps its own track, so it never reaches the movement.
    private readonly NbaBallSense _sense = new(), _candidate = new();
    private DefensiveTracking _tracking = new();
    private CourtPoint? _last;
    private readonly CourtMotion _selfMotion = new(), _opponentMotion = new();
    private CourtPoint _velocity;
    private bool _trackingAssignment;
    internal CourtPoint? PredictedOpponent { get; private set; }
    private double _seen;

    public VisionPoint? ScreenMarker { get; private set; }
    public VisionPoint? WorldPosition { get; private set; }
    public double DistanceScale { private get; set; } = 1;

    public void Reset()
    {
        _starting = true;
        _returnUntil = 0;
        _player.ResetMotion();
        _arrows.Reset();
        _lastAssignment = _assigned = null;
        _assignedAt = double.NegativeInfinity;
        _correction = default;
        _tracking = new();
        _sense.Reset();
        _candidate.Reset();
        _last = PredictedOpponent = null;
        _selfMotion.Reset();
        _opponentMotion.Reset();
        _velocity = default;
        WorldPosition = ScreenMarker = null;
    }

    public VisionMovementDecision Analyze(in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride)
    {
        int w = scene.SourceWidth, h = scene.SourceHeight;
        if (w < 640 || h < 360 || stride < w * 4 || frame.Length < (long)stride * h ||
            scene.Region.Width < .99 || scene.Region.Height < .99)
        {
            Reset();
            return new("Waiting for a full court view.");
        }
        double seconds = scene.Sample.CaptureTicks / (double)Stopwatch.Frequency;
        var (rim, marker, recent) = _tracking.Observe(seconds, frame, w, h, stride);
        var projection = rim is { } basket ? StreetLane.Measure(basket, frame, w, h, stride)
            ?? ProjectedCourt.From(basket, w / (double)h, DistanceScale) : null;
        var visible = projection is { } floor ? CourtBoundary.Measure(floor, frame, w, h, stride).Filter(scene, marker) : CourtBoundary.SubjectOnly(scene, marker);
        var people = visible.Sample.People;
        CourtPoint? me = null, handler = null;
        if (_starting)
        {
            _starting = false;
            if (seconds - _baselineSeen is >= 0 and <= 2.5) _returnUntil = seconds + .85;
            _baselineSeen = double.NegativeInfinity;
        }
        var myPose = _player.Observe(visible, marker, seconds < _returnUntil ? _baselineX : null);
        _assigned = null;
        if (projection is { } court)
        {
            if (marker is { } current)
                me = court.OnFloor(current.X, current.Y - .025);
            else if (myPose is not null)
                me = court.OnFloor(myPose.Bounds.Left + myPose.Bounds.Width * .5, myPose.Bounds.Top + myPose.Bounds.Height);
            else if (recent is { } bar)
            {
                var nearby = people.Where(p => p.Confidence >= .35 &&
                    Math.Abs(p.Bounds.Left + p.Bounds.Width * .5 - bar.X) +
                    Math.Abs(p.Bounds.Top + p.Bounds.Height - bar.Y + .025) < .065).Take(2).ToArray();
                if (nearby.Length == 1)
                {
                    myPose = nearby[0];
                    me = court.OnFloor(myPose.Bounds.Left + myPose.Bounds.Width * .5, myPose.Bounds.Top + myPose.Bounds.Height);
                }
            }
            VisionPoint? foot = null;
            if (me is { } currentPosition)
            {
                if (_last is { } last && (currentPosition - last).Length > 8 + 22 * Math.Max(0, seconds - _seen))
                {
                    _arrows.Reset();
                    _lastAssignment = null;
                    _selfMotion.Reset();
                    _opponentMotion.Reset();
                    _correction = default;
                }
                foot = marker is { } barPoint
                    ? new VisionPoint(barPoint.X, barPoint.Y - .025)
                    : new VisionPoint(myPose!.Bounds.Left + myPose.Bounds.Width / 2,
                        myPose.Bounds.Top + myPose.Bounds.Height);
            }
            // Keep observing the opponent even when our own marker is covered.
            _assigned = _arrows.Observe(seconds, visible, frame, stride, court, foot, myPose);
            var objects = scene.Objects;
            VisionPersonPose? Handler(NbaBallSense sense) =>
                sense.Observe(objects, people.Where(p => !ReferenceEquals(p, myPose)).ToArray(), w / (double)h).Handler;
            var holder = objects.Drives ? Handler(_sense) : null;
            bool compare = comparison is not null && objects is { Mode: VisionObjectMode.Compare, Observed: true };
            var candidate = compare ? Handler(_candidate) : null;
            if (_options.SitPaint || (onBall && _assigned == null && seconds - _assignedAt > 1.25))
            {
                VisionPersonPose? seen = null;
                foreach (var p in people)
                {
                    if (p.Confidence < .35 || ReferenceEquals(p, myPose)) continue;
                    var atFoot = court.OnFloor(p.Bounds.Left + p.Bounds.Width * .5, p.Bounds.Top + p.Bounds.Height);
                    if (_options.SitPaint && !InLane(atFoot)) continue;
                    // A current result decides alone, also when it saw no ball. Every other state uses the colors.
                    if (objects.Drives ? !ReferenceEquals(p, holder)
                        : _ball.Detect(scene, p) == 0 && StreetBall.Wrist(frame, w, h, stride, p) == 0) continue;
                    handler = atFoot;
                    seen = p;
                    break;
                }
                if (compare)
                {
                    int Number(VisionPersonPose? p) => p is null || (_options.SitPaint && !InLane(court.OnFloor(p.Bounds.Left + p.Bounds.Width * .5,
                        p.Bounds.Top + p.Bounds.Height))) ? 0 : 1 + Array.FindIndex(people, other => ReferenceEquals(other, p));
                    comparison!.Add(objects, Number(seen), Number(candidate));
                }
            }
        }
        if ((marker.HasValue && !rim.HasValue) ||
            (me is { } pos && (Math.Abs(pos.Across) > 30 || pos.Out is < -11 or > 94)))
        {
            Reset();
            ScreenMarker = marker;
            return new("Waiting for a clear view of the basket.");
        }
        ScreenMarker = marker;
        WorldPosition = me is { } at ? new VisionPoint(at.Across, at.Out) : null;
        if (me.HasValue || rim is not { Y: < .19, X: > .4 and < .6 }) _returnUntil = 0;
        if (seconds < _returnUntil)
            return new VisionMovementDecision("Returning from the baseline.", 0, 1, true) { Sprint = true };
        var movement = Move(seconds, me, handler, _assigned, _arrows.Coasting);
        return movement with
        {
            Sprint = movement.Sprint || (me is { Out: > 42 } && movement.Y > .5),
            Subjects = projection.HasValue ? people : [],
            Target = _options.SitPaint ? movement.Target :
                _assigned is { } target ? new VisionPoint(target.Across, target.Out) : null
        };
    }

    internal VisionMovementDecision Move(double seconds, CourtPoint? position, CourtPoint? handler,
        CourtPoint? assignment = null, bool coasting = false)
    {
        PredictedOpponent = null;
        if (assignment.HasValue && !coasting)
        {
            _lastAssignment = assignment;
            _assignedAt = seconds;
        }
        // On brief occlusion stay on the assigned side. Do not steer after a
        // stale opponent or switch to a visible dribbler through a screen.
        bool retaining = !assignment.HasValue && _lastAssignment.HasValue && seconds - _assignedAt is >= 0 and <= 1.25;
        var matchup = assignment ?? (onBall && !retaining ? handler : null);
        if (_trackingAssignment != assignment.HasValue || matchup == null)
        {
            _opponentMotion.Reset();
            _correction = default;
        }
        _trackingAssignment = assignment.HasValue;
        if (position is { } current)
        {
            _velocity = _selfMotion.Observe(seconds, current).Velocity;
            _last = current;
            _seen = seconds;
        }
        if (_options.SitPaint)
            return position is { } here ? Paint(here, handler, coasting ? null : assignment)
                : new("Waiting for the player in the paint.");
        double lead = _options.Prediction / 1000;
        double drive = 0;
        if (matchup is { } opponent)
        {
            // The arrow tracker already advances a hidden matchup. Feeding its
            // guesses back as measurements invents speed through screens.
            var track = coasting ? new NbaBody(opponent, default, 0) : _opponentMotion.Observe(seconds, opponent);
            drive = Math.Clamp(-track.Velocity.Dot(opponent.Unit()) * track.Certainty, 0, 18);
            var next = opponent + track.Velocity * (lead * track.Certainty);
            PredictedOpponent = new(Math.Clamp(next.Across, -25, 25), Math.Clamp(next.Out, -5.25, 89));
        }
        if (_last is not { } player || seconds - _seen is < 0 or > .4)
            return new("Defense: player temporarily hidden.");
        if (PredictedOpponent is { } expected)
        {
            // Meet a cutter on the basket side. Running out to the three-point
            // line while a wing is sprinting inward leaves no time to turn.
            var target = GuardPoint(player, expected, _options.Distance);
            if (drive > 3 && lead > 0)
            {
                double room = Math.Max(0, (expected - player).Length - 3);
                double intercept = Math.Min(room, drive * Math.Min(lead * 2, room / 22));
                target = target.Unit() * Math.Max(0, target.Length - Math.Min(target.Length * .65, intercept));
            }
            // Avoid chasing a predicted foot behind the baseline during contact.
            if (target.Out < -1.5) target = new(target.Across, -1.5);
            var error = target - player;
            // Brake the sideways component independently. A dot product alone
            // misses a defender carrying full speed across the driving lane.
            var axis = error.Unit();
            double along = _velocity.Dot(axis);
            var slide = _velocity - axis * along;
            if (position.HasValue && error.Length > .45 && slide.Length > 2)
                error -= slide * Math.Min(lead + slide.Length / 80, .32);
            double closing = Math.Max(0, along);
            double remaining = error.Length - closing * lead - closing * closing / 64;
            double strength = Math.Clamp((remaining - .45) / 5.5, 0, !position.HasValue ? .4 : coasting ? .55 : 1);
            var correction = error.Unit() * (strength * (remaining > 9 ? 1 : _options.Aggression / 100));
            // Never smooth a reversal or carry speed through a braking frame.
            if (remaining < 9 && _correction.Dot(correction) > 0 && correction.Length >= _correction.Length)
                correction += (_correction - correction) * (_options.Smoothing / 100);
            _correction = correction;
            string status = assignment.HasValue ? "Guarding the arrow assignment between the opponent and the hoop."
                : "Assignment unavailable. Guarding the ball handler.";
            bool beaten = player.Length > expected.Length && correction.Dot(player.Unit()) < -.35;
            return new VisionMovementDecision(status, correction.Across, -correction.Out, true)
                { Sprint = !coasting && position.HasValue && remaining > 9 && (correction.Out < -.25 || beaten) };
        }
        _correction = default;
        if (retaining && player.Out <= 30)
        {
            if (player.Length < 7 || !position.HasValue)
                return new("Holding coverage at the rim.", Tracked: true);
            var lane = GuardPoint(player, _lastAssignment!.Value, _options.Distance);
            // A vanished corner arrow often means the matchup is cutting
            // behind us. Leave room to defend the baseline, even after contact.
            if (lane.Length > 14 && Math.Abs(lane.Across) > 13)
                lane -= lane.Unit() * Math.Min(5, (seconds - _assignedAt) * 7);
            var delta = lane - player;
            var guard = delta.Unit() * Math.Clamp((delta.Length - 1.5) / 9, 0, .38);
            return new("Holding the assigned lane while the arrows are hidden.", guard.Across, -guard.Out, true);
        }
        // The arrows can vanish during contact at the rim. Never drift back out
        // to a fixed high-post spot simply because the overlay disappeared.
        var path = new CourtPoint(0, Math.Clamp(player.Out, 0, 6)) - player;
        var stick = path.Unit() * Math.Min(1, path.Length / 6);
        return new("Assignment unavailable. Protecting the paint.", stick.Across, -stick.Out, true);
    }

    private static bool InLane(CourtPoint at) =>
        Math.Abs(at.Across) <= 9 && at.Out is >= -3 and <= 14 && at.Length <= 14;

    // A deep drop is an explicit strategy, even with a visible assignment.
    // Meet a drive on its path to the rim without following a kick-out.
    internal static CourtPoint PaintTarget(CourtPoint? threat)
    {
        if (threat is not { } drive || !InLane(drive)) return new(0, 3);
        var point = drive.Unit() * Math.Clamp(drive.Length - 2, 0, 4.5);
        return new(Math.Clamp(point.Across, -3.5, 3.5), Math.Max(0, point.Out));
    }

    private VisionMovementDecision Paint(CourtPoint player, CourtPoint? handler, CourtPoint? assignment)
    {
        var drive = handler is { } ball && InLane(ball) ? handler :
            assignment is { } opponent && InLane(opponent) ? assignment : null;
        var target = PaintTarget(drive);
        var offset = target - player;
        // Start braking before crossing the restricted area. Always send a
        // neutral stick once set so no old slide carries through the basket.
        double coast = Math.Max(0, _velocity.Dot(offset.Unit()));
        double remaining = offset.Length - coast * (_options.Prediction / 1000) - coast * coast / 70;
        double power = Math.Clamp((remaining - .95) / 5, 0, 1);
        var stick = offset.Unit() * (power * (remaining > 9 ? 1 : _options.Aggression / 100));
        if (stick.Length > .1 && stick.Dot(_correction) > 0 && stick.Length > _correction.Length && remaining <= 9)
            stick += (_correction - stick) * (_options.Smoothing / 100);
        _correction = stick;
        string status = remaining > 9 ? "Returning to the paint." :
            drive.HasValue ? "Contesting a drive at the rim." : "Holding the paint.";
        return new VisionMovementDecision(status, stick.Across, -stick.Out, true)
        {
            Sprint = remaining > 9,
            Target = drive is { } inside ? new(inside.Across, inside.Out) : null
        };
    }

    internal static CourtPoint GuardPoint(CourtPoint player, CourtPoint matchup, double cushion = 5)
    {
        // The hoop is the origin. Hold ground anywhere in the coverage band instead
        // of retreating from a close assignment to restore a fixed cushion.
        var lane = matchup.Unit();
        double distance = matchup.Length;
        double gap = Math.Clamp(distance - player.Dot(lane),
            Math.Min(1.2, distance * .25), Math.Min(cushion, distance * .5));
        // Meet a distant matchup on our side instead of running out past them.
        return lane * Math.Min(distance - gap, 23);
    }
}
