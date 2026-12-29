using AccessRelay.GtaVi;
using AccessRelayStudio.Core;

namespace AccessRelay.GtaViLegwork;

// Associate people by their pelvis. A leg becoming hidden or the other leg
// becoming clearer must never create a second person or reset a shot count.
internal readonly record struct LegPose(double X, double Y, double Height, VisionPoint Aim, double Score) : ITarget
{
    internal static LegPose? Locate(VisionPersonPose person)
    {
        var b = person.Bounds;
        var k = person.Keypoints;
        if (!Targeting.Candidate(person, .35, .06, .82)) return null;

        bool Visible(int i, double score) => k[i].Confidence >= score &&
            k[i].X >= b.Left && k[i].X <= b.Left + b.Width &&
            k[i].Y >= b.Top && k[i].Y <= b.Top + b.Height;
        if (!Visible(5, .4) && !Visible(6, .4)) return null;
        int side = -1;
        double quality = 0;
        for (int i = 11; i <= 12; i++)
        {
            if (!Visible(i, .45) || !Visible(i + 2, .50)) continue;
            var hip = k[i];
            var knee = k[i + 2];
            if (hip.Y < b.Top + .28 * b.Height || knee.Y - hip.Y < b.Height * .055 ||
                knee.Y - hip.Y > b.Height * .45) continue;
            bool foot = Visible(i + 4, .45) && k[i + 4].Y > knee.Y;
            if (!foot && (person.Confidence < .70 || knee.Confidence < .72)) continue;
            double q = Math.Min(hip.Confidence, knee.Confidence) + (foot ? .1 : 0);
            if (q > quality) { quality = q; side = i; }
        }
        if (side == -1) return null;
        var a = k[side];
        var z = k[side + 2];
        var other = k[23 - side];
        bool both = Visible(23 - side, .35);
        // Stay inside the thigh just above the visible knee.
        return new(both ? (a.X + other.X) / 2 : a.X, both ? (a.Y + other.Y) / 2 : a.Y,
            b.Height, new(a.X + .72 * (z.X - a.X), a.Y + .72 * (z.Y - a.Y)), quality * person.Confidence);
    }
}
