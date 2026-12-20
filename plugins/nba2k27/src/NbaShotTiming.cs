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

    // Only the feedback worker publishes a calibration. Independent absolute
    // settings translate to offsets from the correction applied by Studio.
    private sealed record Calibration(long Generation, string Key, double Shared, double? Moving, double? Deep);
    private sealed record Opening(double X, double Y, double Span, int Side);
    private sealed record Attempt(long Generation, long Token, double Offset, Opening? Meter = null, bool Deep = false);
    private sealed record Classification(long Generation, long Token, bool Deep, string Key, long Press, Opening? Meter);
    private volatile Calibration? _calibration;
    private volatile Attempt? _attempt;
    private volatile Classification? _classification;

    internal double MovingOffset(long generation, string key) =>
        _calibration is { Moving: { } moving } c && c.Generation == generation && c.Key == key ? moving - c.Shared : 0;

    internal double DeepOffset(long generation, string key) =>
        _calibration is { Deep: { } deep } c && c.Generation == generation && c.Key == key ? deep - c.Shared : 0;

    internal double Begin(VisionSignalContext context, string key, bool moving)
    {
        double offset = moving ? MovingOffset(context.SessionGeneration, key) : 0;
        _attempt = new(context.SessionGeneration, context.ShotToken, offset);
        return offset;
    }

    // Distance is printed after release. Only infer a repeat at the same spot
    // on the very next press. Neither cap color nor later frames can switch it.
    internal bool LockOpening(VisionSignalContext context, string key, NbaMeterDetector.Shell shell, out double offset)
    {
        offset = 0;
        if (_attempt is not { Meter: null } shot || shot.Generation != context.SessionGeneration ||
            shot.Token != context.ShotToken || context.TriggerSample is not { Timestamp: > 0 } trigger) return false;
        var now = new Opening(shell.RimX, shell.Rim, shell.Span, Math.Sign(shell.Curvature));
        bool repeat = _classification is { Deep: true, Meter: { } last } prior && prior.Key == key &&
            prior.Generation == shot.Generation && prior.Token + 1 == shot.Token &&
            trigger.Timestamp > prior.Press && trigger.Timestamp - prior.Press <= 15 * System.Diagnostics.Stopwatch.Frequency &&
            last.Side == now.Side && now.Span / last.Span is >= .92 and <= 1.08 &&
            double.Hypot(now.X - last.X, now.Y - last.Y) <= .36 * last.Span;
        if (repeat) offset = DeepOffset(shot.Generation, key);
        _attempt = shot with { Meter = now, Deep = repeat, Offset = offset };
        return repeat;
    }

    internal bool UsedDeep(long generation, long token) =>
        _attempt is { Deep: true } a && a.Generation == generation && a.Token == token;

    internal double UsedOffset(VisionActionReceipt receipt) =>
        _attempt is { } a && a.Generation == receipt.SessionGeneration && a.Token == receipt.ShotToken
            ? a.Offset : Moving(receipt.TriggerSample) ? MovingOffset(receipt.SessionGeneration, receipt.ConfigurationKey) : 0;

    internal void Applied(VisionActionReceipt receipt, double shared, double? moving, double? deep = null)
    {
        var old = _calibration;
        if (old?.Generation != receipt.SessionGeneration || old.Key != receipt.ConfigurationKey ||
            old.Shared != receipt.CorrectionMs) old = null;
        _calibration = new(receipt.SessionGeneration, receipt.ConfigurationKey, shared, moving ?? old?.Moving, deep ?? old?.Deep);
    }

    internal void Classify(VisionActionReceipt receipt, bool deep)
    {
        var opening = _attempt is { } a && a.Generation == receipt.SessionGeneration && a.Token == receipt.ShotToken
            ? a.Meter : null;
        _classification = new(receipt.SessionGeneration, receipt.ShotToken, deep, receipt.ConfigurationKey,
            receipt.TriggerSample?.Timestamp ?? 0, opening);
    }

    internal bool? IsDeep(long generation, long token) =>
        _classification is { } shot && shot.Generation == generation && shot.Token == token ? shot.Deep : null;
}
