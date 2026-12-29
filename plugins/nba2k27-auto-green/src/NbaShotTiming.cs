using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Records what was observed for each shot. Studio owns the mode correction.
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

    internal sealed record Attempt(long Generation, long Token, bool MeasureGreen, double[] Ratios, double? GreenRatio = null,
        double? OpeningProgress = null)
    {
        internal bool AwaitingGreen => !PostFade && MeasureGreen && !GreenRatio.HasValue;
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
    }

    // A late banner must describe its own opening even after the next press.
    // Only the capture worker writes an attempt, and each snapshot is immutable.
    private const int HistorySize = 8;
    private readonly Attempt?[] _attempts = new Attempt?[HistorySize];
    private sealed record Layout(long Generation, string Key, long Token, bool Coverage);
    private volatile Layout? _layout;
    private volatile (long Generation, long Token)[] _confirmed = [];
    internal volatile NbaPoseOptions? PoseOptions;

    internal void StartPredictor(NbaMeterSettings meter)
    {
        PoseOptions = meter.PoseOptions;
        _confirmed = [];
        _layout = null;
        Array.Clear(_attempts);
    }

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

    internal void ObserveLayout(VisionActionReceipt receipt, bool coverage)
    {
        if (_layout is { } prior && (prior.Generation > receipt.SessionGeneration ||
            prior.Generation == receipt.SessionGeneration && prior.Token >= receipt.ShotToken)) return;
        _layout = new(receipt.SessionGeneration, receipt.ConfigurationKey, receipt.ShotToken, coverage);
    }

    internal Attempt Begin(VisionSignalContext context, string key, bool moving, bool measureGreen = true,
        bool scoreboard = false, bool online = true, NbaPoseOptions? pose = null)
    {
        bool match = online && measureGreen && (scoreboard || _layout is { Coverage: true } layout &&
            layout.Generation == context.SessionGeneration && layout.Key == key && layout.Token < context.ShotToken);
        var shot = new Attempt(context.SessionGeneration, context.ShotToken, measureGreen, [])
        {
            LeftTriggerHeld = LeftTriggerAtPress(context),
            MovingAtPress = moving, Competitive = match, Pose = pose ?? PoseOptions ?? new(),
            Movement = match ? NbaMovement.Read(context.TriggerSample) : null
        };
        return Publish(shot);
    }

    internal Attempt LockPostFade(Attempt shot) =>
        shot.PostFade ? shot : Publish(shot with { PostFade = true });

    internal Attempt LockGather(Attempt shot, NbaGather gather)
    {
        if (!shot.Pose.Enabled || shot.Gather is not null || shot.Ratios.Length != 0) return shot;
        return Publish(shot with { Gather = gather });
    }

    internal Attempt RestartOpening(Attempt shot) => shot.AwaitingGreen ? Publish(shot with { Ratios = [], OpeningProgress = null }) : shot;

    internal Attempt ObserveGreen(Attempt shot, double ratio, double? progress = null,
        int width = 0, int height = 0)
    {
        if (!shot.AwaitingGreen || !double.IsFinite(ratio) || ratio is < 0 or > 1) return shot;
        double[] samples = [.. shot.Ratios, ratio];
        if (samples.Length == 1) shot = shot with { OpeningProgress = progress };
        if (samples.Length < 3) return Publish(shot with { Ratios = samples });

        // Classify the observed window without changing the release target.
        double a = samples[0], b = samples[1];
        double median = Math.Clamp(ratio, Math.Min(a, b), Math.Max(a, b));
        double margin = GreenUncertainty(width, height);
        var evidence = median <= GreenThreshold - margin ? GreenEvidence.Minimal
            : median > GreenThreshold + margin ? GreenEvidence.Visible : GreenEvidence.Ambiguous;
        return Publish(shot with { Ratios = samples, GreenRatio = median, GreenEvidence = evidence, GreenMargin = margin });
    }

    // Two grades can be read before the next press asks for them.
    internal void Confirm(VisionActionReceipt receipt) =>
        _confirmed = [.. _confirmed.TakeLast(HistorySize - 1), (receipt.SessionGeneration, receipt.ShotToken)];
    internal bool Confirmed(long generation, long token) => _confirmed.Contains((generation, token));
}
