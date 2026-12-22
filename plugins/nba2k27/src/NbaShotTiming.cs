using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Studio stores one normal timing per action. Group values remain absolute
// in the profile, including profiles written before competitive sharing.
internal sealed record NbaTimingPreset(double? Moving, double? MinimalGreen, Dictionary<string, double>? Variants)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SharedMatchGroups { get; init; }
    private static bool ValidTime(double? value) => value is null ||
        double.IsFinite(value.Value) && Math.Abs(value.Value) * System.Diagnostics.Stopwatch.Frequency / 1000 < long.MaxValue;
    internal bool Valid => ValidTime(Moving) && ValidTime(MinimalGreen) &&
        SharedMatchGroups?.Any(name => name is null || !name.StartsWith("match.", StringComparison.Ordinal) ||
            Variants?.ContainsKey(name) != true) != true &&
        Variants?.Any(v => v.Key.Length is 0 or > 128 || !ValidTime(v.Value)) != true;
}

internal sealed class NbaShotTiming
{
    // The composed axes describe what the game saw on the trigger poll.
    // Compare radial travel in 64 bits, including the full negative diagonal.
    internal static bool Moving(VisionTriggerSample? sample) =>
        sample is { Timestamp: > 0 } p &&
        (long)p.ComposedLeftX * p.ComposedLeftX + (long)p.ComposedLeftY * p.ComposedLeftY >= 16384L * 16384;

    // The history ends with the composed poll that started this shot. Earlier
    // LT presses and later changes during the gather cannot establish a hold.
    internal static bool LeftTriggerAtPress(VisionSignalContext context) =>
        context.TriggerSample is { Timestamp: > 0, MovementHistory: { Count: > 0 } polls } press &&
        press.Timestamp == context.ShotStartedTimestamp && polls[^1].Timestamp == press.Timestamp &&
        polls[^1].ComposedLeftTrigger >= 128;

    // Fraction of the tip patch occupied by the selected cap color. The
    // reference patch measured 23 x 21 pixels at a rim-to-foot span of 171.
    private const int GreenPatchPixels = 23 * 21;
    internal const double GreenThreshold = 15d / GreenPatchPixels;
    internal enum GreenEvidence { Unknown, Minimal, Ambiguous, Visible }

    // Allow one pixel each for placement of the rotated patch and for
    // color matching. A zero count remains usable even on a small capture.
    private static double GreenUncertainty(int width, int height)
    {
        double scale = width > 0 && height > 0 ? Math.Min(width / 2560d, height / 1440d) : 1;
        return Math.Min(GreenThreshold, 2d / (GreenPatchPixels * scale * scale));
    }

    internal const double MinimalGreenSeedMs = -2;
    internal sealed record Attempt(long Generation, long Token, double Offset, bool MeasureGreen, double[] Ratios, double? GreenRatio = null,
        double? OpeningProgress = null)
    {
        internal bool AwaitingGreen => !PostFade && MeasureGreen && !GreenRatio.HasValue;
        internal double? StartingCorrectionMs { get; init; }
        internal bool Competitive { get; init; }
        internal NbaMovement? Movement { get; init; }
        internal GreenEvidence GreenEvidence { get; init; }
        internal double? GreenMargin { get; init; }
        internal bool VisibleGreen => GreenEvidence == GreenEvidence.Visible;
        internal bool LeftTriggerHeld { get; init; }
        internal bool PostFade { get; init; }
        internal string ForecastGroup => PostFade ? "postFade" : MinimalGreen ? "minimalGreen" :
            Variant is not null ? "pose" : Moving ? "moving" : "stationary";
        internal bool MinimalGreen => !PostFade && GreenEvidence == GreenEvidence.Minimal && !(Competitive && Moving);
        internal NbaGather? Gather { get; init; }
        internal NbaPoseOptions Pose { get; init; } = new();
        internal bool MovingAtPress { get; init; }
        internal bool Moving => !PostFade && (MovingAtPress || Movement?.QuickStop == true ||
            Pose.ShotGrouping && Gather?.Motion is "pullUp" or "fadeaway");
        internal string? Variant => PostFade ? "postFade" :
            Pose.ShotGrouping ? Gather?.Variant(Moving, MinimalGreen) : null;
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
    private sealed record Calibration(long Generation, string Key, double Shared, NbaTimingPreset Preset);
    internal const string MatchMinimal = "match.minimalGreen";
    private sealed record Layout(long Generation, string Key, long Token, bool Coverage);
    private volatile Layout? _layout;
    private volatile Calibration? _calibration;
    private sealed record StartingValues(double Shared, double? Distance, double? Coverage, int Width, int Height);
    private volatile StartingValues? _starting;
    internal void ClearStartingValues() => _starting = null;
    private string? _predictorKey;
    private bool _modeActive;
    private Dictionary<string, double>? _seedDeltas;
    private volatile (long Generation, long Token)[] _confirmed = [];
    internal volatile NbaPoseOptions? PoseOptions;

    internal void StartPredictor(string key, VisionSettings settings, NbaMeterSettings meter, Nba2K27ShotProfile? profile = null)
    {
        _predictorKey = key;
        _modeActive = Nba2K27GameModes.Find(meter.GameMode) is not null;
        PoseOptions = meter.PoseOptions;
        _confirmed = [];
        _layout = null;
        Array.Clear(_attempts);
        double shared = (profile is not null ? profile.InitialCorrectionForMode(meter, settings, key) : null)
            ?? settings.FeedbackCorrection(key, true);
        string? groupKey = profile is not null ? meter.ShotGroupKey(profile, settings) : null;
        _seedDeltas = groupKey is not null && meter.ShotGroupDeltas?.TryGetValue(groupKey, out var savedDeltas) == true && savedDeltas is { Count: > 0 }
            ? new Dictionary<string, double>(savedDeltas, StringComparer.Ordinal)
            : null;
        var preset = meter.TimingPresets?.GetValueOrDefault(key);
        if (_modeActive && _seedDeltas is not null)
        {
            preset = SeedPresetFromDeltas(preset, shared, _seedDeltas);
        }
        _calibration = preset is not null ? new(0, key, shared, preset) : null;
        _starting = null;
        if (profile is null || !meter.AutoOcrTiming || meter.InputMode != "rhythm" ||
            settings.FeedbackTimingCorrections?.ContainsKey(key) == true || settings.CorrectionMs != 0 ||
            (_modeActive && shared != 0)) return;
        int width = meter.CalibratedWidth, height = meter.CalibratedHeight;
        double? Start(string layout) => NbaReleaseResponse.StartingCorrection(profile, key, layout,
            meter.EffectiveStrokeMs(settings), width, height);
        bool isOnline = Nba2K27GameModes.Find(meter.GameMode)?.IsOnline ?? profile.IsOnline;
        _starting = new(shared, Start("distance"),
            isOnline ? Start("coverage") : null, width, height);
    }

    private static NbaTimingPreset? SeedPresetFromDeltas(NbaTimingPreset? existing, double shared, Dictionary<string, double> deltas)
    {
        double? moving = existing?.Moving ?? (deltas.TryGetValue("moving", out double m) ? shared + m : null);
        double? minimalGreen = existing?.MinimalGreen ?? (deltas.TryGetValue("minimalGreen", out double mg) ? shared + mg : null);
        Dictionary<string, double>? variants = existing?.Variants is null ? null : new(existing.Variants, StringComparer.Ordinal);
        var sharedGroups = existing?.SharedMatchGroups;
        foreach (var (name, delta) in deltas)
        {
            if (name is "moving" or "minimalGreen") continue;
            variants ??= new Dictionary<string, double>(StringComparer.Ordinal);
            if (!variants.TryAdd(name, shared + delta)) continue;
            // A saved delta is already relative to the shared timing. Mark it so
            // the next shared change carries it instead of absorbing it.
            if (name.StartsWith("match.", StringComparison.Ordinal) && sharedGroups?.Contains(name) != true)
                sharedGroups = [.. sharedGroups ?? [], name];
        }
        if (moving is null && minimalGreen is null && (variants is null || variants.Count == 0))
            return existing;
        return new NbaTimingPreset(moving, minimalGreen, variants) { SharedMatchGroups = sharedGroups };
    }

    // Match groups keep their prefix, so a match shot cannot replace the practice
    // value for the same shot type. LaneOffset still falls back to the unprefixed
    // value, which also covers files saved before the two were separate.
    internal static Dictionary<string, double> ExtractGroupDeltas(NbaTimingPreset preset, double shared,
        Dictionary<string, double>? prior = null)
    {
        var deltas = prior is null ? new Dictionary<string, double>(StringComparer.Ordinal)
            : new Dictionary<string, double>(prior, StringComparer.Ordinal);
        if (preset.Moving is { } moving) deltas["moving"] = moving - shared;
        if (preset.MinimalGreen is { } minimal) deltas["minimalGreen"] = minimal - shared;
        if (preset.Variants is not null)
        {
            foreach (var (name, absolute) in preset.Variants) deltas[name] = absolute - shared;
        }
        return deltas;
    }

    internal NbaTimingPreset? Snapshot(string key, long generation, double shared) =>
        _calibration is { } live && live.Key == key && live.Shared == shared &&
            (live.Generation == generation || _predictorKey == key && live.Generation < generation)
            ? live.Preset : null;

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

    internal double MovingOffset(long generation, string key)
    {
        if (_calibration is { Preset.Moving: { } moving } c && c.Generation == generation && c.Key == key)
            return moving - c.Shared;
        return _modeActive && _seedDeltas is not null && _seedDeltas.TryGetValue("moving", out double delta) ? delta : 0;
    }

    // Studio applies the normal correction once. Seed relative to that value,
    // then preserve the learned absolute correction when normal timing moves.
    internal double MinimalGreenOffset(long generation, string key)
    {
        if (_calibration is { Preset.MinimalGreen: { } minimal } c && c.Generation == generation && c.Key == key)
            return minimal - c.Shared;
        return _modeActive && _seedDeltas is not null && _seedDeltas.TryGetValue("minimalGreen", out double delta)
            ? delta : MinimalGreenSeedMs;
    }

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
            LeftTriggerHeld = LeftTriggerAtPress(context),
            MovingAtPress = moving, Competitive = match, Pose = pose ?? PoseOptions ?? new(),
            Movement = match ? NbaMovement.Read(context.TriggerSample) : null
        };
        return Publish(shot with { Offset = Offset(shot, key) });
    }

    internal double LaneOffset(long generation, string key, string lane, double seed = 0)
    {
        if (_calibration is { Preset.Variants: { } learned } c && c.Generation == generation && c.Key == key &&
            learned.TryGetValue(lane, out double correction))
            return correction - c.Shared;
        if (_modeActive && _seedDeltas is not null)
        {
            if (_seedDeltas.TryGetValue(lane, out double exact)) return exact;
            string stripped = lane.StartsWith("match.", StringComparison.Ordinal) ? lane["match.".Length..] : lane;
            if (_seedDeltas.TryGetValue(stripped, out double sharedDelta)) return sharedDelta;
        }
        return seed;
    }

    internal double Offset(Attempt shot, string key)
    {
        if (shot.Lane is { } lane)
            return LaneOffset(shot.Generation, key, lane, !shot.Competitive && shot.MinimalGreen ? MinimalGreenSeedMs : 0);
        return shot.MinimalGreen ? MinimalGreenOffset(shot.Generation, key)
            : shot.Moving ? MovingOffset(shot.Generation, key) : 0;
    }

    // LT alone can accompany an ordinary jumper. The predictor confirms
    // the slower rise before switching away from the provisional timing.
    internal Attempt LockPostFade(Attempt shot, string key)
    {
        if (shot.PostFade) return shot;
        shot = shot with { PostFade = true, StartingCorrectionMs = null };
        return Publish(shot with { Offset = Offset(shot, key) });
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

        // The median must clear the uncertainty band for two of the three
        // readings to support the same conclusion. An ambiguous opening
        // keeps the existing movement or stationary timing for this shot.
        double a = samples[0], b = samples[1];
        double median = Math.Clamp(ratio, Math.Min(a, b), Math.Max(a, b));
        double margin = GreenUncertainty(width, height);
        var evidence = median <= GreenThreshold - margin ? GreenEvidence.Minimal
            : median > GreenThreshold + margin ? GreenEvidence.Visible : GreenEvidence.Ambiguous;
        shot = shot with { Ratios = samples, GreenRatio = median, GreenEvidence = evidence, GreenMargin = margin };
        // Apply only the difference from Studio's starting correction, after
        // movement, layout and the actual visible green window are known.
        if (shot.VisibleGreen && !shot.Moving && shot.Lane is null && key == _predictorKey &&
            _starting is { } start && start.Width == width && start.Height == height &&
            (shot.Competitive ? start.Coverage : start.Distance) is { } value && value != start.Shared)
            return Publish(shot with { StartingCorrectionMs = value, Offset = value - start.Shared });
        return Publish(shot.MinimalGreen ? shot with { Offset = Offset(shot, key) } : shot);
    }

    // Prepare a single profile snapshot without publishing an unaccepted host
    // change to the capture worker. Only measured match changes shift siblings.
    internal NbaTimingPreset Project(VisionActionReceipt receipt, double shared, double? moving,
        double? minimalGreen, bool shareMatch)
    {
        var old = Snapshot(receipt.ConfigurationKey, receipt.SessionGeneration, receipt.CorrectionMs)
            ?? new NbaTimingPreset(null, null, null);
        var variants = old.Variants;
        var sharedGroups = old.SharedMatchGroups;
        double? baseMoving = old.Moving;
        double? baseMinimal = old.MinimalGreen;
        if (shareMatch && _modeActive)
        {
            double shift = shared - receipt.CorrectionMs;
            if (shift != 0)
            {
                if (old.Moving is { } oldMoving) baseMoving = oldMoving + shift;
                if (old.MinimalGreen is { } oldMinimal) baseMinimal = oldMinimal + shift;
            }
        }
        double? nextMoving = moving ?? baseMoving;
        double? nextMinimal = minimalGreen ?? baseMinimal;
        void Track(string name)
        {
            if (sharedGroups is null) sharedGroups = [name];
            else if (!sharedGroups.Contains(name)) sharedGroups = [.. sharedGroups, name];
        }
        if (shareMatch && variants is not null)
        {
            double shift = shared - receipt.CorrectionMs;
            var prior = variants;
            variants = new(prior);
            foreach (var (name, absolute) in prior)
            {
                bool isMatch = name.StartsWith("match.", StringComparison.Ordinal);
                if (!isMatch && !_modeActive) continue;
                double residual = absolute - receipt.CorrectionMs;
                // Legacy groups may have already learned part or all of this
                // same delay independently. Absorb the overlap on conversion.
                if (isMatch && sharedGroups?.Contains(name) != true && Math.Sign(shift) == Math.Sign(residual))
                    residual -= Math.CopySign(Math.Min(Math.Abs(residual), Math.Abs(shift)), shift);
                variants[name] = shared + residual;
                if (isMatch && residual == 0) Track(name);
            }
        }
        if (Find(receipt.SessionGeneration, receipt.ShotToken)?.Lane is { } lane && (minimalGreen ?? moving) is { } value)
        {
            if (variants is null) variants = [];
            else if (variants == old.Variants) variants = new(variants);
            // The triggering group gets its full target exactly once.
            if (lane.StartsWith("match.", StringComparison.Ordinal) &&
                (shareMatch || !variants.TryGetValue(lane, out var previous) || previous != value || value == shared))
                Track(lane);
            variants[lane] = value;
            nextMoving = baseMoving;
            nextMinimal = baseMinimal;
        }
        return new(nextMoving, nextMinimal, variants)
        {
            SharedMatchGroups = sharedGroups
        };
    }

    internal void PublishTiming(VisionActionReceipt receipt, double shared, NbaTimingPreset preset)
    {
        if (_predictorKey == receipt.ConfigurationKey && (shared != receipt.CorrectionMs ||
            Find(receipt.SessionGeneration, receipt.ShotToken)?.StartingCorrectionMs.HasValue == true))
            ClearStartingValues();
        _calibration = new(receipt.SessionGeneration, receipt.ConfigurationKey, shared, preset);
    }

    internal void Applied(VisionActionReceipt receipt, double shared, double? moving, double? minimalGreen = null) =>
        PublishTiming(receipt, shared, Project(receipt, shared, moving, minimalGreen, shareMatch: false));

    // Two grades can be read before the next press asks for them.
    internal void Confirm(VisionActionReceipt receipt) =>
        _confirmed = [.. _confirmed.TakeLast(HistorySize - 1), (receipt.SessionGeneration, receipt.ShotToken)];
    internal bool Confirmed(long generation, long token) => _confirmed.Contains((generation, token));
}
