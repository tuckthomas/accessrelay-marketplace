using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Turns recognized text into a name image. Two pictures must show the same letters before the image is used.</summary>
internal sealed class NbaNameReader(NbaNameTracking shared)
{
    private NbaPlayerLabel? _label;
    private NbaNameStencil? _candidate;
    private int _missed;

    /// <summary>True while one reading waits for a second one to confirm it.</summary>
    internal bool Waiting => _candidate is not null;

    /// <summary>Offers one picture and the text read in it. Returns true once a confirmed image is in use.</summary>
    /// <param name="frameHeight">Height of the whole game picture, which can be larger than the area supplied.</param>
    internal bool Offer(NbaPlayerLabel label, VisionTextRegion[] text, ReadOnlySpan<byte> bgra, int width, int height, int stride, int frameHeight)
    {
        if (label != _label) { _label = label; _candidate = null; _missed = 0; }
        if (label.Text.Length == 0) return false;
        // The scoreboard can show the same name, but not in white with a black outline.
        // Two lines that both look like the name under a player do not say which one to use.
        NbaNameStencil? cut = null;
        (double Left, double Top, double Right, double Bottom) box = default;
        foreach (var line in text.Where(t => t.Confidence >= .65 && label.Resembles(t.Text)).Take(4))
        {
            var bounds = line.Bounds;
            double left = bounds.Left * width, right = left + bounds.Width * width;
            // Text recognition can read a badge in front of the name as a letter or two.
            int extra = line.Text.Trim().Length - label.Text.Length;
            if (extra > 0) left += (right - left) * extra / (extra + label.Text.Length);
            var area = (left, bounds.Top * height, right, (bounds.Top + bounds.Height) * height);
            if (NbaNameStencil.Cut(bgra, width, height, stride, area, frameHeight) is not { } found) continue;
            if (cut is not null) return false;
            (cut, box) = (found, area);
        }
        if (cut is null)
        {
            if (++_missed > 2) _candidate = null;
            return false;
        }
        _missed = 0;
        var earlier = _candidate;
        _candidate = cut;
        if (earlier is null) return false;

        var near = new NbaNeutralArea();
        double tall = box.Bottom - box.Top;
        near.Read(bgra, width, height, stride, (int)(box.Left - tall * 2), (int)(box.Top - tall), (int)(box.Right + tall * 2), (int)(box.Bottom + tall));
        double best = 0;
        foreach (var level in NbaNameTracker.Levels(earlier, frameHeight))
            if (level.Search(near, near.Left, near.Top, near.Right, near.Bottom) is { } match) best = Math.Max(best, match.Score);
        if (best < NbaNameTracker.Follow) return false;
        // Shrinking a large name keeps its shape. Enlarging a small one does not.
        shared.Replace(label, cut.Height >= earlier.Height ? cut : earlier);
        _candidate = null;
        return true;
    }
}
