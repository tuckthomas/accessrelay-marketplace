using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// The shared game setting is authoritative. Touch only the copies owned by this
// game, including capture-only setups whose shot profile is no longer selected.
internal sealed class NbaGamertagSync(string profiles, string? vision)
{
    private readonly object _gate = new();
    private (Guid Id, string Tag, DateTime Modified)? _checked;

    internal void Refresh(string tag)
    {
        lock (_gate)
        {
            _checked = null;
            RefreshDirectory(profiles, tag, false);
            if (vision is not null) RefreshDirectory(vision, tag, true);
        }
    }

    // Studio commits the active Vision document after ConfigureLiveAssistance.
    // Its in-memory capture configuration can still contain the preceding name.
    // Check only that file, only when stale, once per file revision.
    internal void CheckActive(Guid id, string tag, VisionSettings settings)
    {
        if (vision is null || id == Guid.Empty ||
            (!Stale(settings.TrainingCapture.PluginConfiguration) && !Stale(settings.PluginAssistance))) return;
        bool Stale(JsonElement? payload) => payload is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty("gamertag", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() != tag;
        lock (_gate)
        {
            string path = Path.Combine(vision, id.ToString("N") + ".json");
            try
            {
                var modified = File.GetLastWriteTimeUtc(path);
                if (_checked == (id, tag, modified) || !File.Exists(path)) return;
                RefreshFile(path, id, tag, true);
                _checked = (id, tag, File.GetLastWriteTimeUtc(path));
            }
            catch (Exception ex) when (Unavailable(ex)) { Report(ex); }
        }
    }

    private static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;
    private static void Report(Exception e) => Trace.TraceWarning("Auto-Green gamertag sync deferred: {0}", e.Message);

    private static void RefreshDirectory(string folder, string tag, bool isVision)
    {
        try
        {
            if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var path in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) || id == Guid.Empty) continue;
                try { RefreshFile(path, id, tag, isVision); }
                catch (Exception ex) when (Unavailable(ex)) { Report(ex); }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { Report(ex); }
    }

    private static void RefreshFile(string path, Guid id, string tag, bool isVision)
    {
        int limit = isVision ? 1024 * 1024 : 64 * 1024;
        var file = new FileInfo(path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length <= 0 || file.Length > limit) return;
        byte[] original = File.ReadAllBytes(path);
        using var document = JsonDocument.Parse(original);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int v) || v != 1) return;
        if (isVision)
        {
            if (!MatchesId(root, "profileId") || !root.TryGetProperty("settings", out var settings) ||
                settings.ValueKind != JsonValueKind.Object || !settings.TryGetProperty("animationProfile", out var animation) ||
                animation.ValueKind != JsonValueKind.String || !animation.GetString()!.StartsWith("nba2k27:", StringComparison.Ordinal)) return;
        }
        else if (!root.TryGetProperty("profile", out var profile) || !MatchesId(profile, "id")) return;

        bool MatchesId(JsonElement owner, string field) => owner.ValueKind == JsonValueKind.Object &&
            owner.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
            value.TryGetGuid(out var actual) && actual == id;

        // Keep numeric precision, unknown fields and all unrelated bytes unchanged.
        var reader = new Utf8JsonReader(original);
        string?[] names = new string?[5];
        int copied = 0;
        using var result = new MemoryStream();
        while (reader.Read())
        {
            int depth = reader.CurrentDepth;
            if (depth >= names.Length) { reader.Skip(); continue; }
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                names[depth] = reader.GetString();
                continue;
            }
            if (reader.TokenType == JsonTokenType.StartArray) { reader.Skip(); continue; }
            if (reader.TokenType != JsonTokenType.String || names[depth] != "gamertag") continue;
            bool owned = isVision
                ? names[1] == "settings" && ((depth == 3 && names[2] == "pluginAssistance") ||
                    (depth == 4 && names[2] == "trainingCapture" && names[3] == "pluginConfiguration"))
                : depth == 2 && names[1] == "profile";
            if (!owned || reader.GetString() == tag) continue;
            result.Write(original.AsSpan(copied, (int)reader.TokenStartIndex - copied));
            result.Write(JsonSerializer.SerializeToUtf8Bytes(tag));
            copied = (int)reader.BytesConsumed;
        }
        if (copied == 0) return;
        result.Write(original.AsSpan(copied));
        if (result.Length > limit) throw new InvalidDataException("Updated profile exceeds its storage limit.");
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original)) throw new IOException("Profile changed during synchronization.");
        Nba2K27ShotProfileStore.WriteAtomically(path, result.ToArray());
    }
}
