using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Runs the detector's version of each ball decision beside the color version in Shadow compare.
/// It owns separate trackers and returns nothing, so it cannot change an action or a shot.</summary>
internal sealed class BallShadow
{
    internal BallComparison Hands { get; init; } = new();
    private readonly NbaBallTrack _track = new();
    private readonly NbaRimFlight _rim = new();
    private readonly NbaBallSense _sense = new();
    private readonly long[] _counts = new long[9];
    private long _possession = -1, _defense = -1, _flight = -1;
    private int _colorOwner, _detectedOwner;

    private static VisionObjectDetections? Candidate(VisionObjectRead read) =>
        read is { Mode: VisionObjectMode.Compare, Observed: true } ? read.Detections : null;

    private void Count(int index) => Interlocked.Increment(ref _counts[index]);

    internal void Hand(VisionObjectRead read, VisionPersonPose pose, double aspect, int color)
    {
        if (Candidate(read) is { } found)
            Hands.Add(read, color, NbaDetectedBall.Hand(NbaDetectedBall.Center(found, null, aspect), pose, aspect, oneWrist: true));
    }

    // Owner 1 is our player and -1 is another handler. Contested and unseen balls have no owner.
    private static int Owner(BallRead read) => read.Contested ? 0 : read.PlayerContact ? 1 : read.HandlerContact ? -1 : 0;

    internal void Possession(VisionObjectRead read, double seconds, ReadOnlySpan<byte> frame, int w, int h, int stride, PlayerTrack subject,
        VisionPersonPose[] people, HandlerBadges badges, VisionPersonPose? pose, BallRead color)
    {
        if (Candidate(read) is not { } found || found.FrameSequence == _possession) return;
        _possession = found.FrameSequence;
        double aspect = w / (double)h;
        bool wrist = pose is not null && NbaDetectedBall.Hand(NbaDetectedBall.Center(found, null, aspect), pose, aspect, oneWrist: true) != 0;
        int mine = Owner(color), other = Owner(_track.Observe(seconds, frame, w, h, stride, subject, people, badges, wrist, found));
        Count(0);
        if (mine == other) Count(1);
        if (mine != 0 && other != 0 && mine != other) Count(2);
        if (mine != 0 && mine != _colorOwner) { if (_colorOwner != 0) Count(3); _colorOwner = mine; }
        if (other != 0 && other != _detectedOwner) { if (_detectedOwner != 0) Count(4); _detectedOwner = other; }
    }

    internal void EndPossession()
    {
        _track.Reset();
        _colorOwner = _detectedOwner = 0;
    }

    internal void Defense(VisionObjectRead read, VisionPersonPose[] people, VisionPoint foot, double aspect, DefensiveCue color)
    {
        if (Candidate(read) is not { } found || found.FrameSequence == _defense) return;
        _defense = found.FrameSequence;
        Count(5);
        if (NbaDefensiveActions.Observe(read, _sense, people, foot, aspect, out _) == color) Count(6);
    }

    // Reuse the hoop that the color version found. A second search would cost time in a live game.
    internal void Rim(VisionObjectRead read, double seconds, ReadOnlySpan<byte> frame, int w, int h, int stride, bool resetClock, DefensiveCue color,
        NbaHoop? hoop)
    {
        if (Candidate(read) is not { } found || found.FrameSequence == _flight) return;
        _flight = found.FrameSequence;
        var cue = _rim.Follow(seconds, frame, w, h, stride, resetClock, found, hoop ?? NbaBallSense.Rim(found));
        if (color == DefensiveCue.AtRim) Count(7);
        if (cue == DefensiveCue.AtRim) Count(8);
    }

    internal object? Export()
    {
        long Read(int index) => Interlocked.Read(ref _counts[index]);
        return Hands.Result is null && Read(0) == 0 && Read(5) == 0 ? null : new
        {
            hands = Hands.Result,
            possession = new { compared = Read(0), agreed = Read(1), opposite = Read(2), colorSwitches = Read(3), detectorSwitches = Read(4) },
            defense = new { compared = Read(5), agreed = Read(6) },
            rim = new { color = Read(7), detector = Read(8) }
        };
    }
}
