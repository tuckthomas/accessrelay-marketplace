using System.Diagnostics;
using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed record NbaMeterFinish(long Generation, long Token, long Anchor, long Landmark,
    string Position, double ClosestPx, double StoppedPx, double CapWidthPx, int Samples);

// Shared by the capture and feedback workers for just the selected shot profile.
// A banner can arrive more than a second after the stick returned to neutral.
internal sealed class NbaMeterEvidence
{
    private volatile NbaMeterFinish? _finish;
    private volatile Reference? _reference;
    private sealed record Reference(long Generation, string Key, long PressToAnchor, long LandmarkToAnchor);

    internal void Publish(NbaMeterFinish finish) => _finish = finish;
    internal NbaMeterFinish? Match(VisionActionReceipt receipt) =>
        _finish is { } result && result.Generation == receipt.SessionGeneration &&
        result.Token == receipt.ShotToken && result.Anchor == receipt.AnchorTimestamp ? result : null;

    internal void Forget() => _reference = null;
    internal void Remember(VisionActionReceipt receipt, NbaMeterFinish finish)
    {
        if (receipt.TriggerSample is not { } press || receipt.Outcome != VisionActionOutcome.Completed ||
            !receipt.EligibleForFeedback || receipt.UsedCaptureGapTiming || receipt.UsedTimingBackup || finish.Position != "top" ||
            finish.Anchor <= press.Timestamp || press.Timestamp <= 0) return;
        long fromMeter = finish.Landmark > press.Timestamp && finish.Landmark < finish.Anchor
            ? finish.Anchor - finish.Landmark : 0;
        _reference = new(receipt.SessionGeneration, receipt.ConfigurationKey, finish.Anchor - press.Timestamp, fromMeter);
    }

    internal long? Backup(VisionSignalContext context, string key, long landmark)
    {
        var prior = _reference;
        if (prior is null || !context.Armed || context.ShotToken <= 0 || prior.Key != key ||
            context.ShotStartedTimestamp <= 0 || prior.Generation != context.SessionGeneration) return null;
        return landmark >= context.ShotStartedTimestamp && prior.LandmarkToAnchor > 0
            ? landmark + prior.LandmarkToAnchor : context.ShotStartedTimestamp + prior.PressToAnchor;
    }
}

// Passive observation continues past the controller anchor. The timing model's
// target is a prediction landmark, not the outside edge of the meter.
internal sealed class NbaMeterEndpoint(NbaMeterEvidence evidence)
{
    private readonly double[] _recent = new double[5];
    private long _generation, _token, _anchor, _landmark, _lastRead, _closestAt;
    private double _x, _y, _bar, _closest, _side;
    private int _samples, _consecutive;
    private bool _approached, _continuous;
    internal bool Active => _anchor > 0;

    internal void Reset() => _anchor = 0;

    internal void Begin(VisionSignalContext context, NbaMeterDetector.Measurement meter, long landmark)
    {
        if (meter.InferredCap || !meter.MeasuredFill || meter.Thickness < 5 ||
            context.StrokeAnchorTimestamp <= 0 || context.ShotToken == 0) return;
        _generation = context.SessionGeneration;
        _token = context.ShotToken;
        _anchor = context.StrokeAnchorTimestamp;
        _landmark = landmark;
        _x = meter.TargetX; _y = meter.TargetY;
        _bar = meter.Thickness;
        _side = meter.Bow == 0 ? 0 : Math.Sign(meter.Bow);
        _samples = _consecutive = 0;
        _lastRead = _closestAt = 0;
        _closest = double.PositiveInfinity;
        _approached = meter.Progress < .75;
        _continuous = true;
    }

    internal void Observe(INbaMeterDetector detector, ReadOnlySpan<byte> pixels, int width, int height,
        int stride, long ticks, VisionSignalContext context)
    {
        if (!Active) return;
        double elapsed = (ticks - _anchor) * 1000d / Stopwatch.Frequency;
        if (!context.Armed || _generation != context.SessionGeneration ||
            context.ShotToken != 0 && context.ShotToken != _token || elapsed > 680)
        { Reset(); return; }
        if (detector.ReadEndpoint(pixels, width, height, stride, ref _x, ref _y, _side, _bar) is not { } gap) return;
        if (elapsed < 0) return;
        if (gap >= .70 * _bar && _closest > .55 * _bar) _approached = true;
        if (_lastRead > 0 && (ticks - _lastRead) * 1000d / Stopwatch.Frequency > 42)
        {
            _consecutive = 0;
            if (_closest > .25 * _bar) _continuous = false;
        }
        if (_lastRead == 0 && gap < .70 * _bar) _continuous = false;
        if (gap < _closest) { _closest = gap; _closestAt = ticks; }
        _lastRead = ticks;
        _recent[_samples++ % _recent.Length] = gap;
        _consecutive++;
        // Wait for the transverse tempo marker to move away and the fill to
        // settle. A single bright pixel or one top frame is insufficient.
        if (elapsed < 390 || _samples < 6 || _consecutive < _recent.Length || !_approached) return;
        Span<double> settled = stackalloc double[5];
        _recent.CopyTo(settled);
        settled.Sort();
        double tolerance = Math.Max(1.5, .09 * _bar);
        if (settled[3] - settled[1] > tolerance) return;
        double stop = settled[2];
        string position = stop <= tolerance ? "top"
            : stop - _closest >= Math.Max(2.5, .14 * _bar) && _closest < .40 * _bar &&
                (ticks - _closestAt) * 1000d / Stopwatch.Frequency >= 50 ? "reversed"
            : _continuous && stop >= tolerance + 1 && stop - _closest <= tolerance ? "short"
            : "unresolved";
        evidence.Publish(new(_generation, _token, _anchor, _landmark, position, _closest, stop, _bar, _samples));
        if (position != "unresolved") Reset();
    }
}
