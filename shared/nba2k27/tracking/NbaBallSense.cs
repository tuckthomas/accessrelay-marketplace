using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>What the ball did. Unknown means that no conclusion is possible, not that there is no ball.</summary>
internal enum BallMotion { Unknown, Handled, Pass, Shot, Loose }

/// <summary>One conclusion from boxes and poses. <see cref="Observed"/> was seen in the source frame.
/// <see cref="Predicted"/> only continues the track and never counts as contact.</summary>
internal readonly record struct BallSense(bool Examined, bool Repeated, long Frame, long CaptureTicks,
    VisionPoint? Observed, VisionPoint? Predicted, VisionPersonPose? Handler, bool Contested, bool HandlerChanged,
    BallMotion Motion, NbaHoop? Rim);

/// <summary>Follows the detected ball and the player who has it. One instance belongs to one worker thread.</summary>
internal sealed class NbaBallSense
{
    // Hiding behind the body during a dribble is short. A longer gap can be a steal, so the track ends.
    private const double Gap = .4;
    // A dribble moves with the player. A pass goes past at twice this speed, in player heights per second.
    private const double WithPlayer = 3;
    private VisionPoint? _ball, _handler, _next;
    private VisionPoint _velocity;
    private double _seen = double.NegativeInfinity, _handledAt = double.NegativeInfinity, _headTop, _beside, _nextAt;
    private long _frame = -1, _source;
    private int _free;

    internal void Reset()
    {
        _ball = _handler = _next = null;
        _velocity = default;
        _seen = _handledAt = double.NegativeInfinity;
        _frame = -1;
        _free = 0;
    }

    internal static NbaHoop? Rim(VisionObjectDetections found)
    {
        double best = 0;
        NbaHoop? rim = null;
        foreach (var item in found.Objects)
        {
            if (item.Label != NbaDetectedBall.Classes[1] || item.Confidence <= best) continue;
            best = item.Confidence;
            rim = new(item.Bounds.Left + item.Bounds.Width / 2, item.Bounds.Top + item.Bounds.Height / 2, item.Bounds.Width);
        }
        return rim;
    }

    internal BallSense Observe(VisionObjectRead read, VisionPersonPose[] people, double aspect)
    {
        if (read is not { Observed: true, Detections: { } found }) return default;
        double now = NbaDetectedBall.Seconds(found), dt = now - _seen;
        bool repeated = found.FrameSequence == _frame && found.SourceGeneration == _source;
        if (!repeated && (found.SourceGeneration != _source || dt <= 0 || dt > Gap)) Reset();
        VisionPoint? predicted = !repeated && _ball is { } last ? new(last.X + _velocity.X * dt, last.Y + _velocity.Y * dt) : _ball;
        var ball = NbaDetectedBall.Center(found, predicted, aspect);
        var result = new BallSense(true, repeated, found.FrameSequence, found.CaptureTicks, ball, ball.HasValue ? null : predicted,
            null, false, false, BallMotion.Unknown, Rim(found));

        var (holder, contested) = Closest(ball ?? predicted, people, aspect);
        if (repeated)
        {
            // The same box can meet a newer pose. It describes that pose but adds no evidence.
            bool same = holder is not null && _handler is { } known && Same(known, Foot(holder), aspect, holder.Bounds.Height);
            return result with { Handler = same ? holder : null, Contested = contested, Motion = same ? BallMotion.Handled : Flight(ball) };
        }

        (_frame, _source) = (found.FrameSequence, found.SourceGeneration);
        if (ball is not { } center)
        {
            // Hold the handler only while the same player stays where the ball would be, and only
            // when the ball disappeared from that player's hands.
            bool kept = _free == 0 && holder is not null && !contested && _handler is { } before &&
                Same(before, Foot(holder), aspect, holder.Bounds.Height);
            _next = null;
            return result with { Handler = kept ? holder : null, Contested = contested, Motion = kept ? BallMotion.Handled : BallMotion.Unknown };
        }

        if (_ball is { } old && predicted is { } expected)
        {
            // Fixed-gain form of a constant-velocity Kalman filter. A jump starts a new track.
            double miss = NbaDetectedBall.Distance(expected, center, aspect);
            _velocity = miss > .05 + 2.7 * dt ? default
                : new(Math.Clamp(_velocity.X + .6 * (center.X - expected.X) / dt, -3, 3), Math.Clamp(_velocity.Y + .6 * (center.Y - expected.Y) / dt, -3, 3));
        }
        (_ball, _seen) = (center, now);

        if (holder is null)
        {
            _next = null;
            _free++;
            return result with { Contested = contested, Motion = contested ? BallMotion.Unknown : Flight(center) };
        }
        _free = 0;
        var foot = Foot(holder);
        double size = holder.Bounds.Height;
        bool changed = false;
        if (_handler is not { } owner || now - _handledAt > 1 || !Same(owner, foot, aspect, size))
        {
            // A ball crosses other players on its way. A new handler needs two separate frames
            // in which it stayed beside that player.
            double beside = (center.X - foot.X) * aspect / size;
            bool stayed = _next is { } candidate && Same(candidate, foot, aspect, size) &&
                Math.Abs(beside - _beside) <= WithPlayer * (now - _nextAt);
            (_beside, _nextAt) = (beside, now);
            if (!stayed)
            {
                _next = foot;
                return result;
            }
            changed = _handler is { } previous && !Same(previous, foot, aspect, size);
        }
        (_handler, _handledAt, _headTop, _next) = (foot, now, holder.Bounds.Top, null);
        return result with { Handler = holder, HandlerChanged = changed, Motion = BallMotion.Handled };
    }

    private BallMotion Flight(VisionPoint? ball) => ball is not { } at || _free < 2 ? BallMotion.Unknown
        : _handler.HasValue && _velocity.Y < -.25 && at.Y < _headTop ? BallMotion.Shot
        : Math.Abs(_velocity.X) + Math.Abs(_velocity.Y) > .3 ? BallMotion.Pass : BallMotion.Loose;

    private static VisionPoint Foot(VisionPersonPose p) => new(p.Bounds.Left + p.Bounds.Width / 2, p.Bounds.Top + p.Bounds.Height);
    private static bool Same(VisionPoint a, VisionPoint b, double aspect, double size) => NbaDetectedBall.Distance(a, b, aspect) < .35 * size;

    private static (VisionPersonPose? Person, bool Contested) Closest(VisionPoint? ball, VisionPersonPose[] people, double aspect)
    {
        if (ball is not { } at) return default;
        VisionPersonPose? person = null;
        double best = double.PositiveInfinity, second = double.PositiveInfinity;
        foreach (var p in people)
        {
            if (p.Confidence < .35 || p.Bounds.Height < .06) continue;
            double cost = Cost(at, p, aspect);
            if (cost < best) (person, best, second) = (p, cost, best);
            else second = Math.Min(second, cost);
        }
        // Two players in reach of one ball leave the handler unknown.
        return double.IsFinite(best) && second - best < .06 ? (null, true) : (double.IsFinite(best) ? person : null, false);
    }

    // In a hand, or between the hand and the floor close to the body.
    private static double Cost(VisionPoint ball, VisionPersonPose p, double aspect)
    {
        double height = p.Bounds.Height, wrist = double.PositiveInfinity;
        for (int i = 9; i <= 10 && p.Keypoints.Length > 10; i++)
            if (p.Keypoints[i].Confidence >= .35)
                wrist = Math.Min(wrist, NbaDetectedBall.Distance(ball, new(p.Keypoints[i].X, p.Keypoints[i].Y), aspect) / height);
        if (wrist <= NbaDetectedBall.InHand) return wrist;
        var foot = Foot(p);
        if (ball.Y < p.Bounds.Top + .3 * height || ball.Y > foot.Y + .05 * height) return double.PositiveInfinity;
        double body = Math.Abs(ball.X - foot.X) * aspect / height;
        return body <= .45 ? NbaDetectedBall.InHand + body : double.PositiveInfinity;
    }
}
