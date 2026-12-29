using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Detect the Theater score strip once at the press, before the first match
// banner is available. Do not infer competition from a missing green cap.
internal static class NbaMatch
{
    internal static bool Scoreboard(MeterPixels pixels, int width, int height, int stride)
    {
        if (width < 320 || height < 180 || stride < width * 4 || pixels.Length < (long)stride * height) return false;
        pixels.Queue(width * .49, height * .926, width * .16, height * .026, height * .026);
        int matches = 0;
        for (int row = 390; row <= 410; row += 10)
        {
            int red = 0, blue = 0, center = 0;
            int offset = (height * row / 432) * stride;
            // Sample team panels on either side of the dark shot clock.
            // Ignore white digits, player names and team logos.
            for (int x = 0; x < 64; x += 4)
            {
                uint left = pixels.Pixel(offset + 4 * (width * (264 + x) / 768));
                uint mid = pixels.Pixel(offset + 4 * (width * (346 + x) / 768));
                uint right = pixels.Pixel(offset + 4 * (width * (422 + x) / 768));
                int r = (byte)(left >> 16), b = (byte)right;
                if (r > (byte)left + 35 && r > (byte)(left >> 8) + 26) red++;
                if (b > (byte)(right >> 16) + 35 && b > (byte)(right >> 8) + 15) blue++;
                if ((byte)mid < 85 && (byte)(mid >> 8) < 85 && (byte)(mid >> 16) < 85) center++;
            }
            if (red >= 10 && blue >= 10 && center >= 10) matches++;
        }
        return matches >= 2;
    }
}

internal sealed record NbaMovement(double PeakTravel, double? LastMovementMs, double? SprintReleaseMs,
    bool QuickStop, int Samples)
{
    // Require sustained travel and an uninterrupted sequence up to the press.
    // A deflected stick at the press always takes precedence over a prior stop.
    internal static NbaMovement? Read(VisionTriggerSample? trigger)
    {
        if (trigger is not { Timestamp: > 0, MovementHistory: { Count: > 1 } polls } press ||
            polls[^1].Timestamp != press.Timestamp) return null;
        long next = press.Timestamp;
        double peak = 0, runPeak = 0, held = 0;
        double? last = null, sprintRelease = null;
        int samples = 0, deflected = 0;
        for (int i = polls.Count - 1; i >= 0; i--)
        {
            var poll = polls[i];
            double dt = Stopwatch.GetElapsedTime(poll.Timestamp, next).TotalMilliseconds;
            double age = Stopwatch.GetElapsedTime(poll.Timestamp, press.Timestamp).TotalMilliseconds;
            if (age > 500 || dt > 40 || (samples > 0 && dt <= 0)) break;
            samples++;
            next = poll.Timestamp;
            double x = poll.ComposedLeftX / 32768d, y = poll.ComposedLeftY / 32768d;
            double travel = x * x + y * y;
            peak = Math.Max(peak, travel);
            if (travel < .25)
            {
                if (deflected >= 2 && held >= 25) break;
                held = runPeak = 0;
                deflected = 0;
                last = sprintRelease = null;
                continue;
            }
            // Require at least two deflected polls. A single outlier before
            // a long polling interval cannot establish sustained travel.
            deflected++;
            runPeak = Math.Max(runPeak, travel);
            last ??= age;
            held += dt;
            if (poll.ComposedRightTrigger >= 128 && polls[^1].ComposedRightTrigger < 128)
                sprintRelease ??= age;
        }
        if (samples < 2) return null;
        bool sustained = deflected >= 2 && held >= 25;
        if (!sustained) sprintRelease = null;
        bool stopped = !NbaShotTiming.Moving(press) && sustained && last <= 300 && runPeak >= .75 * .75;
        return new(Math.Min(1, Math.Sqrt(peak)), last, sprintRelease, stopped, samples);
    }
}
