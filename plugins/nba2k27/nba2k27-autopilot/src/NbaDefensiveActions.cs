using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal enum DefensiveCue { None, Held, CloseDribble, RaisedBall, Flight, AtRim, Carom }

internal readonly record struct HandlerRead(bool Close, int Side, double WristHeight)
{
    /// <summary>The same detected box as the read before. It can keep a cue but never confirm one.</summary>
    internal bool Repeated { get; init; }
}

/// <summary>Layer short, possession-scoped actions over Lockdown Defender steering.</summary>
internal sealed class NbaDefensiveActions(bool rebound, bool attemptSteals, bool smartLt = true, bool handsUp = true,
    bool sitPaint = false)
{
    private double _raisedAt = double.NegativeInfinity;
    private double _releasedAt = double.NegativeInfinity;
    private double _lastReach = double.NegativeInfinity;
    private double _dribbleAt = double.NegativeInfinity;
    private bool _jumped;
    private double _lastJump = double.NegativeInfinity;
    private bool _confirmedRaise;
    private double _flightAt = double.NegativeInfinity;
    private double _lastClose = double.NegativeInfinity, _contestUntil, _wristHeight;
    private readonly DefensiveStance _stance = new();

    internal static DefensiveCue Observe(in VisionSceneInput scene, VisionPoint marker, NbaBallHandDetector ball,
        out HandlerRead handler)
    {
        handler = default;
        var cue = DefensiveCue.None;
        foreach (var p in scene.Sample.People)
        {
            if (!Opponent(p, marker)) continue;
            int side = ball.Detect(scene, p);
            if (side == 0 && scene.Width > 0 && scene.Height > 0 &&
                scene.Region is { Width: 1, Height: 1 } && scene.Stride >= scene.Width * 4 &&
                scene.Pixels.Length >= (long)scene.Stride * scene.Height)
                side = NbaCatchGuard.Wrist(scene.Pixels, scene.Width, scene.Height, scene.Stride, p);
            if (side == 0) continue;
            if (cue != DefensiveCue.None) { handler = default; return DefensiveCue.Held; }
            var wrist = p.Keypoints[side < 0 ? 9 : 10];
            cue = Classify(p, new(wrist.X, wrist.Y), marker, scene.SourceWidth / (double)scene.SourceHeight, out handler);
        }
        return cue;
    }

    /// <summary>The same cues from a detected ball. A ball on its way between the hand and the floor
    /// belongs to the handler too, so its own height decides instead of the wrist.</summary>
    internal static DefensiveCue Observe(VisionObjectRead read, NbaBallSense sense, VisionPersonPose[] people, VisionPoint marker,
        double aspect, out HandlerRead handler)
    {
        // Leave our own player out. Tight defense would otherwise always look contested.
        var ball = sense.Observe(read, people.Where(p => Opponent(p, marker)).ToArray(), aspect);
        handler = new() { Repeated = ball.Repeated };
        if (ball.Contested) return DefensiveCue.Held;
        // A handler behind a hidden ball is only a prediction.
        if (ball is not { Observed: { } center, Handler: { } p }) return DefensiveCue.None;
        var cue = Classify(p, center, marker, aspect, out handler);
        handler = handler with { Repeated = ball.Repeated };
        return cue;
    }

    // Ignore the controlled pose and ambiguous overlaps.
    private static bool Opponent(VisionPersonPose p, VisionPoint marker) => p.Confidence >= .45 && p.Bounds.Height >= .06 &&
        Math.Abs(p.Bounds.Left + p.Bounds.Width / 2 - marker.X) + Math.Abs(p.Bounds.Top + p.Bounds.Height - marker.Y + .025) >= .035;

    // Scale reach with camera zoom.
    private static DefensiveCue Classify(VisionPersonPose p, VisionPoint ball, VisionPoint marker, double aspect, out HandlerRead handler)
    {
        double height = p.Bounds.Height, dx = p.Bounds.Left + p.Bounds.Width / 2 - marker.X, dy = p.Bounds.Top + height - marker.Y + .025;
        double ballHeight = (ball.Y - p.Bounds.Top) / height;
        bool close = Math.Abs(dx) * aspect <= height * .65 && Math.Abs(dy) <= height * .23;
        handler = new(close, Math.Sign(ball.X - p.Bounds.Left - p.Bounds.Width / 2), ballHeight);
        return ballHeight <= .2 ? DefensiveCue.RaisedBall : ballHeight >= .42 && close ? DefensiveCue.CloseDribble : DefensiveCue.Held;
    }

    internal void Reset()
    {
        _raisedAt = _releasedAt = _dribbleAt = _lastClose = double.NegativeInfinity;
        _contestUntil = 0;
        _stance.Reset();
        _flightAt = double.NegativeInfinity;
        _jumped = _confirmedRaise = false;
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
        if (sitPaint) gap = Math.Min(gap, player.Length);
        bool set = !guard.Sprint && speed < .8;
        bool inside = player.Length <= 8 && gap <= 7;
        bool engaged = handler.Close && cue != DefensiveCue.None && set;
        bool consecutive = engaged && seconds - _lastClose is > 0 and <= .22;
        bool clamped = smartLt && _stance.Update(seconds, gap, speed, guard.Sprint);
        bool fresh = !handler.Repeated;
        if (!consecutive || handler.WristHeight > .38) _contestUntil = 0;
        else if (fresh && cue == DefensiveCue.RaisedBall && _wristHeight - handler.WristHeight >= .055)
            _contestUntil = seconds + .24;
        bool contest = engaged && seconds < _contestUntil;
        if (fresh || !engaged)
        {
            _lastClose = engaged ? seconds : double.NegativeInfinity;
            _wristHeight = handler.WristHeight;
        }
        defense = defense with
        {
            Clamp = clamped,
            HandsUp = handsUp && !guard.Sprint && (inside || (set && (clamped || speed <= .12 || contest))),
            Shade = clamped && engaged && !contest && cue == DefensiveCue.CloseDribble ? handler.Side : 0
        };

        // The same flight can be visible for several frames before and after
        // rim contact. Do not spend the jump on the way up or repeat it at 24.
        if (rebound && cue is DefensiveCue.Flight or DefensiveCue.AtRim or DefensiveCue.Carom)
        {
            if (seconds - _flightAt > .65 && seconds - _releasedAt > 1.45) _jumped = false;
            _flightAt = seconds;
            _raisedAt = double.NegativeInfinity;
            _confirmedRaise = false;
            bool jump = !_jumped && cue == DefensiveCue.AtRim && player.Length <= 8 && seconds - _lastJump > .95;
            if (jump) _lastJump = seconds;
            _jumped |= jump;
            return Board(player, jump);
        }
        if (cue == DefensiveCue.None && seconds - _flightAt is >= 0 and <= .26)
            return Board(player, false);
        // Require a sustained raise. A single noisy wrist followed by missing
        // keypoints otherwise abandons a live assignment on a dribble.
        if (cue != DefensiveCue.None)
        {
            _flightAt = double.NegativeInfinity;
            _releasedAt = double.NegativeInfinity;
            if (fresh || cue != DefensiveCue.RaisedBall)
            {
                _confirmedRaise = cue == DefensiveCue.RaisedBall && seconds - _raisedAt is > 0 and <= .3;
                _raisedAt = cue == DefensiveCue.RaisedBall ? seconds : double.NegativeInfinity;
            }
            if (seconds - _flightAt > .65) _jumped = false;
        }
        else if (rebound && _confirmedRaise && seconds - _raisedAt is >= .09 and <= .35)
        {
            _releasedAt = _raisedAt;
            _raisedAt = double.NegativeInfinity;
        }
        if (rebound && seconds - _releasedAt is >= 0 and <= 1.45 && !_jumped)
        {
            _jumped = player.Length <= 8 && seconds - _releasedAt >= .72 && seconds - _lastJump > .95;
            if (_jumped) _lastJump = seconds;
            return Board(player, _jumped);
        }

        bool close = cue == DefensiveCue.CloseDribble;
        bool confirmed = close && fresh && seconds - _dribbleAt is > 0 and <= .2;
        if (fresh || !close) _dribbleAt = close ? seconds : double.NegativeInfinity;
        if (attemptSteals && confirmed && seconds - _lastReach >= 2.5)
        {
            _lastReach = seconds;
            return defense with { Action = NbaAutopilotAction.Steal, Reason = "Reaching for a low dribble.", Sprint = false, Clamp = false, Shade = 0, HandsUp = false };
        }
        return defense;
    }

    private NbaAutopilotDecision Board(CourtPoint player, bool jump)
    {
        var delta = new CourtPoint(0, 3) - player;
        bool box = !jump && delta.Length <= 4.5;
        var stick = delta.Unit() * Math.Clamp((delta.Length - 1) / 4, 0, box ? .4 : 1);
        return new(NbaAutopilotAction.Rebound, "", jump ? "Jumping for the rebound." :
            box ? "Boxing out under the basket." : "Moving to the rim.",
            stick.Across, -stick.Out, Sprint: delta.Length > 9, Jump: jump, Clamp: box && smartLt);
    }
}
