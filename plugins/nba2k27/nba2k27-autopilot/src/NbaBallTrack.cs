using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal readonly record struct BallRead(VisionPoint? Center, bool NearPlayer, bool AtHandler,
    bool Incoming, bool Contested, bool PlayerContact, bool HandlerContact);

// Locate the ball independently of text recognition. A name can identify
// a possible passer but cannot substitute for seeing a ball there.
internal sealed class NbaBallTrack
{
    private VisionPoint? _center;
    private VisionPoint _velocity;
    private double _seen = double.NegativeInfinity;
    private double _lastDistance = double.PositiveInfinity;
    private double _handlerAt = double.NegativeInfinity;
    private VisionPoint _handler;
    private long _frame = -1;
    private BallRead _last;
    private readonly record struct Candidate(VisionPoint Point, int Score);

    internal void Reset()
    {
        _center = null;
        _velocity = default;
        _seen = _handlerAt = double.NegativeInfinity;
        _lastDistance = double.PositiveInfinity;
        _frame = -1;
        _last = default;
    }

    /// <summary>Pass a detector result to use its box in place of the color search. An empty
    /// result means that no ball is visible, so it never starts a color search.</summary>
    internal BallRead Observe(double now, ReadOnlySpan<byte> pixels, int w, int h, int stride,
        PlayerTrack player, VisionPersonPose[] people, HandlerBadges names, bool wrist, VisionObjectDetections? detected = null)
    {
        if (detected is not null)
        {
            // One box can reach two pose updates. The second one is not another contact.
            if (detected.FrameSequence == _frame) return _last with { PlayerContact = false, HandlerContact = false };
            _frame = detected.FrameSequence;
            now = NbaDetectedBall.Seconds(detected);
        }
        else _frame = -1;
        return _last = Update(now,pixels,w,h,stride,player,people,names,wrist,detected);
    }

    private BallRead Update(double now, ReadOnlySpan<byte> pixels, int w, int h, int stride,
        PlayerTrack player, VisionPersonPose[] people, HandlerBadges names, bool wrist, VisionObjectDetections? detected)
    {
        double dt = now - _seen, aspect = (double)w/h;
        if (dt <= 0 || dt > .4) { _center = null; _velocity = default; _lastDistance = double.PositiveInfinity; }
        VisionPoint? predicted = _center is { } c
            ? new(c.X + _velocity.X*dt, c.Y + _velocity.Y*dt) : null;
        VisionPoint? box = detected is null ? null : NbaDetectedBall.Center(detected,predicted,aspect);
        Candidate Find(ReadOnlySpan<byte> px, VisionPoint foot, double height) => detected is null
            ? Search(px,w,h,stride,foot,height,predicted)
            : box is { } at && Beside(at,foot,height,aspect) ? new(at,100) : default;
        var self = player.Valid ? Find(pixels,player.Foot,player.Height) : default;
        Candidate away = default, best = self;
        if (names.OtherFoot is { } other)
        {
            away = Find(pixels,other,Math.Clamp(.31*other.Y,.09,.32));
            if (away.Score > best.Score) best = away;
        }
        // Follow a pass between players, including frames without a pose.
        if (detected is not null) best = box is { } seen ? new(seen,100) : default;
        else if (predicted is { } next && next.X is > .02 and < .98 && next.Y is > .12 and < .88)
        {
            double size = Math.Clamp(.30*(next.Y+.10),.095,.32);
            var flight = Search(pixels,w,h,stride,new(next.X,next.Y+.43*size),size,predicted);
            if (flight.Score > best.Score) best = flight;
        }
        foreach (var pose in people)
        {
            var b = pose.Bounds;
            if (b.Height is < .07 or > .45 || pose.Confidence < .35) continue;
            var foot = new VisionPoint(b.Left+b.Width/2,b.Top+b.Height);
            if (player.Valid && Distance(foot,player.Foot,aspect) < .16*player.Height) continue;
            var ball = Find(pixels,foot,b.Height);
            if (ball.Score > best.Score) best = ball;
            if (ball.Score > away.Score && names.OtherFoot is { } from &&
                Distance(from,foot,aspect) < .53*b.Height) away = ball;
        }
        // A high-scoring patch on a distant shoe must not move a tracked
        // ball away from a nearby hand or a verified passer.
        if (self.Score > 0 && away.Score == 0) best = self;
        else if (away.Score > 0 && self.Score == 0) best = away;
        bool close = player.Valid && names.OtherFoot is { } f &&
            Distance(f,player.Foot,aspect) < .59*player.Height;
        bool contested = names.Overlapping || close;
        if (best.Score == 0)
        {
            // Bridge a brief bounce behind a verified handler only while
            // the same separated handler continues to be visible.
            // The detector also needs its last movement to keep the ball beside that handler.
            bool maintained = names.OtherFoot is { } same && !contested && !wrist &&
                now-_handlerAt is >= 0 and <= .42 && Distance(same,_handler,aspect) < .11 &&
                (detected is null || predicted is { } hidden && Distance(hidden,same,aspect) < Math.Clamp(same.Y*.32,.10,.35));
            if (wrist || contested) _handlerAt = double.NegativeInfinity;
            return new(null,wrist,maintained,false,contested,wrist && !contested,false);
        }

        VisionPoint point = best.Point;
        double distance = player.Valid ? BodyDistance(point,player,aspect) : double.PositiveInfinity;
        // A ball already in reach is a possible catch, even when the
        // previous best candidate was on a different player's clothing.
        bool incoming = self.Score == 0 && !wrist && _center is { } previous &&
            distance < 1.1 && dt is > 0 and <= .35 &&
            double.IsFinite(_lastDistance) && _lastDistance > .48 &&
            Distance(previous,point,aspect) < 2.7*dt && _lastDistance - distance > Math.Max(.10,dt*.65);
        bool near = wrist || self.Score > 0 || distance < .40;
        bool handlerContact = away.Score > 0 && names.OtherFoot is { } handler &&
            Distance(away.Point,handler,aspect) < Math.Clamp(handler.Y*.32,.10,.35);
        if (handlerContact && !contested && !near && !incoming)
        {
            _handlerAt = now;
            _handler = names.OtherFoot!.Value;
        }
        else if (near || incoming || contested) _handlerAt = double.NegativeInfinity;
        bool atHandler = !contested && !near && !incoming && (handlerContact ||
            (names.OtherFoot is { } sameHandler && now-_handlerAt is >= 0 and <= .42 &&
             Distance(sameHandler,_handler,aspect) < .11));
        if (_center is { } old && dt is > 0 and <= .35)
            _velocity = new(Math.Clamp((point.X-old.X)/dt,-1,1),Math.Clamp((point.Y-old.Y)/dt,-1,1));
        _center = point;
        _seen = now;
        _lastDistance = distance;
        bool contact = !contested && !handlerContact && (wrist || self.Score > 0);
        return new(point,near,atHandler,incoming,contested,contact,handlerContact);
    }

    // The same area that the color search covers around one player.
    private static bool Beside(VisionPoint ball, VisionPoint foot, double height, double aspect) =>
        Math.Abs(ball.X-foot.X)*aspect <= .47*height && foot.Y-ball.Y >= .1*height && foot.Y-ball.Y <= .83*height;

    private static double BodyDistance(VisionPoint ball, PlayerTrack player, double aspect)
    {
        double y = Math.Clamp(ball.Y,player.Foot.Y-.76*player.Height,player.Foot.Y);
        return Distance(ball,new(player.Foot.X,y),aspect)/player.Height;
    }

    private static double Distance(VisionPoint a, VisionPoint b, double aspect)
    {
        double dx = (a.X-b.X)*aspect, dy = a.Y-b.Y;
        return Math.Sqrt(dx*dx+dy*dy);
    }

    // Street Kings rotates between dark blue and red/brown panel designs.
    // Both need a shaded interior and a separate outer edge. Keep the search
    // above the shoes, animated selection ring and stamina bar.
    private static Candidate Search(ReadOnlySpan<byte> px, int w, int h, int stride,
        VisionPoint foot, double height, VisionPoint? predicted)
    {
        int r = Math.Max(3,(int)Math.Round(height*h*.052));
        int step = Math.Max(1,r/3), x = (int)(foot.X*w), y = (int)(foot.Y*h);
        int x1 = Math.Min(w-2*r,x+9*r), y1 = Math.Min(h-2*r,y-2*r);
        Candidate best = default;
        for (int cy = Math.Max(2*r,y-16*r); cy < y1; cy += step)
        for (int cx = Math.Max(2*r,x-9*r); cx < x1; cx += step)
        {
            int center = cy*stride+cx*4;
            bool red = Red(px,center);
            if (!red && !Blue(px,center)) continue;
            // Dark clothing can match a blue panel, and red accessories can
            // match the red one. Require a second panel tone inside the disc.
            int fill = 0, color = 0, shadow = 0, edge = 0, highlights = 0;
            for (int j = -2; j <= 2; j++)
            for (int i = -2; i <= 2; i++)
            {
                if (i*i+j*j > 5) continue;
                int k = center + (j*r/3)*stride + (i*r/3)*4;
                int b = px[k], g = px[k+1], redLevel = px[k+2];
                if (red)
                {
                    if (!Red(px,k)) continue;
                    fill++;
                    if (redLevel > 169 && g >= 45 && b >= g-14) color++;
                    if (redLevel < 147 && g is > 18 and < 71) shadow++;
                    if (g >= b+12 && redLevel >= g+55) highlights++;
                }
                else
                {
                    if (Blue(px,k))
                    {
                        color++;
                        if (b >= 71 && b-g >= 16 && g < 97 && redLevel < 89) highlights++;
                    }
                    if (b < 148 && g < 87 && redLevel < 87) fill++;
                    if (b < 95 && g < 56 && redLevel < 56) shadow++;
                }
            }
            if (color < 3 || fill < 13 || shadow < 5 || highlights < 2) continue;
            for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
            {
                if (i == 0 && j == 0) continue;
                int offset = i*j == 0 ? r*3/2 : r;
                int k = center + j*offset*stride + i*offset*4;
                if (red ? !Red(px,k) && px[k+1] >= 105 : px[k+1] >= 90 || px[k+2] >= 95) edge++;
            }
            if (edge < 5) continue;
            var point = new VisionPoint(cx/(double)w,cy/(double)h);
            int score = fill + Math.Min(10,color) + 3*edge;
            if (predicted is { } prior && Distance(prior,point,(double)w/h) < height*.32) score += 9;
            if (score > best.Score) best = new(point,score);
        }
        return best;
    }

    private static bool Blue(ReadOnlySpan<byte> p, int k) =>
        p[k] is > 36 and < 145 && p[k] > p[k+1]+9 && p[k] > p[k+2]+11;

    private static bool Red(ReadOnlySpan<byte> p, int k) =>
        p[k+1] < 110 && p[k+2]-p[k+1] is >= 37 and <= 149 &&
        p[k+2]-p[k] > 29 && p[k]-p[k+1] is > -59 and < 39;
}
