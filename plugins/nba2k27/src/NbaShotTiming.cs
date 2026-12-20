using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed class NbaShotTiming
{
    // The composed axes describe what the game saw on the trigger poll.
    // Compare radial travel in 64 bits, including the full negative diagonal.
    internal static bool Moving(VisionTriggerSample? sample) =>
        sample is { Timestamp: > 0 } p &&
        (long)p.ComposedLeftX * p.ComposedLeftX + (long)p.ComposedLeftY * p.ComposedLeftY >= 16384L * 16384;

    internal static bool Deep(string? distance)
    {
        if (distance is null) return false;
        int end = distance.IndexOfAny(['\'', ' ']);
        return end > 0 && int.TryParse(distance.AsSpan(0, end), out int feet) && feet is >= 35 and <= 94;
    }

    // One feedback writer and one capture reader. A moving forecast learns
    // only its residual relative to the correction Studio actually applied.
    // A new run starts from the user's current correction with no offset.
    private sealed record Calibration(long Generation, string Key, double Shared, double? Moving);
    private sealed record Attempt(long Generation, long Token, double Offset);
    private sealed record Classification(long Generation, long Token, bool Deep);
    private volatile Calibration? _calibration;
    private volatile Attempt? _attempt;
    private volatile Classification? _classification;

    internal double MovingOffset(long generation, string key) =>
        _calibration is { Moving: { } moving } c && c.Generation == generation && c.Key == key ? moving - c.Shared : 0;

    internal double BeginMoving(VisionSignalContext context, string key)
    {
        double offset = MovingOffset(context.SessionGeneration, key);
        _attempt = new(context.SessionGeneration, context.ShotToken, offset);
        return offset;
    }

    internal double UsedOffset(VisionActionReceipt receipt) =>
        _attempt is { } a && a.Generation == receipt.SessionGeneration && a.Token == receipt.ShotToken
            ? a.Offset : MovingOffset(receipt.SessionGeneration, receipt.ConfigurationKey);

    internal void Applied(VisionActionReceipt receipt, double shared, double? moving)
    {
        var old = _calibration;
        if (old?.Generation != receipt.SessionGeneration || old.Key != receipt.ConfigurationKey ||
            old.Shared != receipt.CorrectionMs) old = null;
        _calibration = new(receipt.SessionGeneration, receipt.ConfigurationKey, shared, moving ?? old?.Moving);
    }

    internal void Classify(VisionActionReceipt receipt, bool deep) =>
        _classification = new(receipt.SessionGeneration, receipt.ShotToken, deep);

    internal bool? IsDeep(long generation, long token) =>
        _classification is { } shot && shot.Generation == generation && shot.Token == token ? shot.Deep : null;
}
