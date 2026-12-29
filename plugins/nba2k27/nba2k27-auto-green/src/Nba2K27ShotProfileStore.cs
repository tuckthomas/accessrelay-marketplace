using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Shared NBA 2K27 settings that stay consistent across all shot profiles.</summary>
internal sealed record Nba2K27GameSettings(
    string Gamertag = "",
    string ShotMeterGraphic = "Curve",
    string ShotMeterSize = "Large",
    string ShotMeterPlacement = "To The Side",
    string GameMode = "",
    Dictionary<string, double>? ModeTimingOffsets = null,
    Dictionary<string, Dictionary<string, double>>? ModeShotTimings = null)
{
    internal const int MaximumShotTimings = 64;
    internal const double MaxCrossModeShotDeltaMs = 25;

    /// <summary>Where a jump shot without its own result in this mode should start.
    /// The mode's delay comes from other jump shots tuned there. The difference between
    /// two jump shots comes from modes where both were tuned.</summary>
    internal double? StartingCorrection(string modeId, string shotKey)
    {
        if (ModeShotTimings?.GetValueOrDefault(modeId) is not { Count: > 0 } here)
        {
            if (ModeTimingOffsets?.TryGetValue(modeId, out double saved) == true) return saved;
            return SameClassFallback(modeId, shotKey);
        }
        if (here.TryGetValue(shotKey, out double known)) return known;
        bool targetOnline = Nba2K27GameModes.Find(modeId)?.IsOnline == true;
        var estimates = new List<double>();
        foreach (var (mode, shots) in ModeShotTimings)
        {
            if (mode == modeId || !shots.TryGetValue(shotKey, out double elsewhere)) continue;
            if (!targetOnline && Nba2K27GameModes.Find(mode)?.IsOnline == true) continue;
            foreach (var (other, correction) in here)
                if (shots.TryGetValue(other, out double reference) &&
                    Math.Abs(elsewhere - reference) <= MaxCrossModeShotDeltaMs)
                    estimates.Add(correction + elsewhere - reference);
        }
        return Median(estimates.Count > 0 ? estimates : here.Values);
    }

    private double? SameClassFallback(string modeId, string shotKey)
    {
        if (Nba2K27GameModes.Find(modeId) is not { } targetMode) return null;
        bool targetOnline = targetMode.IsOnline;
        var sameShot = new List<double>();
        if (ModeShotTimings is not null)
        {
            foreach (var (mode, shots) in ModeShotTimings)
            {
                if (mode.Equals(modeId, StringComparison.OrdinalIgnoreCase)) continue;
                if (Nba2K27GameModes.Find(mode)?.IsOnline != targetOnline) continue;
                if (shots.TryGetValue(shotKey, out double value)) sameShot.Add(value);
            }
        }
        if (sameShot.Count > 0) return Median(sameShot);
        var sameClass = new List<double>();
        if (ModeTimingOffsets is not null)
        {
            foreach (var (mode, offset) in ModeTimingOffsets)
            {
                if (mode.Equals(modeId, StringComparison.OrdinalIgnoreCase)) continue;
                if (Nba2K27GameModes.Find(mode)?.IsOnline != targetOnline) continue;
                sameClass.Add(offset);
            }
        }
        return sameClass.Count > 0 ? Median(sameClass) : null;
    }

    internal static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return .5 * sorted[(sorted.Length - 1) / 2] + .5 * sorted[sorted.Length / 2];
    }

    public void Validate()
    {
        if (Gamertag is null || Gamertag.Length > 32 || Gamertag.Any(char.IsControl))
            throw new InvalidDataException("Enter a displayed gamertag of at most 32 characters.");
        if (!NbaMeterSettings.ShotMeterGraphics.Contains(ShotMeterGraphic)
            || !NbaMeterSettings.ShotMeterSizes.Contains(ShotMeterSize)
            || !NbaMeterSettings.ShotMeterPlacements.Contains(ShotMeterPlacement))
            throw new InvalidDataException("Choose supported game meter settings.");
        if (!string.IsNullOrWhiteSpace(GameMode) && Nba2K27GameModes.Find(GameMode) is null)
            throw new InvalidDataException("Choose a supported NBA 2K27 game mode.");
        if (ModeTimingOffsets?.Any(pair => Nba2K27GameModes.Find(pair.Key) is null
            || !double.IsFinite(pair.Value) || Math.Abs(pair.Value) > 1000) == true)
            throw new InvalidDataException("Saved game mode timing offsets are invalid.");
        if (ModeShotTimings?.Any(mode => Nba2K27GameModes.Find(mode.Key) is null || mode.Value is null
            || mode.Value.Count > MaximumShotTimings
            || mode.Value.Any(shot => !double.IsFinite(shot.Value) || Math.Abs(shot.Value) > 1000)) == true)
            throw new InvalidDataException("Saved jump-shot timings are invalid.");
    }
}

/// <summary>Separate versioned storage; shot profiles never enter the macro-profile enumeration.</summary>
internal sealed class Nba2K27ShotProfileStore
{
    private const int Version = 1;
    private const int MaximumFileBytes = 64 * 1024;
    private const string SelectionFile = "selected-shot-profile.txt";
    private const string GameSettingsFile = "game-settings.json";
    // Not .json: those files count toward the shot profile limit.
    private const string ShotNoticesFile = "shot-notices.config";
    private static readonly object _gate = new();
    private sealed record Document(int Version, Nba2K27ShotProfile Profile);
    private sealed record GameSettingsDocument(int Version, Nba2K27GameSettings Settings);
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 8,
        WriteIndented = true
    };

    public string DirectoryPath { get; }

    internal NbaGamertagSync Gamertags { get; }

    public Nba2K27ShotProfileStore(string? directory, NbaGamertagSync? sync = null)
    {
        DirectoryPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AccessRelayStudio", "Nba2K27", "ShotProfiles")));
        // Isolated profile stores must never reach into a user's live Vision settings.
        Gamertags = sync ?? new NbaGamertagSync(DirectoryPath, directory is null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AccessRelayStudio", "Vision")
            : null);
    }

    public IReadOnlyList<Nba2K27ShotProfile> LoadAll()
    {
        lock (_gate)
        {
            if (!Directory.Exists(DirectoryPath)) return Array.Empty<Nba2K27ShotProfile>();
            var result = new List<Nba2K27ShotProfile>();
            foreach (string path in Directory.EnumerateFiles(DirectoryPath, "*.json", SearchOption.TopDirectoryOnly)
                .Take(Nba2K27ShotProfile.MaximumProfiles + 1))
            {
                if (result.Count == Nba2K27ShotProfile.MaximumProfiles) break;
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) || id == Guid.Empty) continue;
                try { result.Add(Load(id)); }
                catch (Exception error) when (IsInvalidOrUnavailable(error)) { }
            }
            return result.OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    public Nba2K27ShotProfile Load(Guid id) => Load(id, null);

    // An explicit mode is only used by an import of a pre-mode profile.
    internal Nba2K27ShotProfile Load(Guid id, bool? initialOnline)
    {
        string path = PathFor(id);
        lock (_gate)
        {
            Document document;
            JsonNode root;
            try
            {
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (input.Length <= 0 || input.Length > MaximumFileBytes)
                    throw new InvalidDataException("The shot profile is empty or too large.");
                root = JsonNode.Parse(input, new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                    new JsonDocumentOptions { MaxDepth = Format.MaxDepth })
                    ?? throw new InvalidDataException("The shot profile is empty.");
                document = root.Deserialize<Document>(Format) ?? throw new InvalidDataException("The shot profile is empty.");
            }
            catch (JsonException error) { throw new InvalidDataException("The shot profile JSON is invalid.", error); }
            if (document.Version != Version || document.Profile is null || document.Profile.Id != id)
                throw new InvalidDataException("The shot profile version or filename identity is invalid.");
            var profile = document.Profile;
            var fields = root["profile"]!.AsObject();
            // Keep the v1 envelope readable by the previous release. Both new
            // fields are written in the same atomic replacement, once per ID.
            if (profile.LegacySetup is null && !fields.ContainsKey("isOnline") && !fields.ContainsKey("wingspanInches"))
            {
                bool online = initialOnline ?? HasOnlineLabel(profile.Name);
                profile = profile with
                {
                    IsOnline = online, WingspanInches = profile.HeightInches,
                    LegacySetup = new NbaLegacySetup(online, profile.HeightInches)
                };
                profile.Validate();
                fields["isOnline"] = online;
                fields["wingspanInches"] = profile.HeightInches;
                fields["legacySetup"] = JsonSerializer.SerializeToNode(profile.LegacySetup, Format);
                byte[] updated = JsonSerializer.SerializeToUtf8Bytes(root, Format);
                if (updated.Length <= MaximumFileBytes)
                {
                    try
                    {
                        string backup = path + ".before-player-fields.bak";
                        if (!File.Exists(backup)) File.Copy(path, backup);
                        WriteAtomically(path, updated);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // A read-only store can still open the profile. Retry on the next load.
                        if (initialOnline.HasValue) throw;
                    }
                }
            }
            else profile.Validate();
            if (TryLoadGameSettings() is { } shared)
                profile = profile with { Gamertag = shared.Gamertag };
            if (string.IsNullOrWhiteSpace(profile.Position))
                profile = profile with { Position = profile.EffectivePosition };
            return profile.UsesShotMeter ? profile : profile with { MeterReleaseType = "" };
        }
    }

    private static bool HasOnlineLabel(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var words = name.Split([' ', '(', ')', '[', ']', '/', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Contains("Offline", StringComparer.OrdinalIgnoreCase)) return false;
        return words.Any(word => word.ToUpperInvariant() is "ONLINE" or "THEATER" or "CREWHQ" or "PARK" or "REC");
    }

    internal Nba2K27GameSettings? TryLoadGameSettings()
    {
        string path = Path.Combine(DirectoryPath, GameSettingsFile);
        lock (_gate)
        {
            if (!File.Exists(path)) return null;
            try
            {
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (input.Length <= 0 || input.Length > MaximumFileBytes) return null;
                var document = JsonSerializer.Deserialize<GameSettingsDocument>(input, Format);
                if (document?.Version != Version || document.Settings is null) return null;
                var normalized = document.Settings with
                {
                    Gamertag = (document.Settings.Gamertag ?? "").Trim().Normalize(),
                    GameMode = Nba2K27GameModes.Normalize(document.Settings.GameMode) ?? ""
                };
                normalized.Validate();
                return normalized;
            }
            catch (Exception error) when (IsInvalidOrUnavailable(error)) { return null; }
        }
    }

    internal static Nba2K27GameSettings? TryReadGameSettings(string? directory)
        => string.IsNullOrWhiteSpace(directory) ? null : new Nba2K27ShotProfileStore(directory).TryLoadGameSettings();

    internal void SaveGameSettings(Nba2K27GameSettings settings)
    {
        string path = Path.Combine(DirectoryPath, GameSettingsFile);
        lock (_gate)
        {
            var existing = TryLoadGameSettings();
            var mergedOffsets = settings.ModeTimingOffsets ?? existing?.ModeTimingOffsets;
            string mode = Nba2K27GameModes.Normalize(settings.GameMode)
                ?? (!string.IsNullOrWhiteSpace(settings.GameMode) ? settings.GameMode.Trim() : existing?.GameMode ?? "");
            var normalized = settings with
            {
                Gamertag = (settings.Gamertag ?? "").Trim().Normalize(),
                GameMode = mode,
                ModeTimingOffsets = mergedOffsets is { Count: > 0 } ? new(mergedOffsets, StringComparer.OrdinalIgnoreCase) : null,
                ModeShotTimings = settings.ModeShotTimings ?? existing?.ModeShotTimings
            };
            normalized.Validate();
            Directory.CreateDirectory(DirectoryPath);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new GameSettingsDocument(Version, normalized), Format);
            if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("The game settings file is too large.");
            WriteAtomically(path, bytes);
            if (normalized.Gamertag != existing?.Gamertag)
                Gamertags.Refresh(normalized.Gamertag);
        }
    }

    internal void RepairGamertags()
    {
        lock (_gate)
        {
            if (TryLoadGameSettings() is { } shared) Gamertags.Refresh(shared.Gamertag);
        }
    }

    // An unreadable file falls back to the defaults, so a notification can never hold up a shot.
    internal static NbaShotNotices ReadShotNotices(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return new();
        try
        {
            string path = Path.Combine(directory, ShotNoticesFile);
            return File.Exists(path) && JsonSerializer.Deserialize<NbaShotNotices>(File.ReadAllBytes(path), Format) is { } saved ? saved : new();
        }
        catch (Exception error) when (IsInvalidOrUnavailable(error) || error is JsonException) { return new(); }
    }

    internal void SaveShotNotices(NbaShotNotices notices)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            WriteAtomically(Path.Combine(DirectoryPath, ShotNoticesFile), JsonSerializer.SerializeToUtf8Bytes(notices, Format));
        }
    }

    internal void RecordModeTiming(string modeId, string shotKey, double correctionMs)
    {
        if (Nba2K27GameModes.Normalize(modeId) is not { } mode || !double.IsFinite(correctionMs) || Math.Abs(correctionMs) > 1000)
            return;
        lock (_gate)
        {
            var current = TryLoadGameSettings() ?? new Nba2K27GameSettings();
            var timings = current.ModeShotTimings is null
                ? new Dictionary<string, Dictionary<string, double>>()
                : new Dictionary<string, Dictionary<string, double>>(current.ModeShotTimings);
            // Rewrite the entry last, so the oldest ones are dropped first.
            var shots = (timings.GetValueOrDefault(mode) ?? []).Where(shot => shot.Key != shotKey)
                .TakeLast(Nba2K27GameSettings.MaximumShotTimings - 1).ToDictionary();
            shots[shotKey] = correctionMs;
            timings[mode] = shots;
            var offsets = current.ModeTimingOffsets is null
                ? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, double>(current.ModeTimingOffsets, StringComparer.OrdinalIgnoreCase);
            offsets[mode] = Nba2K27GameSettings.Median(shots.Values);
            SaveGameSettings(current with { ModeTimingOffsets = offsets, ModeShotTimings = timings });
        }
    }

    public void Save(Nba2K27ShotProfile profile)
    {
        profile.Validate();
        if (!profile.UsesShotMeter) profile = profile with { MeterReleaseType = "" };
        string path = PathFor(profile.Id);
        lock (_gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            if (!File.Exists(path) && Directory.EnumerateFiles(DirectoryPath, "*.json", SearchOption.TopDirectoryOnly)
                .Take(Nba2K27ShotProfile.MaximumProfiles).Count() >= Nba2K27ShotProfile.MaximumProfiles)
                throw new InvalidOperationException($"Save up to {Nba2K27ShotProfile.MaximumProfiles} shot profiles. Delete one before creating another.");
            if (TryLoadGameSettings() is { } shared) profile = profile with { Gamertag = shared.Gamertag };
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Version, profile), Format);
            if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("The shot profile is too large.");
            WriteAtomically(path, bytes);
        }
    }

    public Nba2K27ShotProfile Duplicate(Guid id, string newName)
    {
        lock (_gate)
        {
            var copy = Load(id) with { Id = Guid.NewGuid(), Name = newName?.Trim() ?? "" };
            Save(copy);
            return copy;
        }
    }

    public void Delete(Guid id)
    {
        string path = PathFor(id);
        lock (_gate)
        {
            bool selected = LoadSelectedId() == id;
            File.Delete(path);
            if (selected) File.Delete(Path.Combine(DirectoryPath, SelectionFile));
        }
    }

    public Guid? LoadSelectedId()
    {
        lock (_gate)
        {
            try
            {
                using var input = File.Open(Path.Combine(DirectoryPath, SelectionFile), FileMode.Open,
                    FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (input.Length is <= 0 or > 128) return null;
                using var reader = new StreamReader(input, Encoding.ASCII);
                if (!Guid.TryParseExact(reader.ReadToEnd().Trim(), "N", out var id) || id == Guid.Empty) return null;
                Load(id);
                return id;
            }
            catch (Exception error) when (IsInvalidOrUnavailable(error)) { return null; }
        }
    }

    public void Select(Guid id)
    {
        lock (_gate)
        {
            Load(id); // Selection cannot point at an incomplete, missing, or incompatible profile.
            WriteAtomically(Path.Combine(DirectoryPath, SelectionFile), Encoding.ASCII.GetBytes(id.ToString("N")));
        }
    }

    private string PathFor(Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("Choose an existing shot-profile ID.", nameof(id));
        return Path.Combine(DirectoryPath, id.ToString("N") + ".json");
    }

    private static bool IsInvalidOrUnavailable(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or ArgumentException;

    internal static void WriteAtomically(string path, byte[] bytes)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
