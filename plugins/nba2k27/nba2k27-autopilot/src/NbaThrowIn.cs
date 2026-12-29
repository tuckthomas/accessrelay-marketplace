using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal enum ThrowIn { Ours, Teammate, CallTeammate }

/// <summary>Tells a teammate's throw-in from ours in Open Run. The game names the player holding the ball, and at the
/// baseline our own name is below the picture. A name there that is not ours belongs to a teammate with the ball.</summary>
internal sealed class NbaThrowIn
{
    private double _seen = double.NegativeInfinity, _confirmed = double.NegativeInfinity, _called = double.NegativeInfinity;

    internal ThrowIn Observe(double now, bool named)
    {
        // One picture only holds the throw-in back for a moment. Two confirm the teammate,
        // whose name can leave the picture before the throw. After 2.5 seconds there is
        // still time for our own throw-in within the five seconds allowed.
        bool again = named && now - _seen is > 0 and <= .3;
        if (named) _seen = now;
        if (again) _confirmed = now;
        if (again && now - _called > 6)
        {
            _called = now;
            return ThrowIn.CallTeammate;
        }
        return now - _seen is >= 0 and <= .3 || now - _confirmed is >= 0 and <= 2.5 ? ThrowIn.Teammate : ThrowIn.Ours;
    }

    internal static bool Named(ReadOnlySpan<byte> frame, int w, int h, int stride, VisionPoint? marker)
    {
        Span<NameplateStar> stars = stackalloc NameplateStar[6];
        foreach (var star in stars[..NbaNameplate.FindStars(frame, w, h, stride, stars, .97)])
            if (star.Y > h * .85 && !NbaCatchGuard.Classify([star], w, h, marker).Own &&
                !NbaNameplate.FindGauge(frame, w, h, stride, [star]).HasValue) return true;
        return false;
    }
}
