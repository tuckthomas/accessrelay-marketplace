using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal enum DefensiveCue { None, Held, CloseDribble, RaisedBall }

internal readonly record struct HandlerRead(bool Close, int Side, double WristHeight);

/// <summary>Layer short, possession-scoped actions over Lockdown Defender steering.</summary>
internal sealed class NbaDefensiveActions(bool rebound, bool attemptSteals, bool smartLt = true, bool handsUp = true)
{
    private double _raisedAt = double.NegativeInfinity;
    private double _releasedAt = double.NegativeInfinity;
    private double _lastReach = double.NegativeInfinity;
    private double _dribbleAt = double.NegativeInfinity;
    private bool _jumped;
    private double _lastClose = double.NegativeInfinity, _contestUntil, _wristHeight;
    private readonly DefensiveStance _stance = new();

    internal static DefensiveCue Observe(in VisionSceneInput scene, VisionPoint marker, NbaBallHandDetector ball,
        out HandlerRead handler)
    {
        handler = default;
        var cue = DefensiveCue.None;
        foreach (var p in scene.Sample.People)
        {
            if (p.Confidence < .45 || p.Bounds.Height < .06) continue;
            double dx = p.Bounds.Left + p.Bounds.Width / 2 - marker.X;
            double dy = p.Bounds.Top + p.Bounds.Height - marker.Y + .025;
            // Ignore the controlled pose and ambiguous overlaps. Scale reach with camera zoom.
            if (Math.Abs(dx) + Math.Abs(dy) < .035) continue;
            int side = ball.Detect(scene, p);
            if (side == 0 && scene.Width > 0 && scene.Height > 0 &&
                scene.Region is { Width: 1, Height: 1 } && scene.Stride >= scene.Width * 4 &&
                scene.Pixels.Length >= (long)scene.Stride * scene.Height)
                side = NbaCatchGuard.Wrist(scene.Pixels, scene.Width, scene.Height, scene.Stride, p);
            if (side == 0) continue;
            if (cue != DefensiveCue.None) { handler = default; return DefensiveCue.Held; }
            var wrist = p.Keypoints[side < 0 ? 9 : 10];
            double height = p.Bounds.Height;
            double lateral = Math.Abs(dx) * scene.SourceWidth / scene.SourceHeight;
            double wristHeight = (wrist.Y - p.Bounds.Top) / height;
            bool close = lateral <= height * .65 && Math.Abs(dy) <= height * .23;
            handler = new(close, Math.Sign(wrist.X - p.Bounds.Left - p.Bounds.Width / 2), wristHeight);
            cue = wristHeight <= .2 ? DefensiveCue.RaisedBall
                : wristHeight >= .42 && close
                    ? DefensiveCue.CloseDribble : DefensiveCue.Held;
        }
        return cue;
    }

    internal void Reset()
    {
        _raisedAt = _releasedAt = _dribbleAt = _lastClose = double.NegativeInfinity;
        _contestUntil = 0;
        _stance.Reset();
        _jumped = false;
    }

    internal NbaAutopilotDecision Decide(double seconds, CourtPoint? me, VisionMovementDecision? movement, DefensiveCue cue, HandlerRead handler = default)
    {
        if (movement is not { Tracked: true, ReleaseRequired: false } guard)
        {
            Reset();
            return new(NbaAutopilotAction.Wait, "", movement?.Status ?? "Waiting for Lockdown Defender.");
        }

        // Lockdown already accounts for closing speed and stopping distance.
        // Amplifying its corrections here defeats braking at the assignment.
        var defense = new NbaAutopilotDecision(NbaAutopilotAction.Defend, "", guard.Status,
            guard.X, guard.Y, Sprint: guard.Sprint);
        if (me is not { } player)
        {
            Reset();
            return defense;
        }

        // The held assignment supplies the stance. Wrist recognition only adds
        // a directional shade or an early contest on a rising ball.
        double speed = Math.Sqrt(guard.X * guard.X + guard.Y * guard.Y);
        double gap = guard.Target is { } target ? (new CourtPoint(target.X, target.Y) - player).Length
            : handler.Close && cue != DefensiveCue.None ? 0 : double.PositiveInfinity;
        bool set = !guard.Sprint && speed < .8;
        bool engaged = handler.Close && cue != DefensiveCue.None && set;
        bool consecutive = engaged && seconds - _lastClose is > 0 and <= .22;
        bool clamped = smartLt && _stance.Update(seconds, gap, speed, guard.Sprint);
        if (!consecutive || handler.WristHeight > .38) _contestUntil = 0;
        else if (cue == DefensiveCue.RaisedBall && _wristHeight - handler.WristHeight >= .055)
            _contestUntil = seconds + .24;
        bool contest = engaged && seconds < _contestUntil;
        _lastClose = engaged ? seconds : double.NegativeInfinity;
        _wristHeight = handler.WristHeight;
        defense = defense with
        {
            Clamp = clamped,
            HandsUp = handsUp && set && (clamped || speed <= .12 || contest),
            Shade = clamped && engaged && !contest && cue == DefensiveCue.CloseDribble ? handler.Side : 0
        };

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
            return defense with { Action = NbaAutopilotAction.Steal, Reason = "Reaching for a low dribble.", Sprint = false, Clamp = false, Shade = 0, HandsUp = false };
        }
        return defense;
    }
}
