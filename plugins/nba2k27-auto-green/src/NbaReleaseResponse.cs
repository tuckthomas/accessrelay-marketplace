using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// The feedback worker owns one response per timing group and HUD layout.
// Signed finish error is positive for a short fill and negative for a reversal.
// Fit signed travel times separately from the normalized width fallback.
internal sealed record NbaReleaseEstimate(double UncertaintyPx, bool WithinUncertainty, bool ExcellentGrade,
    double? ActualAnchorFromHalfMs, double? MsPerWidth, int ResponsePairs,
    double? SuccessfulLowMs, double? SuccessfulHighMs, double? RecoveryMs, int Successes,
    bool TurnSupported, bool ReliableFinish, double? TravelGain = null, int TravelPairs = 0,
    bool HasNearbyCurrentEpochSuccess = false, int NearbyCurrentEpochSuccesses = 0)
{
    internal bool IsProvenNear(double correctionMs, double toleranceMs = 4) =>
        (SuccessfulLowMs is { } low && SuccessfulHighMs is { } high &&
            correctionMs >= low - toleranceMs && correctionMs <= high + toleranceMs) ||
        NearbyCurrentEpochSuccesses >= 2;
    internal NbaLiveTiming.FillAdjustment Scale(NbaLiveTiming.FillAdjustment reading)
    {
        // A measured millisecond of travel is the initial estimate. Learn
        // how much the controller handoff actually has to move per travel ms.
        // Retain raw travel for the log and a width estimate for mixed pairs.
        double gap = ExcellentGrade ? Math.Max(0, reading.GapPx - UncertaintyPx) : reading.GapPx;
        double widthMs = gap / reading.BarPx * (MsPerWidth ?? NbaLiveTiming.FallbackMsPerWidth);
        double change = reading.TravelMs is { } ms && reading.GapPx > 0
            ? ms * (gap / reading.GapPx) * (TravelGain ?? 1) : widthMs;
        return reading with
        {
            WidthMagnitudeMs = widthMs, LearnedWidth = MsPerWidth.HasValue,
            LearnedTravel = TravelGain.HasValue,
            CalculatedDeltaMs = Math.CopySign(change, reading.CalculatedDeltaMs)
        };
    }
}

internal sealed class NbaReleaseResponse
{
    private const int Capacity = 48;
    // Only for recovering old history when the profile has no saved timing.
    private const int HistoryRecoveryCount = 4;
    // Settings closer than this differ by less than one shot varies.
    private const double MinimumSpreadMs = 4;
    // Recorded shortfalls at one unchanged setting differ by about this much.
    private const double TravelScatterMs = 9;
    private const double PriorDeviation = .5, MinimumTravelGain = .5, MaximumTravelGain = 1.5;
    private sealed record Point(double Correction, double? AnchorMs, double? Error, double Noise,
        double? NearTop, bool Success, bool Miss, int Epoch, bool? Settled = null,
        double? Travel = null, double? TravelNoise = null);
    private sealed record Setting(double Correction, double Anchor, double Error, double Noise, int Epoch, int Count);
    private readonly List<Point> _points = [];
    private string? _key, _path;
    private int _epoch;
    private long _generation;
    private double _delay;

    private static string Identity(Guid? id, string? fingerprint, string action, string group,
        string layout, double stroke, int width, int height) => FormattableString.Invariant(
        $"{id:N}|{fingerprint}|{action}|{group}|{layout}|{stroke:R}|{width}x{height}");

    private static string CachePath(string root, Guid id, string key)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(root, "MeterTiming", $"{id:N}.response-v1.{hash}.json");
    }

    private static Point[] Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 0 or > 65536) return [];
            var saved = JsonSerializer.Deserialize<Point[]>(stream);
            if (saved is not { Length: > 0 and <= Capacity } || saved.Any(p => p is null ||
                !double.IsFinite(p.Correction) || Math.Abs(p.Correction) * System.Diagnostics.Stopwatch.Frequency / 1000 >= long.MaxValue ||
                p.Epoch is < 0 or >= int.MaxValue || p.Noise <= 0 || p.NearTop < 0)) return [];
            return saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    // Read once when the predictor is created. A cold start can reuse the
    // most recent sustained setting, never an isolated maximum win rate.
    internal static double? StartingCorrection(Nba2K27ShotProfile profile, string action, string layout,
        double stroke, int width, int height)
    {
        if (profile.MeterTimingDirectory is not { } root || width <= 0 || height <= 0) return null;
        var key = Identity(profile.Id, profile.ConfigurationFingerprint, action, "stationary", layout, stroke, width, height);
        var saved = Load(CachePath(root, profile.Id, key));
        if (saved.Length < HistoryRecoveryCount || !saved[^1].Success) return null;
        var latest = saved[^1];
        int run = 0;
        foreach (var p in saved.Reverse())
        {
            if (p.Epoch != latest.Epoch || p.Correction != latest.Correction || p.Miss) break;
            // 2.1.46 stored NearTop only for a visible near-rim plateau or
            // a verified top. It had no explicit Settled field.
            run = p.Success && (p.Settled ?? p.NearTop.HasValue) ? run + 1 : 0;
            if (run >= HistoryRecoveryCount) return latest.Correction;
        }
        return null;
    }

    // Never pool two action configurations, jumpers, layouts, picture sizes
    // or controller stroke durations. Pending grades are never persisted.
    internal bool Bind(Nba2K27ShotProfile? profile, string? fingerprint, FeedbackContext context,
        string group, string layout, NbaMeterFinish finish)
    {
        var receipt = context.Receipt;
        double delay = receipt.DecoderRecoveryMs - receipt.StreamDelayAdjustmentMs;
        // Base StrokeDurationMs is already hashed in ConfigurationKey; pooling across
        // dynamic velocity scaling and auto-tuned tempo prevents wiping response pairs.
        const double nominalStroke = 0;
        string key = Identity(context.ProfileId, fingerprint, receipt.ConfigurationKey, group,
            layout, nominalStroke, finish.SourceWidth, finish.SourceHeight);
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
        _path = CachePath(root, profile.Id, key);
        var saved = Load(_path);
        if (saved.Length == 0 || saved.Any(p => !context.CanAdjust(p.Correction))) return changed;
        _points.AddRange(saved);
        _epoch = saved.Max(p => p.Epoch) + 1;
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
        string position, NbaMeterFinish finish, bool eligibleForStart = false, bool learn = true)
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
        // Measure already checks the independent strip or a stable, distant
        // ribbon when the tip is inferred. A hidden cap alone cannot veto it.
        bool clear = !finish.DiscontinuousRise && finish.Samples >= 6 &&
            (!finish.InferredCap || resolved || finish.Fill is { Reliable: true });
        bool reliable = finish.Samples >= 6 && resolved && measurement.HasValue &&
            (!excellent || clear && position is ("short" or "reversed")) &&
            (early || turn || measurement.Value.TravelMs.HasValue ||
                !excellent && (finish.InferredCap || finish.Position == "unresolved") ||
                finish.Fill is { Reliable: true, Position: "reversed" } ||
                finish.CapRetreat || finish.FillRetreatPx >= Math.Max(2.5, .14 * width));
        bool near = excellent && finish.SettledWithin(uncertainty);
        bool quiet = near || excellent && clear && !reversed && reliable && measurement?.GapPx <= uncertainty;
        bool success = excellent && (near || clear && (finish.VerifiedTop || quiet));
        // A stable endpoint can support the setting even if a jump during the
        // rise makes its timing unsuitable for learning a response slope.
        double? error = !clear ? null : success ? 0 : reliable && measurement is { } reading
            ? (early ? 1 : -1) * reading.GapPx / width : null;
        double? travel = null, travelNoise = null;
        if (error.HasValue && measurement is { TravelMs: { } duration, GapPx: > 0 } timed)
        {
            travel = success ? 0 : early ? duration : -duration;
            travelNoise = duration * uncertainty / timed.GapPx;
        }
        else if (error == 0 && (finish.FillSpeedPxPerMs ?? finish.ApproachSpeedPxPerMs) is { } speed &&
            speed > 0 && double.IsFinite(uncertainty / speed))
        {
            travel = 0;
            travelNoise = uncertainty / speed;
        }
        if (learn && (success || error.HasValue || !excellent))
            Remember(new(correction, anchor, error, uncertainty / width,
                near || finish.VerifiedTop && success ? finish.StoppedPx / width : null,
                success, !excellent, _epoch, eligibleForStart && success && (near || finish.VerifiedTop),
                travel, travelNoise));

        var (slope, pairs) = Fit(travel: false);
        var (gain, travelPairs) = Fit(travel: true);
        // An Excellent at the edge can still be refined. Return to a proven
        // setting only after real misses in the direction of that setting.
        var proven = _points.GroupBy(p => p.Correction)
            .Select(g => new
            {
                Value = g.Key, Wins = g.Count(p => p.Success), Total = g.Count(),
                CurrentWins = g.Count(p => p.Epoch == _epoch && p.Success),
                CurrentMisses = g.Count(p => p.Epoch == _epoch && p.Miss),
            })
            .Where(g => g.CurrentWins >= 2 && g.CurrentWins > g.CurrentMisses ||
                g.CurrentMisses == 0 && g.Wins >= 2 && g.Wins * 2 > g.Total)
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
            {
                bool currentEpochHasSuccess = _points.Any(p => p.Epoch == _epoch && p.Success);
                bool currentSucceededHere = _points.Any(p => p.Epoch == _epoch && p.Correction == correction && p.Success);
                bool staleEpochTarget = target.CurrentWins == 0 && currentEpochHasSuccess &&
                    (currentSucceededHere || !_points.Any(p => p.Epoch == _epoch && p.Success && Math.Abs(p.Correction - target.Value) <= 15));
                if (!staleEpochTarget)
                    recovery = target.Value;
            }
        }
        bool hasNearbyCurrentSuccess = _points.Any(p => p.Epoch == _epoch && p.Success && Math.Abs(p.Correction - correction) <= 12);
        int closeCurrentSuccesses = _points.Count(p => p.Epoch == _epoch && p.Success && Math.Abs(p.Correction - correction) <= 8);
        return new(uncertainty, quiet, excellent, anchor, slope, pairs,
            proven.Min(p => (double?)p.Value), proven.Max(p => (double?)p.Value),
            recovery, best?.Wins ?? 0, turn, reliable, gain, travelPairs,
            hasNearbyCurrentSuccess, closeCurrentSuccesses);
    }

    private (double? Slope, int Pairs) Fit(bool travel)
    {
        // One vote per distinct setting, even after a long successful run.
        // Only compare observed handoffs against the same half-fill landmark.
        // Earlier caches only have widths. Never treat them as travel times.
        var levels = _points.Where(p => p.Error.HasValue && p.AnchorMs.HasValue &&
                (!travel || p.Travel.HasValue && p.TravelNoise > 0))
            .GroupBy(p => (p.Epoch, p.Correction))
            .Select(g => new Setting(g.Key.Correction, Median(g.Select(p => p.AnchorMs!.Value)),
                Median(g.Select(p => travel ? p.Travel!.Value : p.Error!.Value)),
                Median(g.Select(p => travel ? p.TravelNoise!.Value : p.Noise)), g.Key.Epoch, g.Count()))
            .ToArray();
        // Fit every setting together instead of keeping only the pairs that agree.
        // The commanded correction is the reference, so ordinary variation in the
        // observed handoff cannot flatten the slope.
        double spread = 0, moved = 0, fell = 0, noise = 0;
        int pairs = 0, shots = 0;
        bool replicated = false;
        foreach (var epoch in levels.GroupBy(level => level.Epoch))
        {
            var settings = epoch.ToArray();
            int before = pairs;
            for (int i = 0; i < settings.Length; i++)
            for (int j = 0; j < i; j++)
            {
                if (Math.Abs(settings[i].Correction - settings[j].Correction) < MinimumSpreadMs) continue;
                pairs++;
                replicated |= settings[i].Count > 1 && settings[j].Count > 1;
            }
            if (pairs == before) continue;
            double weight = settings.Sum(level => level.Count);
            double correction = settings.Sum(level => level.Count * level.Correction) / weight;
            double anchor = settings.Sum(level => level.Count * level.Anchor) / weight;
            double error = settings.Sum(level => level.Count * level.Error) / weight;
            foreach (var level in settings)
            {
                double change = level.Count * (level.Correction - correction);
                spread += change * (level.Correction - correction);
                moved += change * (level.Anchor - anchor);
                fell -= change * (level.Error - error);
                noise += level.Count * level.Noise * level.Noise;
                shots += level.Count;
            }
        }
        // Without a second comparison, or when the handoff did not follow the
        // commanded change, the readings say nothing about the response.
        if (!replicated && pairs < 2 || moved < .5 * spread) return (null, pairs);
        // A later handoff must reduce the signed shortfall. A zero or
        // reversed response is evidence against using either multiplier.
        if (fell <= 0 || !double.IsFinite(fell + moved + spread)) return (null, pairs);
        if (!travel) return (moved / fell, pairs);
        // One millisecond of travel should need one of handoff. Move away from
        // that only as far as the evidence outweighs shot-to-shot variation.
        double variance = noise / shots + TravelScatterMs * TravelScatterMs;
        double evidence = moved * moved / spread / variance;
        const double prior = 1 / (PriorDeviation * PriorDeviation);
        double slope = (evidence * (fell / moved) + prior) / (evidence + prior);
        return (slope <= 1 / MaximumTravelGain ? MaximumTravelGain
            : Math.Max(MinimumTravelGain, 1 / slope), pairs);
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return .5 * sorted[(sorted.Length - 1) / 2] + .5 * sorted[sorted.Length / 2];
    }
}
