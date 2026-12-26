using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// The original mode owns the pre-mode calibration. Remember the decision
// once, so renaming a player never changes the mode or reassigns timing.
internal sealed record NbaLegacySetup(bool IsOnline, int HeightInches);

/// <summary>Player and custom shot configuration. Entry guards are not a game animation catalog.</summary>
internal sealed record Nba2K27ShotProfile(Guid Id, string Name, int HeightInches, int ThreePointRating,
    string Base, string UpperRelease1, string UpperRelease2, bool UsesShotMeter = false,
    string MeterReleaseType = "", int ShotSpeed = 4, int Release1Percent = 50, string CameraView = "2K", string Gamertag = "",
    bool IsOnline = false, int? WingspanInches = null, string BuildType = "custom", string GoatBuild = "",
    string Position = "", string Nickname = "", string LastName = "") : IVisionCaptureProfile
{
    public string AnalysisPolicy => "identity-pose-multicolor-floor-v3";
    [JsonIgnore] internal NbaGamertagSync? Gamertags { get; init; }
    [JsonIgnore] internal NbaModeReport? ModeReport { get; init; }
    [JsonIgnore] internal string? MeterTimingDirectory { get; init; }
    [JsonIgnore] internal NbaMeterEvidence MeterEvidence { get; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NbaLegacySetup? LegacySetup { get; init; }
    internal bool UsesOriginalMode => LegacySetup?.IsOnline == IsOnline;
    internal string EffectiveBuildType => string.IsNullOrWhiteSpace(BuildType) ? "custom" : BuildType.Trim().ToLowerInvariant();
    internal string EffectiveGoatBuild => (GoatBuild ?? "").Trim().ToLowerInvariant();
    internal bool IsGoatBuild => EffectiveBuildType == "goat";
    internal string EffectivePosition => IsGoatBuild
        ? (Nba2K27GoatBuilds.Find(EffectiveGoatBuild)?.Position ?? "PG")
        : (NormalizePosition(Position) ?? InferLegacyPosition(HeightInches, Name));
    [JsonIgnore]
    internal string InferredName => string.IsNullOrWhiteSpace(Nickname) ? BuildName : $"{Nickname.Trim()} · {BuildName}";
    private string BuildName => IsGoatBuild
        ? $"GOAT - {Nba2K27GoatBuilds.Find(EffectiveGoatBuild)?.Name ?? "Unknown"}"
        : $"Custom - {PositionDisplayName(EffectivePosition)} - {FormatCompactHeight(HeightInches)} ({FormatCompactHeight(EffectiveWingspanInches)} WS)";

    public const int MaximumProfiles = 64;
    public const int MaximumNicknameLength = 32;
    public const int MaximumLastNameLength = 32;
    // NBA 2K27 MyPLAYER Builder height (5' 9"–7' 4") and wingspan (height to height + 6", up to 7' 10").
    public const int MinimumHeightInches = 69;
    public const int MaximumHeightInches = 88;
    public const int MaximumWingspanOffsetInches = 6;
    // GOAT builds bypass standard Custom physical caps (e.g., Wilt 8' 0" wingspan).
    public const int GoatMinimumHeightInches = 60;
    public const int GoatMaximumHeightInches = 108;
    public const int GoatMaximumWingspanInches = 120;
    public static IReadOnlyList<string> Positions { get; } = Array.AsReadOnly(new[] { "PG", "SG", "SF", "PF", "C" });
    public static IReadOnlyList<string> CameraViews { get; } = Array.AsReadOnly(new[] { "2K", "2K Low", "2K Legacy" });

    // An incomplete draft can be displayed and edited, but cannot be persisted or selected.
    public static Nba2K27ShotProfile Create() => new(Guid.NewGuid(), "Custom - Point Guard - 6'6 (6'6 WS)", 78, 80, "", "", "", Position: "PG");

    public void Validate()
    {
        if (Id == Guid.Empty) throw new InvalidDataException("A shot profile needs an ID.");
        CheckLabel(Name, 80, "Shot profile name");
        CheckOptionalLabel(Nickname ?? "", MaximumNicknameLength, "Nickname");
        CheckOptionalLabel(LastName ?? "", MaximumLastNameLength, "Last Name");
        if (EffectiveBuildType is not ("custom" or "goat"))
            throw new InvalidDataException("Build Type must be Custom or GOAT.");
        if (!string.IsNullOrWhiteSpace(Position) && NormalizePosition(Position) is null)
            throw new InvalidDataException("Choose a supported player position (PG, SG, SF, PF, or C).");
        if (IsGoatBuild)
        {
            var preset = Nba2K27GoatBuilds.Find(EffectiveGoatBuild)
                ?? throw new InvalidDataException("Choose a GOAT build.");
            if (HeightInches is < GoatMinimumHeightInches or > GoatMaximumHeightInches
                || EffectiveWingspanInches is < GoatMinimumHeightInches or > GoatMaximumWingspanInches
                || EffectiveWingspanInches < HeightInches)
                throw new InvalidDataException($"Player dimensions for {preset.Name} are out of range.");
            if (HeightInches != preset.HeightInches
                || EffectiveWingspanInches != preset.WingspanInches
                || Normalize(Base ?? "") != preset.Base
                || Normalize(UpperRelease1 ?? "") != preset.UpperRelease1
                || Normalize(UpperRelease2 ?? "") != preset.UpperRelease2
                || Release1Percent != preset.Release1Percent)
                throw new InvalidDataException($"Height, wingspan, and shot types are fixed for the {preset.Name} GOAT build.");
        }
        else
        {
            if (HeightInches is < MinimumHeightInches or > MaximumHeightInches &&
                !(HeightInches is >= 36 and <= 108 && LegacySetup?.HeightInches == HeightInches))
                throw new InvalidDataException($"Player height must be between {FormatHeight(MinimumHeightInches)} ({MinimumHeightInches} in) and {FormatHeight(MaximumHeightInches)} ({MaximumHeightInches} in).");
            if (WingspanInches is { } wingspan && (wingspan < HeightInches || wingspan > HeightInches + MaximumWingspanOffsetInches))
                throw new InvalidDataException($"Player wingspan must be between {FormatHeight(HeightInches)} and {FormatHeight(HeightInches + MaximumWingspanOffsetInches)} for this height.");
        }
        if (ThreePointRating is < 0 or > 100)
            throw new InvalidDataException("The three-point rating must be between 0 and 100.");
        if (CameraView is not ("2K" or "2K Low" or "2K Legacy"))
            throw new InvalidDataException("Choose the camera view 2K, 2K Low, or 2K Legacy.");
        CheckOptionalLabel(Base, 120, "Base");
        CheckOptionalLabel(UpperRelease1, 120, "Upper Release 1");
        CheckOptionalLabel(UpperRelease2, 120, "Upper Release 2");
        if (UsesShotMeter) CheckOptionalLabel(MeterReleaseType, 120, "Shot Timing Visual Cue");
        if (ShotSpeed is < 0 or > 4)
            throw new InvalidDataException("Release Speed must be between 0/4 (0%, slowest) and 4/4 (100%, fastest).");
        if (Release1Percent is < 0 or > 100)
            throw new InvalidDataException("Animation Blending must be between 0 and 100 percent for Upper Release 1; Upper Release 2 receives the remainder.");
        if (Gamertag is null || Gamertag.Length > 32 || Gamertag.Any(char.IsControl)) throw new InvalidDataException("Enter a displayed gamertag of at most 32 characters.");
    }

    internal Nba2K27GameSettings? SharedGameSettings => Nba2K27ShotProfileStore.TryReadGameSettings(MeterTimingDirectory);
    internal NbaShotNotices ShotNotices => Nba2K27ShotProfileStore.ReadShotNotices(MeterTimingDirectory);
    internal string EffectiveGamertag => SharedGameSettings is { } game ? game.Gamertag : Gamertag;
    internal string EffectiveLastName => (LastName ?? "").Trim().Normalize(NormalizationForm.FormC);
    /// <summary>The text the game draws under this player in the selected mode.</summary>
    internal NbaPlayerLabel PlayerLabel(VisionSettings settings) =>
        Nba2K27GameModes.Find(ResolveMeter(settings).GameMode)?.ShowsLastName == true
            ? new(EffectiveLastName, IsLastName: true) : new(EffectiveGamertag, IsLastName: false);
    internal double? InitialCorrectionForMode(NbaMeterSettings meter, VisionSettings settings, string actionKey)
        => InitialCorrectionForMode(meter, settings, actionKey, () => SharedGameSettings);

    internal double? InitialCorrectionForMode(NbaMeterSettings meter, VisionSettings settings, string actionKey, Func<Nba2K27GameSettings?> shared)
    {
        if (settings.FeedbackTimingCorrections?.ContainsKey(actionKey) == true)
            return settings.FeedbackCorrection(actionKey, true);
        if (meter.Baseline is { } baseline) return baseline.TimingMs;
        // Seed a new variation from the player's saved clean release once.
        // Its own saved timing wins thereafter. Never feed it back into mode averages.
        if (meter.VariedStroke)
        {
            var clean = meter with { HumanizationEnabled = false };
            string cleanKey = clean.Key(this, settings);
            return InitialCorrectionForMode(clean, settings, cleanKey, shared);
        }
        string modeId = Nba2K27GameModes.Normalize(meter.GameMode) ?? "";
        // An estimate from two saved differences can exceed the range of either.
        return modeId.Length != 0 && shared()?.StartingCorrection(modeId, meter.ShotGroupKey(this, settings)) is { } start &&
            Math.Abs(start) <= 1000 ? start : null;
    }
    internal NbaMeterSettings ResolveMeter(VisionSettings settings)
    {
        var meter = NbaMeterSettings.Read(settings);
        if (SharedGameSettings is { } game)
        {
            string resolvedMode = !string.IsNullOrWhiteSpace(game.GameMode)
                ? game.GameMode
                : Nba2K27GameModes.Normalize(meter.GameMode) ?? Nba2K27GameModes.DefaultFor(IsOnline);
            meter = meter with
            {
                Gamertag = game.Gamertag,
                ShotMeterGraphic = game.ShotMeterGraphic,
                ShotMeterSize = game.ShotMeterSize,
                ShotMeterPlacement = game.ShotMeterPlacement,
                GameMode = resolvedMode,
            };
        }
        else if (meter.Gamertag.Length == 0 && Gamertag.Length > 0)
        {
            meter = meter with { Gamertag = Gamertag };
        }
        meter.Validate();
        return meter;
    }

    bool ITrainingCaptureProfile.UsesSupervisionOverlay => UsesShotMeter;
    VisionCaptureModelSet IVisionCaptureProfile.PoseModels => Nba2K27AutomaticCapture.Models;
    IVisionSceneAnalyzer IVisionCaptureProfile.CreateSceneAnalyzer(VisionSettings settings) => new NbaPlayerScene();
    bool? IVisionCaptureProfile.IsPoseDetectionEnabled(VisionSettings settings) => NbaMeterSettings.Read(settings).PoseDetection;
    JsonElement IVisionCaptureProfile.ConfigurePoseDetection(VisionSettings current, bool enabled)
    {
        using var doc = JsonDocument.Parse(enabled ? "{\"poseDetection\":true}" : "{\"poseDetection\":false}");
        return ConfigureFeedbackPreferences(current, doc.RootElement);
    }
    IVisionLivePredictor? IVisionCaptureProfile.CreateLivePredictor(VisionSettings settings)
    {
        var meter = ResolveMeter(settings);
        if (!meter.Enabled) return null;
        if (!UsesShotMeter) throw new InvalidDataException("Choose a meter-on shot profile and enable the shot meter in NBA 2K27.");
        MeterEvidence.Timing.StartPredictor(meter.Key(this, settings), settings, meter, this);
        return new NbaMeterPredictor(this, meter, settings);
    }
    void IVisionCaptureProfile.ValidateLiveAssistance(VisionSettings settings) => ResolveMeter(settings);
    JsonElement IVisionCaptureProfile.ConfigureLiveAssistance(VisionSettings current, JsonElement proposed)
    {
        if (proposed.TryGetProperty("copyCalibration", out var copy))
            return CopyCalibration(current, copy);
        var previous = NbaMeterSettings.Read(current);
        var edited = NbaMeterSettings.Parse(proposed);
        bool Has(string name) => proposed.EnumerateObject().Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        edited = edited with
        {
            Policy = Has("policy") ? edited.Policy : previous.Policy,
            Baselines = Has("baselines") ? edited.Baselines : previous.Baselines,
            ModeDetected = previous.ModeDetected && edited.GameMode == previous.GameMode,
            ModeLocked = Has("modeLocked") ? edited.ModeLocked : previous.ModeLocked,
            ConsecutiveMissesRequired = Has("consecutiveMissesRequired") ? edited.ConsecutiveMissesRequired : previous.ConsecutiveMissesRequired,
            PoseDetection = Has("poseDetection") ? edited.PoseDetection : previous.PoseDetection,
            PoseMeterSearch = Has("poseMeterSearch") ? edited.PoseMeterSearch : previous.PoseMeterSearch,
            PoseShotGrouping = Has("poseShotGrouping") ? edited.PoseShotGrouping : previous.PoseShotGrouping,
            StrokeCurve = Has("strokeCurve") ? edited.StrokeCurve : previous.StrokeCurve,
            HumanizationEnabled = Has("humanizationEnabled") ? edited.HumanizationEnabled : previous.HumanizationEnabled,
            JitterDistribution = Has("jitterDistribution") ? edited.JitterDistribution : previous.JitterDistribution,
            TimingJitterMs = Has("timingJitterMs") ? edited.TimingJitterMs : previous.TimingJitterMs,
            TempoJitterMs = Has("tempoJitterMs") ? edited.TempoJitterMs : previous.TempoJitterMs,
            FatTailProbability = Has("fatTailProbability") ? edited.FatTailProbability : previous.FatTailProbability,
            AxisDriftMinPercent = Has("axisDriftMinPercent") ? edited.AxisDriftMinPercent : previous.AxisDriftMinPercent,
            AxisDriftMaxPercent = Has("axisDriftMaxPercent") ? edited.AxisDriftMaxPercent : previous.AxisDriftMaxPercent,
            MicroTremorPercent = Has("microTremorPercent") ? edited.MicroTremorPercent : previous.MicroTremorPercent,
            ContextualDrift = Has("contextualDrift") ? edited.ContextualDrift : previous.ContextualDrift,
            ControlPointJitter = Has("controlPointJitter") ? edited.ControlPointJitter : previous.ControlPointJitter,
            EndHoldMinMs = Has("endHoldMinMs") ? edited.EndHoldMinMs : previous.EndHoldMinMs,
            EndHoldMaxMs = Has("endHoldMaxMs") ? edited.EndHoldMaxMs : previous.EndHoldMaxMs,
            UseRecordedFlicks = Has("useRecordedFlicks") ? edited.UseRecordedFlicks : previous.UseRecordedFlicks,
            RecordedFlicks = Has("recordedFlicks") ? edited.RecordedFlicks : previous.RecordedFlicks,
        };
        // Preserve historical shot data without treating it as a prerequisite for live assistance.
        edited = edited with { Results = previous.Results, Confirmed = previous.Confirmed, TimingPresets = previous.TimingPresets,
            ShotGroupDeltas = previous.ShotGroupDeltas,
            GameMode = Has("gameMode") ? (Nba2K27GameModes.Normalize(edited.GameMode) ?? "") : previous.GameMode,
            CalibratedWidth = previous.CalibratedWidth, CalibratedHeight = previous.CalibratedHeight };
        if (edited.Policy?.Locked == true) edited = edited with { AutoOcrTiming = false };
        edited.Validate();
        if (MeterTimingDirectory is { } directory)
        {
            new Nba2K27ShotProfileStore(directory, Gamertags).SaveGameSettings(
                new(edited.Gamertag, edited.ShotMeterGraphic, edited.ShotMeterSize, edited.ShotMeterPlacement, edited.GameMode));
        }
        return edited.LogControlChanges(previous).Export();
    }
    private JsonElement CopyCalibration(VisionSettings current, JsonElement request)
    {
        string Mode(string field) => Nba2K27GameModes.Normalize(request.GetProperty(field).GetString())
            ?? throw new InvalidDataException("Choose a supported game mode.");
        string from = Mode("from"), to = Mode("to");
        bool timing = request.GetProperty("timing").GetBoolean(), tempo = request.GetProperty("tempo").GetBoolean();
        if (from == to || !(timing || tempo)) throw new InvalidDataException("Choose two different modes and a setting to copy.");
        var meter = ResolveMeter(current);
        var source = meter with { GameMode = from };
        var destination = meter with { GameMode = to };
        string sourceKey = source.Key(this, current), destinationKey = destination.Key(this, current);
        double? saved = current.FeedbackTimingCorrections?.TryGetValue(sourceKey, out var exact) == true
            ? exact : source.Baseline?.TimingMs;
        if (!saved.HasValue && !source.VariedStroke &&
            SharedGameSettings?.ModeShotTimings?.GetValueOrDefault(from)?.TryGetValue(source.ShotGroupKey(this, current), out var clean) == true)
            saved = clean;
        if (!saved.HasValue) throw new InvalidDataException("Choose a mode calibrated for this shot profile.");

        double release = timing ? saved.Value : InitialCorrectionForMode(destination, current, destinationKey) ?? current.CorrectionMs;
        double offset = current.FeedbackTempoCorrection(tempo ? sourceKey : destinationKey, true) - current.TempoCorrectionMs
            + ((tempo ? source : destination).Baseline?.TempoMs ?? 0);
        var baselines = meter.Baselines is null ? new Dictionary<string, NbaModeBaseline>() : new(meter.Baselines);
        baselines[to] = new(release, offset) { CopyId = Guid.NewGuid() };
        var updated = meter with { Baselines = baselines };
        var preset = meter.TimingPresets?.GetValueOrDefault(timing ? sourceKey : destinationKey);
        if (preset is not null)
            updated = updated.WithTimingPreset((updated with { GameMode = to }).Key(this, current), preset);
        updated.Validate();
        return updated.Export();
    }

    public JsonElement ConfigureFeedbackPreferences(VisionSettings current, JsonElement preferences)
    {
        if (preferences.ValueKind != JsonValueKind.Object || !preferences.EnumerateObject().Any())
            throw new InvalidDataException("Choose a plugin setting to change.");
        var meter = NbaMeterSettings.Read(current);
        var before = meter;
        var seen = new HashSet<string>();
        string? newMode = null;
        NbaShotNotices? newNotices = null;
        foreach (var property in preferences.EnumerateObject())
        {
            if (!seen.Add(property.Name)) throw new InvalidDataException("Duplicate plugin setting.");
            var value = property.Value;
            bool flag = value.ValueKind is JsonValueKind.True or JsonValueKind.False;
            switch (property.Name)
            {
                case "consecutiveMissesRequired" when value.ValueKind == JsonValueKind.Number &&
                    value.TryGetInt32(out int count) && count >= 1:
                    meter = meter with { ConsecutiveMissesRequired = count };
                    break;
                case "consecutiveMissesRequired":
                    throw new InvalidDataException("Choose a whole number of consecutive misses starting at 1.");
                case "poseDetection" when flag:
                    meter = meter with { PoseDetection = value.GetBoolean() };
                    break;
                case "poseMeterSearch" when flag:
                    meter = meter with { PoseMeterSearch = value.GetBoolean() };
                    break;
                case "poseShotGrouping" when flag:
                    meter = meter with { PoseShotGrouping = value.GetBoolean() };
                    break;
                case "detectedMode" when value.ValueKind == JsonValueKind.String:
                    if (meter.ModeLocked == true || (meter.ModeLocked is null &&
                        (!string.IsNullOrEmpty(SharedGameSettings?.GameMode) || !string.IsNullOrEmpty(meter.GameMode))))
                        throw new InvalidOperationException("Game mode is locked.");
                    goto case "gameMode";
                case "gameMode":
                    if (value.ValueKind != JsonValueKind.String) throw new InvalidDataException("Choose a supported NBA 2K27 game mode.");
                    newMode = Nba2K27GameModes.Normalize(value.GetString())
                        ?? throw new InvalidDataException("Choose a supported NBA 2K27 game mode.");
                    meter = meter with { GameMode = newMode, ModeDetected = property.Name == "detectedMode" };
                    break;
                case "shotNotices":
                    newNotices = ShotNotices.With(value);
                    break;
                default:
                    throw new InvalidDataException("Invalid plugin setting.");
            }
        }
        meter.Validate();
        if (newNotices is not null && MeterTimingDirectory is { } folder)
            new Nba2K27ShotProfileStore(folder).SaveShotNotices(newNotices);
        if (newMode is not null && MeterTimingDirectory is { } directory)
        {
            var store = new Nba2K27ShotProfileStore(directory);
            var game = store.TryLoadGameSettings() ?? new Nba2K27GameSettings(EffectiveGamertag, meter.ShotMeterGraphic, meter.ShotMeterSize, meter.ShotMeterPlacement);
            before = before with { GameMode = game.GameMode };
            store.SaveGameSettings(game with { GameMode = newMode });
        }
        MeterEvidence.Timing.PoseOptions = meter.PoseOptions;
        return meter.LogControlChanges(before, seen.Contains("detectedMode")).Export();
    }
    public JsonElement ConfigureFeedbackTuning(VisionSettings current, bool enabled, long? generation)
    {
        var meter = ResolveMeter(current);
        string key = meter.Key(this, current);
        double shared = InitialCorrectionForMode(meter, current, key) ?? current.FeedbackCorrection(key, true);
        if (!enabled && generation.HasValue &&
            MeterEvidence.Timing.Snapshot(key, generation.Value, shared) is { } live)
            meter = meter.WithTimingPreset(key, live);
        if (enabled && meter.Policy.Locked) throw new InvalidOperationException("Unlock this shot profile before enabling Auto-Tune.");
        return (meter with { AutoOcrTiming = enabled }).LogControlChanges(meter).Export();
    }
    object IVisionCaptureProfile.DescribeLiveAssistance(VisionSettings settings)
    {
        var meter = ResolveMeter(settings);
        var action = meter.Action(this, settings);
        string key = action.ConfigurationKey;
        var shared = SharedGameSettings;
        if (shared is not null) Gamertags?.CheckActive(Id, shared.Gamertag, settings);
        string gameMode = Nba2K27GameModes.Normalize(meter.GameMode)
            ?? Nba2K27GameModes.DefaultFor(IsOnline);
        return new { key, startingCorrectionMs = InitialCorrectionForMode(meter, settings, key), minimalGreenSeedMs = NbaShotTiming.MinimalGreenSeedMs,
            gameSettings = new { gamertag = meter.Gamertag, shotMeterGraphic = meter.ShotMeterGraphic,
                shotMeterSize = meter.ShotMeterSize, shotMeterPlacement = meter.ShotMeterPlacement,
                gameMode, modeLocked = meter.ModeLocked ?? (!string.IsNullOrEmpty(shared?.GameMode) || !string.IsNullOrEmpty(meter.GameMode)),
                modeTimingOffsets = shared?.ModeTimingOffsets,
                modeProfiles = ModeReport?.Describe(this, settings, shared),
                shotNotices = ShotNotices },
            stickTrajectory = meter.Enabled && action.Kind == VisionActionKind.RightStickStroke ? new
            {
                durationMs = meter.EffectiveStrokeMs(settings), fullUpHoldMs = Math.Max(2, action.EndHoldMs),
                action.AnchorFraction, action.AnchorTimeFraction, smooth = action.Curve != VisionStrokeCurve.Linear,
                curve = meter.EffectiveStrokeCurveName,
                variation = meter.HumanizationEnabled ? new
                {
                    distribution = meter.JitterDistribution,
                    timingJitterMs = meter.TimingJitterMs,
                    tempoJitterMs = meter.TempoJitterMs,
                    fatTailProbability = meter.FatTailProbability,
                    axisDriftMinPercent = meter.AxisDriftMinPercent,
                    axisDriftMaxPercent = meter.AxisDriftMaxPercent,
                    microTremorPercent = meter.MicroTremorPercent,
                    contextualDrift = meter.ContextualDrift,
                } : null,
                automaticDown = action.UsesAssignedTrigger
            } : null };
    }
    string IVisionCaptureProfile.AnimationProfile => "nba2k27:" + ConfigurationFingerprint;
    object IVisionCaptureProfile.ExportProfile() => EffectiveGamertag == Gamertag ? this : this with { Gamertag = EffectiveGamertag };
    bool IVisionCaptureProfile.ReferenceTriggered(ControllerState input) => Math.Abs((int)input.RightY) > 16000 || ControlMap.IsPressed(ControlId.X, input, PaddleButtons.None);
    int IVisionCaptureProfile.ReferenceDelayMs => 200;
    void IVisionCaptureProfile.ValidateCapture(VisionTrainingCaptureSettings settings)
    {
        settings.Validate(); Validate();
        if (!settings.Configured || (settings.FeedbackRegion is null && settings.EvidenceMode != VisionEvidenceMode.SceneFirst))
            throw new InvalidDataException("Mark the gameplay scene and fixed shot feedback panel first.");
        if (settings.Purpose == VisionTrainingPurpose.MeterSupervisedTraining && (!UsesShotMeter ||
            (settings.EvidenceMode == VisionEvidenceMode.FixedRegions && settings.MeterRegion is null)))
            throw new InvalidDataException("NBA 2K27 training requires the shot meter on in the game and selected shot profile.");
        if (settings.Purpose == VisionTrainingPurpose.MeterOffValidation && UsesShotMeter)
            throw new InvalidDataException("NBA 2K27 meter-off validation requires the meter off in the game and selected profile.");
        if (settings.EvidenceMode == VisionEvidenceMode.Anchored)
        {
            if (string.IsNullOrWhiteSpace(settings.GameBuild))
                throw new InvalidDataException("Enter the game's build or patch in capture setup so training can match compatible recordings.");
            Nba2K27CaptureConfiguration.Read(settings.PluginConfiguration).Validate(CameraView, UsesShotMeter, requireReference: true);
        }
        if (settings.EvidenceMode == VisionEvidenceMode.Automatic)
        {
            if (string.IsNullOrWhiteSpace(settings.GameBuild)) throw new InvalidDataException("Enter the game build or patch before saving detected capture areas.");
            Nba2K27AutomaticCapture.Read(settings.PluginConfiguration).Validate(this, complete: true);
        }
    }

    VisionTrainingCaptureSettings IVisionCaptureProfile.ConfigureCapture(VisionTrainingCaptureSettings settings, ReadOnlySpan<byte> referenceBitmap)
    {
        if (settings.EvidenceMode == VisionEvidenceMode.Automatic)
        { Nba2K27AutomaticCapture.Read(settings.PluginConfiguration).Validate(this, complete: true); return settings; }
        if (settings.EvidenceMode != VisionEvidenceMode.Anchored) return settings;
        var configuration = Nba2K27CaptureConfiguration.Read(settings.PluginConfiguration);
        configuration.Validate(CameraView, UsesShotMeter, requireReference: false);
        if (!VisionTrainingCaptureSettings.Contains(settings.GameplayRegion, configuration.Player)
            || (configuration.Meter is { } meter && !VisionTrainingCaptureSettings.Contains(settings.GameplayRegion, meter))
            || configuration.Court.Any(p => p.X < settings.GameplayRegion.Left || p.Y < settings.GameplayRegion.Top
                || p.X > settings.GameplayRegion.Left + settings.GameplayRegion.Width || p.Y > settings.GameplayRegion.Top + settings.GameplayRegion.Height))
            throw new InvalidDataException("Keep the initial player, meter and floor anchors inside the gameplay image.");
        configuration = (configuration with { Viewport = settings.GameplayRegion }).WithReference(referenceBitmap);
        return settings with { PluginConfiguration = JsonSerializer.SerializeToElement(configuration, Nba2K27CaptureConfiguration.Json) };
    }

    IVisionRegionTracker? IVisionCaptureProfile.CreateRegionTracker(VisionSettings settings, Func<VisionCaptureModelSet, IVisionAnalysisModels>? models)
    {
        if (settings.TrainingCapture.EvidenceMode == VisionEvidenceMode.Automatic)
        {
            var automatic = Nba2K27AutomaticCapture.Read(settings.TrainingCapture.PluginConfiguration);
            automatic.Validate(this, settings.TrainingCapture.Configured);
            if (models is null) throw new InvalidOperationException("The host does not provide automatic pose/text detection.");
            return new Nba2K27AutomaticTracker(automatic, () => models(Nba2K27AutomaticCapture.Models), PlayerLabel(settings),
                MeterEvidence.Names, MeterTimingDirectory);
        }
        if (settings.TrainingCapture is not { Configured: true, EvidenceMode: VisionEvidenceMode.Anchored } capture) return null;
        var configuration = Nba2K27CaptureConfiguration.Read(capture.PluginConfiguration);
        configuration.Validate(CameraView, UsesShotMeter, requireReference: true);
        return new Nba2K27RegionTracker(configuration);
    }

    VisionSettings IVisionCaptureProfile.PrepareAutomaticCapture(VisionSettings settings)
    {
        var configuration = new Nba2K27AutomaticCapture { Gamertag = EffectiveGamertag, Camera = CameraView, MeterOn = UsesShotMeter };
        configuration.Validate(this, complete: false);
        if (PlayerLabel(settings) is { IsLastName: true, Text.Length: 0 })
            throw new InvalidDataException("This game mode shows your build's Last Name instead of your gamertag. Add the Last Name in Edit profile, then detect capture areas again.");
        return settings with { Crop = new(0, 0, 1, 1), TrainingCapture = settings.TrainingCapture with {
            Configured = false, EvidenceMode = VisionEvidenceMode.Automatic, GameplayRegion = new(0, 0, 1, 1),
            Purpose = UsesShotMeter ? VisionTrainingPurpose.MeterSupervisedTraining : VisionTrainingPurpose.MeterOffValidation,
            MeterRegion = null, FeedbackRegion = null, PluginConfiguration = JsonSerializer.SerializeToElement(configuration, Nba2K27CaptureConfiguration.Json) } };
    }
    VisionSettings IVisionCaptureProfile.PrepareCalibrationCapture(VisionSettings settings, int width, int height) => settings with {
        Crop = new(0, 0, 1, 1), TrainingCapture = settings.TrainingCapture with {
            Configured = true, SourceWidth = width, SourceHeight = height, EvidenceMode = VisionEvidenceMode.SceneFirst,
            GameplayRegion = new(0, 0, 1, 1), MeterRegion = null, FeedbackRegion = null, HudName = "Full gameplay calibration" } };
    bool IVisionCaptureProfile.CalibrationTriggered(ControllerState? input, VisionRegionObservation? observation)
    {
        if (input is { } state && (Math.Abs((int)state.RightY) > 16000 || ControlMap.IsPressed(ControlId.X, state, PaddleButtons.None))) return true;
        if (observation is not { Valid: true, Keypoints.Length: 17, BodyBounds: { } body } frame) return false;
        var p = frame.Keypoints;
        return p[5].Confidence >= .5 && p[6].Confidence >= .5 && p[9].Confidence >= .5 && p[10].Confidence >= .5
            && p[9].Y < p[5].Y + body.Height * .12 && p[10].Y < p[6].Y + body.Height * .12;
    }
    VisionSettings IVisionCaptureProfile.CompleteAutomaticCapture(VisionSettings settings, VisionRegionObservation observation, int width, int height)
    {
        if (!observation.Valid || !observation.AcquisitionComplete || observation.Identity?.ExpectedTag != PlayerLabel(settings).Text || observation.BodyBounds is not { } body)
            throw new InvalidDataException("Automatic capture acquisition has not confirmed this player and the required regions.");
        var configuration = Nba2K27AutomaticCapture.Read(settings.TrainingCapture.PluginConfiguration) with { Feedback = observation.Feedback,
            RelativeMeter = observation.Meter is { } meter ? new((meter.Left - body.Left) / body.Width, (meter.Top - body.Top) / body.Height, meter.Width / body.Width, meter.Height / body.Height) : null };
        return settings with { Crop = observation.Player, TrainingCapture = settings.TrainingCapture with {
            Configured = true, SourceWidth = width, SourceHeight = height, MeterRegion = observation.Meter, FeedbackRegion = observation.Feedback,
            PluginConfiguration = JsonSerializer.SerializeToElement(configuration, Nba2K27CaptureConfiguration.Json) } };
    }

    IReadOnlyList<VisionEvidenceRegion> IVisionCaptureProfile.EvidenceRegions(VisionSettings settings)
    {
        var layout = settings.TrainingCapture;
        var regions = new List<VisionEvidenceRegion> { new("player", "frames.bgra", 256, 256,
            layout.EvidenceMode == VisionEvidenceMode.SceneFirst ? layout.GameplayRegion : settings.Crop) };
        if (!layout.Configured) return regions;
        bool sceneFirst = layout.EvidenceMode is VisionEvidenceMode.SceneFirst or VisionEvidenceMode.Anchored or VisionEvidenceMode.Automatic;
        double width = layout.SourceWidth * layout.GameplayRegion.Width, height = layout.SourceHeight * layout.GameplayRegion.Height;
        double scale = Math.Min(1, 1280 / Math.Max(width, height));
        int sceneWidth = sceneFirst ? Math.Max(1, (int)Math.Round(width * scale)) : 640;
        int sceneHeight = sceneFirst ? Math.Max(1, (int)Math.Round(height * scale)) : 360;
        regions.Add(new("scene", "scene.bgra", sceneWidth, sceneHeight, layout.GameplayRegion));
        if (layout.EvidenceMode != VisionEvidenceMode.SceneFirst && layout.Purpose == VisionTrainingPurpose.MeterSupervisedTraining && layout.MeterRegion is { } meter)
            regions.Add(new("meter", "meter.bgra", 256, 256, meter));
        if (layout.FeedbackRegion is { } feedback) regions.Add(new("feedback", "feedback.bgra", 640, 192, feedback));
        return regions;
    }

    public int EffectiveWingspanInches => WingspanInches ?? HeightInches;
    public int Release2Percent => 100 - Release1Percent;

    [JsonIgnore]
    public string ConfigurationFingerprint
    {
        get
        {
            Validate();
            // Fixed-property canonical payload excludes display name and ID so duplicates of the
            // same game configuration share an identity; actual game-setting edits invalidate it.
            // LastName is left out too: it only locates the player, so adding one keeps saved timing.
            var identity = JsonSerializer.SerializeToNode(new
            {
                version = 3, heightInches = HeightInches, wingspanInches = EffectiveWingspanInches,
                threePointRating = ThreePointRating, cameraView = CameraView,
                @base = Normalize(Base), upperRelease1 = Normalize(UpperRelease1), upperRelease2 = Normalize(UpperRelease2),
                usesShotMeter = UsesShotMeter, meterReleaseType = UsesShotMeter ? Normalize(MeterReleaseType) : "",
                shotSpeed = ShotSpeed, release1Percent = Release1Percent, release2Percent = Release2Percent,
                isOnline = IsOnline
            })!.AsObject();
            // Existing model manifests refer to the exact version 3 identity.
            // Only the migrated mode with the original default span can use it.
            if (UsesOriginalMode && EffectiveWingspanInches == LegacySetup!.HeightInches)
            {
                identity.Remove("wingspanInches");
                identity.Remove("isOnline");
            }
            if (IsGoatBuild)
            {
                identity["buildType"] = "goat";
                identity["goatBuild"] = EffectiveGoatBuild;
            }
            string canonical = identity.ToJsonString();
            string gamertag = EffectiveGamertag;
            if (gamertag.Length != 0) canonical += "\nidentity-tag-v1:" + Normalize(gamertag);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        }
    }

    public static string FormatHeight(int inches) => $"{inches / 12}' {inches % 12}\"";
    public static string FormatCompactHeight(int inches) => $"{inches / 12}'{inches % 12}";

    public static string? NormalizePosition(string? position) => position?.Trim().ToUpperInvariant() switch
    {
        "PG" or "POINT GUARD" or "POINTGUARD" => "PG",
        "SG" or "SHOOTING GUARD" or "SHOOTINGGUARD" => "SG",
        "SF" or "SMALL FORWARD" or "SMALLFORWARD" => "SF",
        "PF" or "POWER FORWARD" or "POWERFORWARD" => "PF",
        "C" or "CENTER" => "C",
        _ => null
    };

    public static string PositionDisplayName(string? position) => NormalizePosition(position) switch
    {
        "PG" => "Point Guard",
        "SG" => "Shooting Guard",
        "SF" => "Small Forward",
        "PF" => "Power Forward",
        "C" => "Center",
        _ => "Point Guard"
    };

    internal static string InferLegacyPosition(int heightInches, string? name)
    {
        string label = name ?? "";
        if (label.Contains("center", StringComparison.OrdinalIgnoreCase) || label.Contains("stretch", StringComparison.OrdinalIgnoreCase) || label.Contains("big", StringComparison.OrdinalIgnoreCase)) return "C";
        if (label.Contains("power forward", StringComparison.OrdinalIgnoreCase) || label.Contains("pf", StringComparison.OrdinalIgnoreCase)) return "PF";
        if (label.Contains("small forward", StringComparison.OrdinalIgnoreCase) || label.Contains("sf", StringComparison.OrdinalIgnoreCase)) return "SF";
        if (label.Contains("shooting guard", StringComparison.OrdinalIgnoreCase) || label.Contains("sg", StringComparison.OrdinalIgnoreCase)) return "SG";
        if (label.Contains("point guard", StringComparison.OrdinalIgnoreCase) || label.Contains("pg", StringComparison.OrdinalIgnoreCase)) return "PG";
        return heightInches >= 83 ? "C" : heightInches >= 81 ? "PF" : heightInches >= 79 ? "SF" : heightInches >= 77 ? "SG" : "PG";
    }

    // Runtime-only state (MeterEvidence / MeterTimingDirectory) must not affect saved-profile equality.
    public bool Equals(Nba2K27ShotProfile? other) => other is not null
        && Id == other.Id && Name == other.Name && HeightInches == other.HeightInches
        && WingspanInches == other.WingspanInches && IsOnline == other.IsOnline && LegacySetup == other.LegacySetup
        && EffectiveBuildType == other.EffectiveBuildType && EffectiveGoatBuild == other.EffectiveGoatBuild
        && EffectivePosition == other.EffectivePosition
        && ThreePointRating == other.ThreePointRating && Base == other.Base
        && UpperRelease1 == other.UpperRelease1 && UpperRelease2 == other.UpperRelease2
        && UsesShotMeter == other.UsesShotMeter && MeterReleaseType == other.MeterReleaseType
        && ShotSpeed == other.ShotSpeed && Release1Percent == other.Release1Percent
        && CameraView == other.CameraView && Gamertag == other.Gamertag
        && EffectiveLastName == other.EffectiveLastName;

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id); hash.Add(Name); hash.Add(HeightInches); hash.Add(WingspanInches); hash.Add(IsOnline);
        hash.Add(LegacySetup); hash.Add(EffectiveBuildType); hash.Add(EffectiveGoatBuild); hash.Add(EffectivePosition);
        hash.Add(ThreePointRating); hash.Add(Base); hash.Add(UpperRelease1); hash.Add(UpperRelease2);
        hash.Add(UsesShotMeter); hash.Add(MeterReleaseType); hash.Add(ShotSpeed);
        hash.Add(Release1Percent); hash.Add(CameraView); hash.Add(Gamertag); hash.Add(EffectiveLastName);
        return hash.ToHashCode();
    }

    private static string Normalize(string text) => text.Trim().Normalize(NormalizationForm.FormC);
    private static void CheckOptionalLabel(string? text, int maximum, string name)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        CheckLabel(text, maximum, name);
    }
    private static void CheckLabel(string? text, int maximum, string name)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > maximum || text.Any(char.IsControl))
            throw new InvalidDataException($"{name} must contain 1–{maximum} readable characters.");
        try { _ = text.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException error) { throw new InvalidDataException($"{name} contains invalid Unicode text.", error); }
    }
}
