using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed class NbaShotTiming
{
    // The composed axes describe what the game saw on the trigger poll.
    // Compare radial travel in 64 bits, including the full negative diagonal.
    internal static bool Moving(VisionTriggerSample? sample) =>
        sample is { Timestamp: > 0 } p &&
        (long)p.ComposedLeftX * p.ComposedLeftX + (long)p.ComposedLeftY * p.ComposedLeftY >= 16384L * 16384;

    // Fraction of the tip patch occupied by the selected cap color. The
    // reference patch measured 23 x 21 pixels at a rim-to-foot span of 171.
    internal const double GreenThreshold = 15d / (23 * 21);
    internal const double MinimalGreenSeedMs = -2;
    internal sealed record Attempt(long Generation, long Token, double Offset, bool MeasureGreen, double[] Ratios, double? GreenRatio = null,
        double? OpeningProgress = null)
    {
        internal bool AwaitingGreen => MeasureGreen && !GreenRatio.HasValue;
        internal bool MinimalGreen => GreenRatio is <= GreenThreshold;
        internal NbaGather? Gather { get; init; }
        internal bool MovingAtPress { get; init; }
        internal bool Moving => MovingAtPress || Gather?.Motion is "pullUp" or "fadeaway";
        internal string? Variant => Gather?.Variant(Moving, MinimalGreen);
    }

    // A late banner must describe its own opening even after the next press.
    // Only the capture worker writes an attempt, and each snapshot is immutable.
    private const int HistorySize = 8;
    private readonly Attempt?[] _attempts = new Attempt?[HistorySize];
    private sealed record Calibration(long Generation, string Key, double Shared, double? Moving, double? MinimalGreen,
        Dictionary<string, double>? Variants);
    private volatile Calibration? _calibration;
    private volatile VisionActionReceipt? _confirmed;

    internal Attempt? Find(long generation, long token)
    {
        var shot = Volatile.Read(ref _attempts[(int)token & (HistorySize - 1)]);
        return shot?.Generation == generation && shot.Token == token ? shot : null;
    }

    private Attempt Publish(Attempt shot)
    {
        Volatile.Write(ref _attempts[(int)shot.Token & (HistorySize - 1)], shot);
        return shot;
    }

    internal double MovingOffset(long generation, string key) =>
        _calibration is { Moving: { } moving } c && c.Generation == generation && c.Key == key ? moving - c.Shared : 0;

    // Studio applies the normal correction once. Seed relative to that value,
    // then preserve the learned absolute correction when normal timing moves.
    internal double MinimalGreenOffset(long generation, string key) =>
        _calibration is { MinimalGreen: { } minimal } c && c.Generation == generation && c.Key == key
            ? minimal - c.Shared : MinimalGreenSeedMs;

    internal Attempt Begin(VisionSignalContext context, string key, bool moving, bool measureGreen = true) =>
        Publish(new(context.SessionGeneration, context.ShotToken, moving ? MovingOffset(context.SessionGeneration, key) : 0,
            measureGreen, []) { MovingAtPress = moving });

    internal double Offset(Attempt shot, string key)
    {
        if (shot.Variant is { } lane)
        {
            if (_calibration is { Variants: { } learned } c && c.Generation == shot.Generation && c.Key == key &&
                learned.TryGetValue(lane, out double correction)) return correction - c.Shared;
            return shot.MinimalGreen ? MinimalGreenSeedMs : 0;
        }
        return shot.MinimalGreen ? MinimalGreenOffset(shot.Generation, key)
            : shot.Moving ? MovingOffset(shot.Generation, key) : 0;
    }

    internal Attempt LockGather(Attempt shot, string key, NbaGather gather)
    {
        if (shot.Gather is not null || shot.Ratios.Length != 0) return shot;
        shot = shot with { Gather = gather };
        return Publish(shot with { Offset = Offset(shot, key) });
    }

    internal Attempt RestartOpening(Attempt shot) => shot.AwaitingGreen ? Publish(shot with { Ratios = [], OpeningProgress = null }) : shot;

    internal Attempt ObserveGreen(Attempt shot, string key, double ratio, double? progress = null)
    {
        if (!shot.AwaitingGreen || !double.IsFinite(ratio) || ratio is < 0 or > 1) return shot;
        double[] samples = [.. shot.Ratios, ratio];
        if (samples.Length == 1) shot = shot with { OpeningProgress = progress };
        if (samples.Length < 3) return Publish(shot with { Ratios = samples });

        // The median implements two votes out of three, including equality.
        double a = samples[0], b = samples[1];
        double median = Math.Clamp(ratio, Math.Min(a, b), Math.Max(a, b));
        shot = shot with { Ratios = samples, GreenRatio = median };
        return Publish(shot.MinimalGreen ? shot with { Offset = Offset(shot, key) } : shot);
    }

    internal void Applied(VisionActionReceipt receipt, double shared, double? moving, double? minimalGreen = null)
    {
        var old = _calibration;
        if (old?.Generation != receipt.SessionGeneration || old.Key != receipt.ConfigurationKey ||
            old.Shared != receipt.CorrectionMs) old = null;
        var variants = old?.Variants;
        if (Find(receipt.SessionGeneration, receipt.ShotToken)?.Variant is { } lane && (minimalGreen ?? moving) is { } value)
        {
            // Do not publish mutable state to the capture thread.
            variants = variants is null ? [] : new(variants);
            variants[lane] = value;
            minimalGreen = moving = null;
        }
        _calibration = new(receipt.SessionGeneration, receipt.ConfigurationKey, shared,
            moving ?? old?.Moving, minimalGreen ?? old?.MinimalGreen, variants);
    }

    internal void Confirm(VisionActionReceipt receipt) => _confirmed = receipt;
    internal bool Confirmed(long generation, long token) =>
        _confirmed is { } shot && shot.SessionGeneration == generation && shot.ShotToken == token;
}
