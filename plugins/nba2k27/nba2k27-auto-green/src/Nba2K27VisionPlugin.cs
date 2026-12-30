using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed class Nba2K27VisionPlugin : IVisionGamePlugin, IGameControllerPlugin, IHistoryPlugin
{
    private readonly Nba2K27ShotProfileStore _store;
    private Nba2K27ShotProfile[] _profiles = [];
    private readonly NbaModeReport _modeReport;
    private Nba2K27ShotProfile? _selected;
    private static readonly JsonSerializerOptions Format = new() { PropertyNameCaseInsensitive = true, MaxDepth = 8 };
    private static readonly VisionPlayerControlOption[] ModeOptions = Nba2K27GameModes.All
        .Select(mode => new VisionPlayerControlOption(mode.Id, mode.Label, ModeIcon(mode)))
        .ToArray();

    private static string ModeIcon(Nba2K27GameMode mode)
    {
        var assembly = typeof(Nba2K27GameModes).Assembly;
        string icon = mode.TeamSize == 1 ? mode.Id + "-1v1" : mode.Id;
        using var stream = assembly.GetManifestResourceStream($"Modes.{icon}.png")
            ?? (mode.Venue is null ? null : assembly.GetManifestResourceStream($"Modes.{mode.Venue}.png"));
        if (stream is null) return mode.IconGeometry;
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return "data:image/png;base64," + Convert.ToBase64String(bytes);
    }

    private const string BasketballIconGeometry =
        "M12,2 A10,10 0 1 1 11.99,2 Z M2,12 H22 M12,2 V22 M5.2,4.7 A11,11 0 0 1 5.2,19.3 M18.8,4.7 A11,11 0 0 0 18.8,19.3";

    public string Id => "nba2k27-auto-green";
    public string Name => "Auto-Green";
    public HistorySchema History => NbaHistorySchema.Current;
    public string? HistoryMode(VisionSettings settings) => ResolveActiveMode(settings)?.Id;
    public IReadOnlyList<PluginControllerAction> ControllerActions { get; } =
    [
        new("auto-green-shot", "Auto-Green Shot", PluginControllerActionKind.VisionTrigger,
            Description: "Triggers Auto-Green shot meter timing while Auto-assistance is on.")
    ];
    public IVisionFeedbackSession CreateFeedbackSession(VisionSettings settings)
    {
        var mode = ResolveActiveMode(settings);
        return new NbaFeedbackSession(settings, _selected?.MeterEvidence, mode?.IsOnline ?? _selected?.IsOnline, _selected);
    }
    public IVisionEnvironmentMonitor? CreateEnvironmentMonitor(VisionSettings settings)
    {
        var profile = _selected;
        // Read the persisted choices before ResolveMeter supplies an online/offline default.
        // Changing mode restarts capture, so the next monitor sees the new selection.
        var options = NbaMeterSettings.Read(settings);
        bool detectMode = options.ModeLocked == false || (options.ModeLocked is null && Nba2K27GameModes.Normalize(_store.TryLoadGameSettings()?.GameMode) is null
            && Nba2K27GameModes.Normalize(options.GameMode) is null);
        return new Nba2K27GameModeDetector(() => ResolveActiveMode(settings)?.Id ?? Nba2K27GameModes.DefaultId,
            profile?.MeterEvidence.Names, () => profile?.PlayerLabel(settings), profile?.MeterTimingDirectory,
            detectMode: detectMode);
    }
    public bool UseSavedFeedback(VisionSettings settings) => true;
    public double? InitialFeedbackCorrection(VisionSettings settings, string actionKey)
    {
        if (_selected is null) return null;
        var meter = _selected.ResolveMeter(settings);
        return _selected.InitialCorrectionForMode(meter, settings, actionKey);
    }
    private Nba2K27GameMode? ResolveActiveMode(VisionSettings settings)
    {
        var meter = _selected?.ResolveMeter(settings) ?? NbaMeterSettings.Read(settings);
        string modeId = Nba2K27GameModes.Normalize(meter.GameMode)
            ?? Nba2K27GameModes.Normalize(_store.TryLoadGameSettings()?.GameMode)
            ?? Nba2K27GameModes.DefaultFor(_selected?.IsOnline == true);
        return Nba2K27GameModes.Find(modeId);
    }
    public VisionPlayerMenu DescribePlayerMenu(VisionSettings settings, bool outputArmed = false)
    {
        var meter = _selected?.ResolveMeter(settings) ?? NbaMeterSettings.Read(settings);
        bool hasProfile = _selected is not null;
        bool usesMeter = _selected?.UsesShotMeter == true;
        var profileOptions = _profiles
            .Select(p => new VisionPlayerControlOption(p.Id.ToString(), p.Name))
            .ToArray();
        var activeMode = ResolveActiveMode(settings) ?? Nba2K27GameModes.All[0];
        return new(Name, BasketballIconGeometry,
        [
            new("profile", "Shot profile", VisionPlayerControlKind.Choice,
                Enabled: profileOptions.Length > 0,
                SelectedOptionId: _selected?.Id.ToString(),
                Options: profileOptions),
            new("gameMode", "Game mode", VisionPlayerControlKind.Choice,
                Enabled: hasProfile,
                SelectedOptionId: activeMode.Id,
                Options: ModeOptions),
            new("assistance", "Auto-assistance", VisionPlayerControlKind.Toggle,
                Enabled: usesMeter,
                BoolValue: outputArmed),
            new("autoTune", "Auto-tune shot timing", VisionPlayerControlKind.Toggle,
                Enabled: usesMeter && outputArmed && !meter.Policy.Locked,
                BoolValue: usesMeter && outputArmed && meter.AutoOcrTiming),
            new("poseMeterSearch", "Use pose to find meter", VisionPlayerControlKind.Toggle,
                Enabled: hasProfile,
                BoolValue: meter.PoseDetection && meter.PoseMeterSearch),
            new("poseShotGrouping", "Identify shot type from pose", VisionPlayerControlKind.Toggle,
                Enabled: hasProfile,
                BoolValue: meter.PoseDetection && meter.PoseShotGrouping),
            new("consecutiveMisses", "Consecutive misses required", VisionPlayerControlKind.Stepper,
                Enabled: hasProfile,
                IntValue: meter.ConsecutiveMissesRequired,
                MinValue: 1,
                MaxValue: int.MaxValue)
        ], QuickChoiceControlId: "gameMode");
    }
    public bool PlayerControlRequiresRestart(string controlId) => controlId is "gameMode" or "detectedMode";
    public JsonElement? PreparePlayerControlPreferences(string controlId, JsonElement value)
    {
        switch (controlId)
        {
            case "detectedMode":
            case "gameMode":
            {
                string raw = value.ValueKind == JsonValueKind.String ? (value.GetString() ?? "") : "";
                var mode = Nba2K27GameModes.Find(raw)
                    ?? throw new InvalidDataException("Choose a supported NBA 2K27 game mode.");
                return controlId == "detectedMode" ? JsonSerializer.SerializeToElement(new { detectedMode = mode.Id })
                    : JsonSerializer.SerializeToElement(new { gameMode = mode.Id });
            }
            case "poseMeterSearch":
            {
                bool on = value.ValueKind is JsonValueKind.True or JsonValueKind.False && value.GetBoolean();
                return JsonSerializer.SerializeToElement(on
                    ? (object)new { poseDetection = true, poseMeterSearch = true }
                    : new { poseMeterSearch = false });
            }
            case "poseShotGrouping":
            {
                bool on = value.ValueKind is JsonValueKind.True or JsonValueKind.False && value.GetBoolean();
                return JsonSerializer.SerializeToElement(on
                    ? (object)new { poseDetection = true, poseShotGrouping = true }
                    : new { poseShotGrouping = false });
            }
            case "consecutiveMisses":
            {
                int count = value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parsed) ? Math.Max(1, parsed) : 1;
                return JsonSerializer.SerializeToElement(new { consecutiveMissesRequired = count });
            }
            default:
                return null;
        }
    }
    public JsonElement? EnablePlayerAssistance(VisionSettings settings)
    {
        var meter = NbaMeterSettings.Read(settings) with { Enabled = true };
        meter.Validate();
        return meter.Export();
    }
    public string AcquisitionInstructions => "Return to gameplay and take one manual shot. Its full gameplay clip is saved when controller input or a raised-hands pose triggers capture.";
    public string ReviewInstructions => "Review the detected player, meter, court and feedback areas.";
    public string ReferenceInstructions => "Return to gameplay and take one manual shot. Waiting for fresh physical input to capture the meter reference.";
    public string? ResolveLegacyControllerAction(string command) => command == "nbaFeedback" ? "feedback" : null;
    public string OutputContract => "temporal-release-v1";
    public string TrainingWorkflowFile => "Run-NbaTraining.py";
    public IReadOnlyList<string> CameraViews => Nba2K27ShotProfile.CameraViews;
    public IReadOnlyList<IVisionCaptureProfile> Profiles => _profiles;
    public IVisionCaptureProfile? SelectedProfile => _selected;

    internal Nba2K27VisionPlugin(string? directory, NbaGamertagSync? sync = null)
    {
        _store = new(directory, sync);
        _modeReport = new(() => _profiles, directory is null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AccessRelayStudio", "Vision")
            : null);
        _store.RepairGamertags();
        _profiles = LoadProfiles();
        if (_store.LoadSelectedId() is Guid id) _selected = _profiles.FirstOrDefault(profile => profile.Id == id);
        if (directory is null) NbaPhysicalFillCalibration.Apply(_store, _profiles);
    }

    public void SelectProfile(Guid id)
    {
        var selected = _store.Load(id) with { MeterTimingDirectory = _store.DirectoryPath, Gamertags = _store.Gamertags, ModeReport = _modeReport };
        _store.Select(id);
        _selected = selected;
    }

    public IVisionCaptureProfile SaveProfile(JsonElement data, string expectedFingerprint)
    {
        var profile = data.Deserialize<Nba2K27ShotProfile>(Format) ?? throw new InvalidDataException("The shot setup is empty.");
        string gamertag = _store.TryLoadGameSettings() is { } game ? game.Gamertag : (profile.Gamertag ?? "").Trim().Normalize();
        profile = profile with { Gamertag = gamertag, MeterTimingDirectory = _store.DirectoryPath, Gamertags = _store.Gamertags, ModeReport = _modeReport };
        if (profile.Id == Guid.Empty) profile = profile with { Id = Guid.NewGuid() };
        // The migration metadata belongs to the saved profile, never the editor.
        profile = profile with { LegacySetup = _profiles.FirstOrDefault(p => p.Id == profile.Id)?.LegacySetup };
        profile = profile with { Position = profile.EffectivePosition, Nickname = (profile.Nickname ?? "").Trim(), LastName = profile.EffectiveLastName };
        profile = profile with { Name = profile.InferredName };
        profile.Validate();
        if (expectedFingerprint.Length != 0 && _profiles.Any(item => item.Id == profile.Id)
            && _store.Load(profile.Id).ConfigurationFingerprint != expectedFingerprint)
            throw new InvalidOperationException("This setup changed elsewhere. Reopen it before saving.");
        _store.Save(profile); Reload(); SelectProfile(profile.Id);
        return _selected!;
    }

    public IVisionCaptureProfile DuplicateProfile(Guid id, string name)
    {
        // The build name of a copy is the same, so its nickname is what tells the two apart.
        var original = _store.Load(id);
        original = original with { Position = original.EffectivePosition };
        string nickname = (original.Nickname ?? "").Trim();
        string Numbered(int n)
        {
            string ending = n == 1 ? "copy" : $"copy {n}";
            int room = Nba2K27ShotProfile.MaximumNicknameLength - ending.Length - 1;
            return nickname.Length == 0 ? char.ToUpperInvariant(ending[0]) + ending[1..] : $"{(nickname.Length > room ? nickname[..room].TrimEnd() : nickname)} {ending}";
        }
        string free = Enumerable.Range(1, _profiles.Length + 1).Select(Numbered)
            .First(n => !_profiles.Any(p => string.Equals(p.Nickname, n, StringComparison.OrdinalIgnoreCase)));
        var copy = original with { Id = Guid.NewGuid(), Nickname = free };
        copy = copy with { Name = copy.InferredName };
        _store.Save(copy); Reload(); SelectProfile(copy.Id); return _selected!;
    }

    public void DeleteProfile(Guid id)
    {
        _store.Delete(id); Reload(); if (_selected?.Id == id) _selected = null;
        NbaMeterTimingStore.DeleteProfile(_store.DirectoryPath, id);
    }

    private Nba2K27ShotProfile[] LoadProfiles() =>
        _store.LoadAll().Select(profile => profile with { MeterTimingDirectory = _store.DirectoryPath, Gamertags = _store.Gamertags, ModeReport = _modeReport }).ToArray();
    private void Reload() => _profiles = LoadProfiles();

    public (StudioProfile Profile, object Result) ApplyControllerAction(StudioProfile profile, string action, JsonElement args)
    {
        if (profile.GamePack?.Id != Id || action != "feedback") throw new InvalidOperationException("This action requires an NBA 2K27 pack setup.");
        var adjustment = Nba2K27Tuning.Suggest(Choice<Nba2K27TimingFeedback>(args, "timingFeedback"), Choice<Nba2K27TempoFeedback>(args, "tempoFeedback"));
        if (args.TryGetProperty("id", out var savedId) && savedId.ValueKind == JsonValueKind.String && Guid.TryParse(savedId.GetString(), out var id))
        {
            if (!profile.Recordings.TryGetValue(id, out var recording)) throw new InvalidOperationException("That sequence no longer exists.");
            return (profile.WithRecording(Nba2K27Tuning.Apply(recording, adjustment)), adjustment);
        }
        var variant = Choice<ShotVariant>(args, "variant");
        if (profile.Timings.IsEmpty) profile = profile with { Timings = Nba2K27Tuning.Presets };
        return (profile.WithTiming(variant, Nba2K27Tuning.Apply(profile.GetTiming(variant), adjustment)), adjustment);
    }

    private static T Choice<T>(JsonElement args, string name) where T : struct, Enum =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && Enum.TryParse<T>(value.GetString(), true, out var result) && Enum.IsDefined(result)
            ? result : throw new InvalidDataException("Choose a supported " + name + ".");
}
