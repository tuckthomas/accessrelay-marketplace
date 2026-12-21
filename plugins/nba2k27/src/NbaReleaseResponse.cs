using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

// The feedback worker owns one response per timing group and HUD layout.
// Signed finish error is positive for a short fill and negative for a reversal.
// Store it in meter widths so pixel resolution cannot change the units of a fit.
internal sealed record NbaReleaseEstimate(double UncertaintyPx, bool WithinUncertainty, bool ExcellentGrade,
    double? ActualAnchorFromHalfMs, double? MsPerWidth, int ResponsePairs,
    double? SuccessfulLowMs, double? SuccessfulHighMs, double? RecoveryMs, int Successes,
    bool TurnSupported, bool ReliableFinish)
{
    internal NbaLiveTiming.FillAdjustment Scale(NbaLiveTiming.FillAdjustment reading)
    {
        // Before two distinguishable input settings have been observed, use
        // the existing one-width step as a proportional starting estimate.
        double gap = ExcellentGrade ? Math.Max(0, reading.GapPx - UncertaintyPx) : reading.GapPx;
        double change = gap / reading.BarPx * (MsPerWidth ?? ShotFeedbackAnalysis.RepeatedMissMs);
        return reading with
        {
            TravelMs = null, SpeedSource = null, WidthMagnitudeMs = change,
            CalculatedDeltaMs = Math.CopySign(change, reading.CalculatedDeltaMs)
        };
    }
}

internal sealed class NbaReleaseResponse
{
    private const int Capacity = 48;
    private sealed record Point(double Correction, double? AnchorMs, double? Error, double Noise,
        double? NearTop, bool Success, bool Miss, int Epoch);
    private sealed record Setting(double Correction, double Anchor, double Error, double Noise, int Epoch, int Count);
    private readonly List<Point> _points = [];
    private string? _key, _path;
    private int _epoch;
    private long _generation;
    private double _delay;

    // Never pool two action configurations, jumpers, layouts, picture sizes
    // or controller stroke durations. Pending grades are never persisted.
    internal bool Bind(Nba2K27ShotProfile? profile, string? fingerprint, FeedbackContext context,
        string group, string layout, NbaMeterFinish finish)
    {
        var receipt = context.Receipt;
        double delay = receipt.DecoderRecoveryMs - receipt.StreamDelayAdjustmentMs;
        string key = FormattableString.Invariant(
            $"{context.ProfileId:N}|{fingerprint}|{receipt.ConfigurationKey}|{group}|{layout}|{receipt.StrokeDurationMs:R}|{finish.SourceWidth}x{finish.SourceHeight}");
        if (_key == key)
        {
            if (_generation == receipt.SessionGeneration && Math.Abs(_delay - delay) < 1) return false;
            // Learn the slope within each stable stream, never from a jump
            // in transport delay between otherwise comparable shots.
            _generation = receipt.SessionGeneration;
            _delay = delay;
            _epoch++;
            return true;
        }
        bool changed = _key is not null;
        _key = key;
        _generation = receipt.SessionGeneration;
        _delay = delay;
        _points.Clear();
        _path = null;
        _epoch = 0;
        if (profile?.MeterTimingDirectory is not { } root || profile.Id != context.ProfileId ||
            finish.SourceWidth <= 0 || finish.SourceHeight <= 0) return changed;
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        _path = Path.Combine(root, "MeterTiming", $"{profile.Id:N}.response-v1.{hash}.json");
        try
        {
            if (!File.Exists(_path)) return changed;
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 0 or > 65536) return changed;
            var saved = JsonSerializer.Deserialize<Point[]>(stream);
            if (saved is not { Length: > 0 and <= Capacity } || saved.Any(p => p is null ||
                !context.CanAdjust(p.Correction) ||
                p.Epoch is < 0 or >= int.MaxValue || p.Noise <= 0 || p.NearTop < 0)) return changed;
            _points.AddRange(saved);
            _epoch = saved.Max(p => p.Epoch) + 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return changed;
    }

    private void Remember(Point point)
    {
        if (_points.Count == Capacity) _points.RemoveAt(0);
        _points.Add(point);
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            Nba2K27ShotProfileStore.WriteAtomically(_path, JsonSerializer.SerializeToUtf8Bytes(_points));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal NbaReleaseEstimate Observe(double correction, double? lateness, string grade,
        string position, NbaMeterFinish finish)
    {
        double width = finish.CapWidthPx;
        double? anchor = finish.AnchorFromHalfMs is { } half && lateness is { } late &&
            double.IsFinite(half + late) ? half + late : null;
        bool excellent = grade == "excellent";
        bool reversed = position == "reversed";
        bool turn = finish.Turn is { Reliable: true };
        double edge = Math.Max(1.5, .09 * width);
        // Half a raster row for quantization, plus the endpoint reader's
        // alignment tolerance. Estimate any repeatable near-rim offset using
        // only previously settled, near-top Excellent results.
        double uncertainty = edge + .5;
        var prior = _points.Where(p => p.NearTop.HasValue).Select(p => p.NearTop!.Value * width).ToArray();
        if (prior.Length >= 3)
        {
            double middle = Median(prior);
            uncertainty = Math.Max(uncertainty, middle + Median(prior.Select(x => Math.Abs(x - middle))));
        }
        string direction = excellent ? reversed ? "slightlyLate" : "slightlyEarly" : grade;
        var measurement = NbaLiveTiming.Measure(direction, finish, out bool resolved);
        bool early = direction is "early" or "slightlyEarly";
        bool clear = !finish.DiscontinuousRise && finish.Samples >= 6 &&
            (!finish.InferredCap || finish.Fill is { Reliable: true });
        bool reliable = clear && resolved && measurement.HasValue &&
            (!excellent || position is "short" or "reversed") &&
            (early || turn || finish.Fill is { Reliable: true, Position: "reversed" } ||
                finish.CapRetreat || finish.FillRetreatPx >= Math.Max(2.5, .14 * width));
        bool near = clear && excellent && !finish.InferredCap && !reversed && !turn && finish.ClosestPx <= edge &&
            finish.StoppedPx <= 2 * edge && finish.Fill is { SettledGapPx: { } end } &&
            Math.Abs(end - finish.StoppedPx) <= edge;
        bool quiet = excellent && clear && (near || reliable && measurement?.GapPx <= uncertainty);
        bool success = excellent && clear && (finish.VerifiedTop || quiet);
        double? error = success ? 0 : reliable && measurement is { } reading
            ? (early ? 1 : -1) * reading.GapPx / width : null;
        if (success || error.HasValue || !excellent)
            Remember(new(correction, anchor, error, uncertainty / width,
                near || finish.VerifiedTop && success ? finish.StoppedPx / width : null,
                success, !excellent, _epoch));

        var (slope, pairs) = Fit();
        // An Excellent at the edge can still be refined. Return to a proven
        // setting only after real misses in the direction of that setting.
        var proven = _points.GroupBy(p => p.Correction)
            .Select(g => new
            {
                Value = g.Key, Wins = g.Count(p => p.Success), Total = g.Count(),
                CurrentWins = g.Count(p => p.Epoch == _epoch && p.Success),
                CurrentMisses = g.Count(p => p.Epoch == _epoch && p.Miss),
                LastMiss = g.Last().Miss
            })
            .Where(g => !g.LastMiss && (g.CurrentWins >= 2 && g.CurrentWins > g.CurrentMisses ||
                g.CurrentMisses == 0 && g.Wins >= 2 && g.Wins * 2 > g.Total))
            .OrderByDescending(g => g.CurrentWins >= 2).ThenByDescending(g => g.CurrentWins)
            .ThenByDescending(g => (double)g.Wins / g.Total).ThenByDescending(g => g.Wins)
            .ThenBy(g => Math.Abs(g.Value - correction)).ToArray();
        var best = proven.FirstOrDefault();
        double? recovery = null;
        if (!excellent && best is not null && best.Value != correction)
        {
            int sign = early ? 1 : -1;
            var target = proven.FirstOrDefault(p => sign * (p.Value - correction) > 0);
            // If this correction is itself proven, let fresh local evidence
            // refine it instead of hopping between known successes.
            if (target is not null && !proven.Any(p => p.Value == correction))
                recovery = target.Value;
        }
        return new(uncertainty, quiet, excellent, anchor, slope, pairs,
            proven.Min(p => (double?)p.Value), proven.Max(p => (double?)p.Value),
            recovery, best?.Wins ?? 0, turn, reliable);
    }

    private (double? Slope, int Pairs) Fit()
    {
        // One vote per distinct setting, even after a long successful run.
        // Only compare observed handoffs against the same half-fill landmark.
        var levels = _points.Where(p => p.Error.HasValue && p.AnchorMs.HasValue)
            .GroupBy(p => (p.Epoch, p.Correction))
            .Select(g => new Setting(g.Key.Correction, Median(g.Select(p => p.AnchorMs!.Value)),
                Median(g.Select(p => p.Error!.Value)), Median(g.Select(p => p.Noise)), g.Key.Epoch, g.Count()))
            .ToArray();
        var ratios = new List<double>();
        bool replicated = false;
        for (int i = 0; i < levels.Length; i++)
        for (int j = 0; j < i; j++)
        {
            var a = levels[i];
            var b = levels[j];
            if (a.Epoch != b.Epoch) continue;
            double shift = b.Anchor - a.Anchor;
            double response = a.Error - b.Error;
            double commanded = b.Correction - a.Correction;
            // Reject pairs where the unexplained variation in actual handoff
            // is as large as the change we deliberately made.
            if (Math.Abs(shift - commanded) >= Math.Abs(commanded) || shift * response <= 0 ||
                Math.Abs(response) <= a.Noise + b.Noise) continue;
            double ratio = shift / response;
            if (!double.IsFinite(ratio)) continue;
            ratios.Add(ratio);
            replicated |= a.Count > 1 && b.Count > 1;
        }
        return (replicated || ratios.Count >= 2 ? Median(ratios) : null, ratios.Count);
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return .5 * sorted[(sorted.Length - 1) / 2] + .5 * sorted[sorted.Length / 2];
    }
}
