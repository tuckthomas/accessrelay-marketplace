using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record NbaMeterCalibrationResult(long ReceiptId, string Key, string Timing, string Tempo, long CapturedAt, string RunId, int Width, int Height,
    string? TuningContextKey = null, double? CorrectionMs = null, double? StrokeDurationMs = null, string? ShotType = null, double? TempoCorrectionMs = null, double? EffectiveStrokeDurationMs = null);
internal sealed record NbaPoseOptions(bool Enabled = true, bool MeterSearch = true, bool ShotGrouping = true);

internal sealed record NbaMeterSettings
{
    public int Version { get; init; } = 1;
    public bool Enabled { get; init; }
    public string InputMode { get; init; } = "rhythm";
    public string Trigger { get; init; } = "largeRight";
    public string Activation { get; init; } = "hold";
    public string ShotMeterGraphic { get; init; } = "Curve";
    public string ShotMeterSize { get; init; } = "Large";
    public string ShotMeterPlacement { get; init; } = "To The Side";
    public string Gamertag { get; init; } = "";
    public string GameMode { get; init; } = "";
    // Accept the legacy 2.1.26 style key on load without emitting it in new saves.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Style { get; init; }
    internal static readonly string[] ShotMeterGraphics = ["Curve", "Arrow 2"];
    internal static readonly string[] ShotMeterSizes = ["Large"];
    internal static readonly string[] ShotMeterPlacements = ["To The Side"];
    public VisionCrop Viewport { get; init; } = new(0, 0, 1, 1);
    public int TargetRed { get; init; } = 80;
    public int TargetGreen { get; init; } = 210;
    public int TargetBlue { get; init; } = 95;
    public double ColorToleranceDegrees { get; init; } = 30;
    public double HoldMs { get; init; } = 70;
    public double AcquisitionWindowMs { get; init; } = 800;
    public double StrokeDurationMs { get; init; } = 80;
    public double AnchorFraction { get; init; } = .5;
    public double UpHoldMs { get; init; } = 48;
    public double TargetProgress { get; init; } = 1;
    public bool SmoothStroke { get; init; }
    public string StrokeCurve { get; init; } = "";
    public bool HumanizationEnabled { get; init; }
    public string JitterDistribution { get; init; } = "gaussian";
    public double TimingJitterMs { get; init; } = 3.0;
    public double TempoJitterMs { get; init; } = 3.0;
    public double FatTailProbability { get; init; } = 0.05;
    public double AxisDriftMinPercent { get; init; } = 2.0;
    public double AxisDriftMaxPercent { get; init; } = 6.0;
    public double MicroTremorPercent { get; init; } = 0.8;
    public double ContextualDrift { get; init; } = 0.5;
    internal static readonly string[] StrokeCurves = ["", "linear", "smoothstep", "cubicEaseInOut", "cubicBezier", "smootherstep"];
    internal static readonly string[] JitterDistributions = ["gaussian", "uniform"];
    internal VisionStrokeCurve EffectiveStrokeCurve => StrokeCurve switch
    {
        "linear" => VisionStrokeCurve.Linear,
        "smoothstep" => VisionStrokeCurve.Smoothstep,
        "cubicEaseInOut" => VisionStrokeCurve.CubicEaseInOut,
        "cubicBezier" => VisionStrokeCurve.CubicBezier,
        "smootherstep" => VisionStrokeCurve.Smootherstep,
        _ => SmoothStroke ? VisionStrokeCurve.Smoothstep : VisionStrokeCurve.Linear,
    };
    internal string EffectiveStrokeCurveName => EffectiveStrokeCurve switch
    {
        VisionStrokeCurve.Linear => "linear",
        VisionStrokeCurve.Smoothstep => "smoothstep",
        VisionStrokeCurve.CubicEaseInOut => "cubicEaseInOut",
        VisionStrokeCurve.CubicBezier => "cubicBezier",
        VisionStrokeCurve.Smootherstep => "smootherstep",
        _ => "linear",
    };
    internal VisionStrokeVariation? EffectiveVariation => !HumanizationEnabled ? null : new()
    {
        Enabled = true,
        Distribution = JitterDistribution == "uniform" ? VisionJitterDistribution.Uniform : VisionJitterDistribution.Gaussian,
        TimingJitterMs = TimingJitterMs,
        TempoJitterMs = TempoJitterMs,
        FatTailProbability = FatTailProbability,
        AxisDriftMin = AxisDriftMinPercent / 100.0,
        AxisDriftMax = AxisDriftMaxPercent / 100.0,
        MicroTremor = MicroTremorPercent / 100.0,
        ContextualDrift = ContextualDrift,
    };
    public bool AutoOcrTiming { get; init; } = true;
    public int ConsecutiveMissesRequired { get; init; } = 2;
    public bool PoseDetection { get; init; } = true;
    public bool PoseMeterSearch { get; init; } = true;
    public bool PoseShotGrouping { get; init; } = true;
    internal NbaPoseOptions PoseOptions => new(PoseDetection, PoseDetection && PoseMeterSearch, PoseDetection && PoseShotGrouping);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, NbaTimingPreset>? TimingPresets { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, Dictionary<string, double>>? ShotGroupDeltas { get; init; }
    internal NbaMeterSettings WithTimingPreset(string key, NbaTimingPreset preset)
    {
        Dictionary<string, NbaTimingPreset> presets = TimingPresets is null ? [] : new(TimingPresets);
        presets[key] = preset;
        return this with { TimingPresets = presets };
    }
    internal NbaMeterSettings WithShotGroupDeltas(string groupKey, Dictionary<string, double> deltas)
    {
        Dictionary<string, Dictionary<string, double>> map = ShotGroupDeltas is null ? [] : new(ShotGroupDeltas);
        map[groupKey] = new(deltas);
        return this with { ShotGroupDeltas = map };
    }
    // Accept the retired 2.1.10 field in strict JSON without carrying it into new saves.
    [System.Text.Json.Serialization.JsonIgnore]
    public int? PracticeDistanceFeet { get; init; }
    // Accept the obsolete flag in saved profiles. Live detection never uses it.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CalibrationTrial { get; init; }
    // Preserve previous results and metadata when editing an existing preset.
    public bool Confirmed { get; init; }
    public string GameBuild { get; init; } = "";
    public int CalibratedWidth { get; init; }
    public int CalibratedHeight { get; init; }
    public NbaMeterCalibrationResult[] Results { get; init; } = [];
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    internal static NbaMeterSettings Read(VisionSettings settings) => settings.PluginAssistance is { } data
        ? Parse(data) : new();

    internal static NbaMeterSettings Parse(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Meter settings must be a JSON object.");
        bool hasGraphic = false;
        string? legacyStyle = null;
        bool hasTrigger = false;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals("shotMeterGraphic", StringComparison.OrdinalIgnoreCase)) hasGraphic = true;
            else if (property.Name.Equals("trigger", StringComparison.OrdinalIgnoreCase)) hasTrigger = true;
            else if (property.Name.Equals("style", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind != JsonValueKind.Null)
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Unsupported legacy shot meter style.");
                legacyStyle = property.Value.GetString();
                if (legacyStyle is not ("curved" or "Curve" or "Arrow 2"))
                    throw new InvalidDataException($"Unsupported legacy shot meter style '{legacyStyle}'.");
            }
        }
        var meter = data.Deserialize<NbaMeterSettings>(Json) ?? throw new InvalidDataException("Meter settings are empty.");
        meter = meter with { Gamertag = (meter.Gamertag ?? "").Trim().Normalize() };
        if (!hasGraphic && legacyStyle is not null)
            meter = meter with { ShotMeterGraphic = legacyStyle == "Arrow 2" ? "Arrow 2" : "Curve" };
        // Before paddle selection existed, confirmed profiles calibrated a physical stick hold.
        return meter.Confirmed && !hasTrigger ? meter with { Trigger = "physicalStick" } : meter;
    }
    internal JsonElement Export() => JsonSerializer.SerializeToElement(this, Json);
    private static readonly Dictionary<string, ControlId> Controls = ControlMap.All.ToDictionary(
        id => JsonNamingPolicy.CamelCase.ConvertName(id.ToString()));
    private static readonly Dictionary<string, StickDirection> Directions = Enum.GetValues<StickDirection>().ToDictionary(
        direction => JsonNamingPolicy.CamelCase.ConvertName(direction.ToString()));
    internal void Validate()
    {
        Viewport.Validate();
        if (ConsecutiveMissesRequired < 1)
            throw new InvalidDataException("Choose at least one consecutive miss for automatic timing adjustments.");
        if (TimingPresets?.Any(p => p.Key.Length != 64 || !p.Key.All(char.IsAsciiHexDigit) ||
            p.Value is null || !p.Value.Valid) == true)
            throw new InvalidDataException("The saved shot timing values are invalid.");
        if (ShotGroupDeltas?.Any(entry => entry.Key.Length != 64 || !entry.Key.All(char.IsAsciiHexDigit) ||
            entry.Value is null || entry.Value.Any(v => v.Key.Length is 0 or > 128 || !double.IsFinite(v.Value) || Math.Abs(v.Value) > 1000)) == true)
            throw new InvalidDataException("The saved shot-type timing deltas are invalid.");
        if (!string.IsNullOrWhiteSpace(GameMode) && Nba2K27GameModes.Find(GameMode) is null)
            throw new InvalidDataException("Choose a supported NBA 2K27 game mode.");
        if (Version != 1 || InputMode is not ("button" or "rhythm") || Activation is not ("tap" or "hold")
            || (Trigger is null || (Trigger != "physicalStick" && !Controls.ContainsKey(Trigger) && !Directions.ContainsKey(Trigger)))
            || !ShotMeterGraphics.Contains(ShotMeterGraphic)
            || !ShotMeterSizes.Contains(ShotMeterSize)
            || !ShotMeterPlacements.Contains(ShotMeterPlacement)
            || Gamertag is null || Gamertag.Length > 32 || Gamertag.Any(char.IsControl)
            || TargetRed is < 0 or > 255 || TargetGreen is < 0 or > 255 || TargetBlue is < 0 or > 255
            || !Between(ColorToleranceDegrees, 5, 60) || !Between(HoldMs, 0, 250) || !Between(AcquisitionWindowMs,100,3000)
            || !Between(StrokeDurationMs, 8, 500) || !Between(AnchorFraction, 0, 1)
            || !Between(UpHoldMs, 0, 500) || !Between(TargetProgress, .7, 1.1)
            || !StrokeCurves.Contains(StrokeCurve)
            || !JitterDistributions.Contains(JitterDistribution)
            || !Between(TimingJitterMs, 0, 15) || !Between(TempoJitterMs, 0, 15)
            || !Between(FatTailProbability, 0, 0.25)
            || !Between(AxisDriftMinPercent, 0, 20) || !Between(AxisDriftMaxPercent, 0, 20)
            || AxisDriftMinPercent > AxisDriftMaxPercent
            || !Between(MicroTremorPercent, 0, 5)
            || !Between(ContextualDrift, 0, 1)
            || GameBuild is null || GameBuild.Length > 80 || GameBuild.Any(char.IsControl)
            || CalibratedWidth is < 0 or > 16384 || CalibratedHeight is < 0 or > 16384
            || Results is null || Results.Length > 64 || Results.Any(r => r is null || r.ReceiptId <= 0 || r.Key is null || r.Key.Length != 64 || r.RunId is null || r.RunId.Length != 32 || r.Width is <= 0 or > 16384 || r.Height is <= 0 or > 16384
                || r.Timing is not ("early" or "slightlyEarly" or "excellent" or "slightlyLate" or "late")
                || r.Tempo is not ("fast" or "slightlyFast" or "excellent" or "slightlySlow" or "slow" or "none")
                || r.TempoCorrectionMs is { } tempo && !Between(tempo, -200, 200)
                || r.EffectiveStrokeDurationMs is { } duration && !Between(duration, 8, 500)
                || r.ShotType is not (null or "rhythm" or "timing") || (r.ShotType == "timing" && r.Tempo != "none")))
            throw new InvalidDataException("Choose supported meter, input and calibration settings.");
    }
    internal string Key(Nba2K27ShotProfile profile, VisionSettings settings)
    {
        var activeMode = Nba2K27GameModes.Find(GameMode);
        bool isOnline = activeMode?.IsOnline ?? profile.IsOnline;
        var identity = JsonSerializer.SerializeToNode(new { policy = "direct-meter-fill-v7", ProfileId = profile.Id, IsOnline = isOnline, profile.CameraView, InputMode, Trigger,
            ShotMeterGraphic, ShotMeterSize, ShotMeterPlacement,
            Viewport, TargetRed, TargetGreen, TargetBlue, ColorToleranceDegrees, HoldMs, AcquisitionWindowMs, StrokeDurationMs, AnchorFraction, UpHoldMs,
            TargetProgress, SmoothStroke, GameBuild, settings.CaptureSourceKey, settings.ShootButton, settings.MinimumConfidence, settings.MaximumUncertaintyMs,
            settings.MaximumFrameAgeMs, settings.MaximumLatenessMs, settings.EstimatedVideoDelayMs, settings.EstimatedInputDelayMs, settings.CorrectionMs, settings.TempoCorrectionMs, settings.TrainingCapture.ShotCategory }, Json)!.AsObject();
        // When a specific Game Mode is active, keep its timing isolated from every other mode
        // (so CrewHQ never shares with Theater or REC). When unset, preserve pre-mode keys.
        if (activeMode is not null) identity["gameMode"] = activeMode.Id;
        else if (profile.UsesOriginalMode) identity.Remove("isOnline");
        string value = identity.ToJsonString(Json);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
    internal string ShotGroupKey(Nba2K27ShotProfile profile, VisionSettings settings)
    {
        var identity = JsonSerializer.SerializeToNode(new { policy = "shot-group-deltas-v1", ProfileId = profile.Id, profile.CameraView, InputMode, Trigger,
            ShotMeterGraphic, ShotMeterSize, ShotMeterPlacement,
            Viewport, StrokeDurationMs, AnchorFraction, UpHoldMs, TargetProgress, SmoothStroke, GameBuild, settings.CaptureSourceKey, settings.ShootButton }, Json)!.AsObject();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToJsonString(Json))));
    }
    internal double EffectiveStrokeMs(VisionSettings settings) => Math.Clamp(StrokeDurationMs + settings.TempoCorrectionMs, 8, 500);
    // Group tuning evidence across the two adjustable values while retaining every
    // other profile, detector, capture and latency setting in its identity.
    internal string TuningContextKey(Nba2K27ShotProfile profile, VisionSettings settings) =>
        (this with { StrokeDurationMs = 80 }).Key(profile, settings with { CorrectionMs = 0 });
    internal VisionControllerAction Action(Nba2K27ShotProfile profile, VisionSettings settings) => new()
    {
        Kind = InputMode == "rhythm" ? VisionActionKind.RightStickStroke : VisionActionKind.ButtonRelease,
        TriggerControl = InputMode == "rhythm" && Controls.TryGetValue(Trigger, out var control) ? control : null,
        TriggerDirection = InputMode != "rhythm" ? null : Directions.TryGetValue(Trigger, out var direction) ? direction
            : Trigger == "physicalStick" && Activation == "tap" ? StickDirection.RightDown : null,
        ContinueAfterTriggerRelease = Activation == "tap",
        HoldQualificationMs = Activation == "tap" ? 0 : HoldMs,
        AdaptStreamDelay = true,
        StrokeDurationMs = StrokeDurationMs, AnchorFraction = AnchorFraction, EndHoldMs = UpHoldMs,
        Curve = EffectiveStrokeCurve, Variation = EffectiveVariation, ConfigurationKey = Key(profile, settings)
    };
    private static bool Between(double value, double low, double high) => double.IsFinite(value) && value >= low && value <= high;
}
