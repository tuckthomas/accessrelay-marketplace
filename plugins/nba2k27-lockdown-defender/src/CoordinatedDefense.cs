using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Runs only during live defensive possessions. Studio still owns all controller output.
internal sealed class CoordinatedDefense(bool onBall, DefenseOptions? preferences = null) : ICoordinatedMovementTracker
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
    private DefensiveTracking _tracking = new();
    private CourtPoint? _last, _lastOpponent;
    private CourtPoint _velocity, _opponentVelocity;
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
        _last = _lastOpponent = null;
        _velocity = _opponentVelocity = default;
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
        var projection = rim is { } basket ? ProjectedCourt.From(basket, w / (double)h, DistanceScale) : null;
        var visible = projection is { } floor ? CourtBoundary.Measure(floor, frame, w, h, stride).Filter(scene, marker) : scene;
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
                    _correction = default;
                }
                foot = marker is { } barPoint
                    ? new VisionPoint(barPoint.X, barPoint.Y - .025)
                    : new VisionPoint(myPose!.Bounds.Left + myPose.Bounds.Width / 2,
                        myPose.Bounds.Top + myPose.Bounds.Height);
            }
            // Keep observing the opponent even when our own marker is covered.
            _assigned = _arrows.Observe(seconds, visible, frame, stride, court, foot, myPose);
            if (onBall && _assigned == null && seconds - _assignedAt > 1.25)
                foreach (var p in people)
                {
                    if (p.Confidence < .35 || ReferenceEquals(p, myPose) || _ball.Detect(scene, p) == 0) continue;
                    handler = court.OnFloor(p.Bounds.Left + p.Bounds.Width * .5, p.Bounds.Top + p.Bounds.Height);
                    break;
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
        var movement = Move(seconds, me, handler, _assigned);
        return movement with
        {
            Sprint = movement.Sprint || (me is { Out: > 42 } && movement.Y > .5),
            Subjects = projection.HasValue ? people : [],
            Target = _assigned is { } target ? new VisionPoint(target.Across, target.Out) : null
        };
    }

    internal VisionMovementDecision Move(double seconds, CourtPoint? position, CourtPoint? handler,
        CourtPoint? assignment = null)
    {
        if (assignment.HasValue)
        {
            _lastAssignment = assignment;
            _assignedAt = seconds;
        }
        // On brief occlusion stay on the assigned side. Do not steer after a
        // stale opponent or switch to a visible dribbler through a screen.
        bool retaining = !assignment.HasValue && _lastAssignment.HasValue && seconds - _assignedAt is >= 0 and <= 1.25;
        var matchup = assignment ?? (onBall && !retaining ? handler : null);
        if (position is { } current)
        {
            double dt = seconds - _seen;
            CourtPoint Speed(CourtPoint? from, CourtPoint? to, CourtPoint prior)
            {
                if (from is not { } a || to is not { } b || dt is < .02 or > .3) return default;
                var delta = b - a;
                if (delta.Length > 1.25 + 24 * dt) return default; // camera cut or assignment switch
                var instant = delta.Unit() * Math.Min(NbaDefensePlan.TopSpeed, delta.Length / dt);
                return prior + (instant - prior) * (1 - Math.Exp(-dt / .09));
            }
            _velocity = Speed(_last, current, _velocity);
            _opponentVelocity = Speed(_lastOpponent, matchup, _opponentVelocity);
            _lastOpponent = matchup;
            _last = current;
            _seen = seconds;
        }
        if (_last is not { } player || seconds - _seen is < 0 or > .4)
            return new("Defense: player temporarily hidden.");
        if (matchup is { } opponent)
        {
            // Project both players through the input delay. Ease off before
            // crossing the matchup-to-basket line, including on lateral cuts.
            double lead = _options.Prediction / 1000;
            var expected = opponent + _opponentVelocity * lead;
            var target = GuardPoint(player, expected, _options.Distance);
            var error = target - player;
            double closing = Math.Max(0, _velocity.Dot(error.Unit()));
            double remaining = error.Length - closing * lead - closing * closing / 64;
            double strength = Math.Clamp((remaining - .45) / 5.5, 0, position.HasValue ? 1 : .4);
            var correction = error.Unit() * (strength * (remaining > 9 ? 1 : _options.Aggression / 100));
            // Never smooth a reversal or carry speed through a braking frame.
            if (remaining < 9 && _correction.Dot(correction) > 0 && correction.Length >= _correction.Length)
                correction += (_correction - correction) * (_options.Smoothing / 100);
            _correction = correction;
            string status = assignment.HasValue ? "Guarding the arrow assignment between the opponent and the hoop."
                : "Assignment unavailable. Guarding the ball handler.";
            return new VisionMovementDecision(status, correction.Across, -correction.Out, true)
                { Sprint = position.HasValue && remaining > 9 && correction.Out < -.25 };
        }
        _correction = default;
        if (retaining && player.Out <= 30)
        {
            if (player.Length < 7 || !position.HasValue)
                return new("Holding coverage at the rim.", Tracked: true);
            var lane = GuardPoint(player, _lastAssignment!.Value, _options.Distance);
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
