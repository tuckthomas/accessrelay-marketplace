using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal enum DefensiveCue { None, Held, CloseDribble, RaisedBall }

/// <summary>Layer short, possession-scoped actions over Lockdown Defender steering.</summary>
internal sealed class NbaDefensiveActions(bool rebound, bool attemptSteals)
{
    private double _raisedAt = double.NegativeInfinity;
    private double _releasedAt = double.NegativeInfinity;
    private double _lastReach = double.NegativeInfinity;
    private double _dribbleAt = double.NegativeInfinity;
    private bool _jumped;

    internal static DefensiveCue Observe(in VisionSceneInput scene, VisionPoint marker, NbaBallHandDetector ball)
    {
        var cue = DefensiveCue.None;
        foreach (var p in scene.Sample.People)
        {
            if (p.Confidence < .45 || p.Bounds.Height < .06) continue;
            double dx = p.Bounds.Left + p.Bounds.Width / 2 - marker.X;
            double dy = p.Bounds.Top + p.Bounds.Height - marker.Y + .025;
            // Ignore the controlled pose and ambiguous overlaps. Scale reach with camera zoom.
            if (Math.Abs(dx) + Math.Abs(dy) < .035) continue;
            int side = ball.Detect(scene, p);
            if (side == 0) continue;
            if (cue != DefensiveCue.None) return DefensiveCue.Held;
            var wrist = p.Keypoints[side < 0 ? 9 : 10];
            double height = p.Bounds.Height;
            double lateral = Math.Abs(dx) * scene.SourceWidth / scene.SourceHeight;
            double wristHeight = (wrist.Y - p.Bounds.Top) / height;
            cue = wristHeight <= .2 ? DefensiveCue.RaisedBall
                : wristHeight >= .42 && lateral <= height * .65 && Math.Abs(dy) <= height * .23
                    ? DefensiveCue.CloseDribble : DefensiveCue.Held;
        }
        return cue;
    }

    internal void Reset()
    {
        _raisedAt = _releasedAt = _dribbleAt = double.NegativeInfinity;
        _jumped = false;
    }

    internal NbaAutopilotDecision Decide(double seconds, CourtPoint? me, VisionMovementDecision? movement, DefensiveCue cue)
    {
        if (movement is not { Tracked: true, ReleaseRequired: false } guard)
        {
            Reset();
            return new(NbaAutopilotAction.Wait, "", movement?.Status ?? "Waiting for Lockdown Defender.");
        }

        // Never amplify movement carried over from a temporarily hidden player.
        double speed = Math.Sqrt(guard.X * guard.X + guard.Y * guard.Y);
        double gain = me.HasValue && speed > .12 ? Math.Min(1.45, 1 / speed) : 1;
        var defense = new NbaAutopilotDecision(NbaAutopilotAction.Defend, "", guard.Status,
            guard.X * gain, guard.Y * gain, Sprint: guard.Sprint || (me is { Out: > 19 } && guard.Y > .5));
        if (me is not { } player)
        {
            Reset();
            return defense;
        }

        // A raised ball followed by separation suggests a release. Cancel on a catch
        // or pump fake. Chase the rim briefly and make at most one jump per release.
        if (cue != DefensiveCue.None)
        {
            _releasedAt = double.NegativeInfinity;
            _raisedAt = cue == DefensiveCue.RaisedBall ? seconds : double.NegativeInfinity;
            _jumped = false;
        }
        else if (rebound && seconds - _raisedAt is >= .09 and <= .35)
        {
            _releasedAt = _raisedAt;
            _raisedAt = double.NegativeInfinity;
        }
        if (rebound && seconds - _releasedAt is >= 0 and <= 1.45 && !_jumped)
        {
            var delta = new CourtPoint(0, 3) - player;
            var stick = delta.Unit() * Math.Min(1, delta.Length / 3);
            _jumped = player.Length <= 8 && seconds - _releasedAt >= .72;
            return new(NbaAutopilotAction.Rebound, "", _jumped ? "Jumping for the rebound." : "Moving to the rim.",
                stick.Across, -stick.Out, Sprint: delta.Length > 9, Jump: _jumped);
        }

        bool close = cue == DefensiveCue.CloseDribble;
        bool confirmed = close && seconds - _dribbleAt is > 0 and <= .2;
        _dribbleAt = close ? seconds : double.NegativeInfinity;
        if (attemptSteals && confirmed && seconds - _lastReach >= 2.5)
        {
            _lastReach = seconds;
            return defense with { Action = NbaAutopilotAction.Steal, Reason = "Reaching for a low dribble.", Sprint = false };
        }
        return defense;
    }
}
