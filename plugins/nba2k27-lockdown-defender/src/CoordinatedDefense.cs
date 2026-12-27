using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Runs only during live defensive possessions. Studio still owns all controller output.
internal sealed class CoordinatedDefense(bool onBall) : ICoordinatedMovementTracker
{
    private readonly ControlledPlayer _player = new();
    private readonly MatchupArrows _arrows = new();
    private CourtPoint? _assigned;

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
    private CourtPoint? _last;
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
        _assigned = null;
        _tracking = new();
        _last = null;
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
        var people = scene.Sample.People;
        CourtPoint? me = null, handler = null;
        if (_starting)
        {
            _starting = false;
            if (seconds - _baselineSeen is >= 0 and <= 2.5) _returnUntil = seconds + .85;
            _baselineSeen = double.NegativeInfinity;
        }
        var myPose = _player.Observe(scene, marker, seconds < _returnUntil ? _baselineX : null);
        if (rim is { } hoop &&
            ProjectedCourt.From(hoop, w / (double)h, DistanceScale) is { } court)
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
                    _arrows.Reset();
                foot = marker is { } barPoint
                    ? new VisionPoint(barPoint.X, barPoint.Y - .025)
                    : new VisionPoint(myPose!.Bounds.Left + myPose.Bounds.Width / 2,
                        myPose.Bounds.Top + myPose.Bounds.Height);
            }
            // Keep observing the opponent even when our own marker is covered.
            _assigned = _arrows.Observe(seconds, scene, frame, stride, court, foot, myPose);
            if (onBall && _assigned == null)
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
        return movement with { Sprint = movement.Sprint || (me is { Out: > 42 } && movement.Y > .5) };
    }

    internal VisionMovementDecision Move(double seconds, CourtPoint? position, CourtPoint? handler,
        CourtPoint? assignment = null)
    {
        if (position.HasValue) { _last = position; _seen = seconds; }
        if (_last is not { } player || seconds - _seen is < 0 or > .4)
            return new("Defense: player temporarily hidden.");
        if ((assignment ?? (onBall ? handler : null)) is { } opponent)
        {
            var target = GuardPoint(player, opponent);
            var error = target - player;
            var correction = error.Length < .45 ? default : error.Unit() * Math.Min(1, error.Length / 4);
            string status = assignment.HasValue ? "Guarding the arrow assignment between the opponent and the hoop."
                : "Assignment unavailable. Guarding the ball handler.";
            return new VisionMovementDecision(status, correction.Across, -correction.Out, true)
                { Sprint = position.HasValue && error.Length > 9 };
        }
        // The arrows can vanish during contact at the rim. Never drift back out
        // to a fixed high-post spot simply because the overlay disappeared.
        var path = new CourtPoint(0, Math.Clamp(player.Out, 0, 6)) - player;
        var stick = path.Unit() * Math.Min(1, path.Length / 6);
        return new("Assignment unavailable. Protecting the paint.", stick.Across, -stick.Out, true);
    }

    internal static CourtPoint GuardPoint(CourtPoint player, CourtPoint matchup)
    {
        // The hoop is the origin. Hold ground anywhere in the coverage band instead
        // of retreating from a close assignment to restore a fixed cushion.
        var lane = matchup.Unit();
        double distance = matchup.Length;
        double gap = Math.Clamp(distance - player.Dot(lane),
            Math.Min(1.2, distance * .25), Math.Min(2.75, distance * .5));
        return lane * (distance - gap);
    }
}
