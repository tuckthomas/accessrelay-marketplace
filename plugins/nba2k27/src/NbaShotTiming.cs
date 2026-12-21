using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

// Normal timing is saved by Studio under the same action key. Keep the
// other groups absolute so a later normal adjustment cannot shift them.
internal sealed record NbaTimingPreset(double? Moving, double? MinimalGreen, Dictionary<string, double>? Variants)
{
    private static bool ValidTime(double? value) => value is null ||
        double.IsFinite(value.Value) && Math.Abs(value.Value) * System.Diagnostics.Stopwatch.Frequency / 1000 < long.MaxValue;
    internal bool Valid => ValidTime(Moving) && ValidTime(MinimalGreen) &&
        Variants?.Any(v => v.Key.Length is 0 or > 128 || !ValidTime(v.Value)) != true;
}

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
        internal double? StartingCorrectionMs { get; init; }
        internal bool Competitive { get; init; }
        internal NbaMovement? Movement { get; init; }
        internal bool MinimalGreen => GreenRatio is <= GreenThreshold && !(Competitive && Moving);
        internal NbaGather? Gather { get; init; }
        internal NbaPoseOptions Pose { get; init; } = new();
        internal bool MovingAtPress { get; init; }
        internal bool Moving => MovingAtPress || Movement?.QuickStop == true ||
            Pose.ShotGrouping && Gather?.Motion is "pullUp" or "fadeaway";
        internal string? Variant => Pose.ShotGrouping ? Gather?.Variant(Moving, MinimalGreen) : null;
        internal string? Lane => !Competitive ? Variant :
            Variant is { } pose ? "match." + pose :
            Movement?.QuickStop == true ? "match.quickStop" :
            Moving ? Movement?.SprintReleaseMs <= 150 ? "match.sprintRelease" : "match.pullUp" :
            MinimalGreen ? MatchMinimal : null;
    }

    // A late banner must describe its own opening even after the next press.
    // Only the capture worker writes an attempt, and each snapshot is immutable.
    private const int HistorySize = 8;
    private readonly Attempt?[] _attempts = new Attempt?[HistorySize];
    private sealed record Calibration(long Generation, string Key, double Shared, double? Moving, double? MinimalGreen,
        Dictionary<string, double>? Variants);
    internal const string MatchMinimal = "match.minimalGreen";
    private sealed record Layout(long Generation, string Key, long Token, bool Coverage);
    private volatile Layout? _layout;
    private volatile Calibration? _calibration;
    private sealed record StartingValues(double Shared, double? Distance, double? Coverage, int Width, int Height);
    private volatile StartingValues? _starting;
    internal void ClearStartingValues() => _starting = null;
    private string? _predictorKey;
    private volatile VisionActionReceipt? _confirmed;
    internal volatile NbaPoseOptions? PoseOptions;

    internal void StartPredictor(string key, VisionSettings settings, NbaMeterSettings meter, Nba2K27ShotProfile? profile = null)
    {
        _predictorKey = key;
        PoseOptions = meter.PoseOptions;
        _confirmed = null;
        _layout = null;
        Array.Clear(_attempts);
        _calibration = meter.TimingPresets?.GetValueOrDefault(key) is { } preset
            ? new(0, key, settings.FeedbackCorrection(key, true), preset.Moving, preset.MinimalGreen, preset.Variants)
            : null;
        _starting = null;
        if (profile is null || !meter.AutoOcrTiming || meter.InputMode != "rhythm" ||
            settings.FeedbackTimingCorrections?.ContainsKey(key) == true || settings.CorrectionMs != 0) return;
        int width = meter.CalibratedWidth, height = meter.CalibratedHeight;
        double? Start(string layout) => NbaReleaseResponse.StartingCorrection(profile, key, layout,
            meter.EffectiveStrokeMs(settings), width, height);
        _starting = new(settings.FeedbackCorrection(key, true), Start("distance"),
            profile.IsOnline ? Start("coverage") : null, width, height);
    }

    internal NbaTimingPreset? Snapshot(string key, long generation, double shared) =>
        _calibration is { } live && live.Key == key && live.Shared == shared &&
            (live.Generation == generation || _predictorKey == key && live.Generation < generation)
            ? new(live.Moving, live.MinimalGreen, live.Variants) : null;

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

    internal void ObserveLayout(VisionActionReceipt receipt, bool coverage)
    {
        if (_layout is { } prior && (prior.Generation > receipt.SessionGeneration ||
            prior.Generation == receipt.SessionGeneration && prior.Token >= receipt.ShotToken)) return;
        _layout = new(receipt.SessionGeneration, receipt.ConfigurationKey, receipt.ShotToken, coverage);
    }

    internal Attempt Begin(VisionSignalContext context, string key, bool moving, bool measureGreen = true,
        bool scoreboard = false, bool online = true, NbaPoseOptions? pose = null)
    {
        // Pause/resume advances the controller generation within a single
        // predictor. Carry corrections only, never pending grades or backups.
        if (_predictorKey == key && _calibration is { } current && current.Key == key &&
            current.Generation < context.SessionGeneration)
            _calibration = current with { Generation = context.SessionGeneration };
        bool match = online && measureGreen && (scoreboard || _layout is { Coverage: true } layout &&
            layout.Generation == context.SessionGeneration && layout.Key == key && layout.Token < context.ShotToken);
        var shot = new Attempt(context.SessionGeneration, context.ShotToken, 0, measureGreen, [])
        {
            MovingAtPress = moving, Competitive = match, Pose = pose ?? PoseOptions ?? new(),
            Movement = match ? NbaMovement.Read(context.TriggerSample) : null
        };
        return Publish(shot with { Offset = Offset(shot, key) });
    }

    internal double LaneOffset(long generation, string key, string lane, double seed = 0) =>
        _calibration is { Variants: { } learned } c && c.Generation == generation && c.Key == key &&
            learned.TryGetValue(lane, out double correction) ? correction - c.Shared : seed;

    internal double Offset(Attempt shot, string key)
    {
        if (shot.Lane is { } lane)
            return LaneOffset(shot.Generation, key, lane, !shot.Competitive && shot.MinimalGreen ? MinimalGreenSeedMs : 0);
        return shot.MinimalGreen ? MinimalGreenOffset(shot.Generation, key)
            : shot.Moving ? MovingOffset(shot.Generation, key) : 0;
    }

    internal Attempt LockGather(Attempt shot, string key, NbaGather gather)
    {
        if (!shot.Pose.Enabled || shot.Gather is not null || shot.Ratios.Length != 0) return shot;
        shot = shot with { Gather = gather };
        return Publish(shot with { Offset = Offset(shot, key) });
    }

    internal Attempt RestartOpening(Attempt shot) => shot.AwaitingGreen ? Publish(shot with { Ratios = [], OpeningProgress = null }) : shot;

    internal Attempt ObserveGreen(Attempt shot, string key, double ratio, double? progress = null,
        int width = 0, int height = 0)
    {
        if (!shot.AwaitingGreen || !double.IsFinite(ratio) || ratio is < 0 or > 1) return shot;
        double[] samples = [.. shot.Ratios, ratio];
        if (samples.Length == 1) shot = shot with { OpeningProgress = progress };
        if (samples.Length < 3) return Publish(shot with { Ratios = samples });

        // The median implements two votes out of three, including equality.
        double a = samples[0], b = samples[1];
        double median = Math.Clamp(ratio, Math.Min(a, b), Math.Max(a, b));
        shot = shot with { Ratios = samples, GreenRatio = median };
        // Apply only the difference from Studio's starting correction, after
        // movement, layout and the actual visible green window are known.
        if (median > GreenThreshold && !shot.Moving && shot.Lane is null && key == _predictorKey &&
            _starting is { } start && start.Width == width && start.Height == height &&
            (shot.Competitive ? start.Coverage : start.Distance) is { } value && value != start.Shared)
            return Publish(shot with { StartingCorrectionMs = value, Offset = value - start.Shared });
        return Publish(shot.MinimalGreen ? shot with { Offset = Offset(shot, key) } : shot);
    }

    internal void Applied(VisionActionReceipt receipt, double shared, double? moving, double? minimalGreen = null)
    {
        if (moving is null && minimalGreen is null && _predictorKey == receipt.ConfigurationKey)
            ClearStartingValues();
        var old = _calibration;
        if (old?.Generation != receipt.SessionGeneration || old.Key != receipt.ConfigurationKey ||
            old.Shared != receipt.CorrectionMs) old = null;
        var variants = old?.Variants;
        if (Find(receipt.SessionGeneration, receipt.ShotToken)?.Lane is { } lane && (minimalGreen ?? moving) is { } value)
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
