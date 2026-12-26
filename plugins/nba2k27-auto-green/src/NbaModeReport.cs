using System.Text.Json;
using System.Text.Json.Serialization;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Never select another profile or change the running mode to inspect its corrections.
internal sealed class NbaModeReport(Func<Nba2K27ShotProfile[]> profiles, string? visionDirectory)
{
    private sealed record Document(Guid ProfileId, VisionSettings Settings);
    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
    private readonly Dictionary<Guid, (DateTime Stamp, VisionSettings Settings)> _saved = [];

    private VisionSettings? Read(Guid id)
    {
        if (visionDirectory is null) return null;
        var file = new FileInfo(Path.Combine(visionDirectory, id.ToString("N") + ".json"));
        if (!file.Exists || file.Length is <= 0 or > 1048576 || file.LinkTarget is not null) return null;
        if (_saved.TryGetValue(id, out var entry) && entry.Stamp == file.LastWriteTimeUtc) return entry.Settings;
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var document = JsonSerializer.Deserialize<Document>(stream, Format);
        if (document?.ProfileId != id || document.Settings is null) return null;
        _saved[id] = (file.LastWriteTimeUtc, document.Settings);
        return document.Settings;
    }

    internal object[] Describe(Nba2K27ShotProfile selected, VisionSettings current, Nba2K27GameSettings? shared)
    {
        var rows = new List<object>();
        foreach (var profile in profiles().Where(p => p.Id != selected.Id).Prepend(selected))
        {
            try
            {
                var settings = profile.Id == selected.Id ? current : Read(profile.Id);
                if (settings is null) continue;
                var meter = profile.ResolveMeter(settings);
                // Only clean releases contribute to the shared shot ledger.
                var clean = meter.VariedStroke ? meter with { HumanizationEnabled = false } : meter;
                var group = clean.ShotGroupKey(profile, settings);
                var modes = Nba2K27GameModes.All.Select(mode =>
                {
                    var config = meter with { GameMode = mode.Id };
                    string key = config.Key(profile, settings);
                    double? correction = settings.FeedbackTimingCorrections?.TryGetValue(key, out var timing) == true ? timing : null;
                    double tempo = settings.FeedbackTempoCorrection(key, true) + (config.Baseline?.TempoMs ?? 0);
                    var preset = config.TimingPresets?.GetValueOrDefault(key);
                    double? measured = shared?.ModeShotTimings?.GetValueOrDefault(mode.Id)?.TryGetValue(group, out var saved) == true ? saved : null;
                    double? start = profile.InitialCorrectionForMode(config, settings, key, () => shared);
                    return new { mode.Id, correction, tempo, measured, start, baseline = config.Baseline?.TimingMs,
                        copied = config.Baseline?.CopyId is not null,
                        moving = preset?.Moving, minimalGreen = preset?.MinimalGreen, variants = preset?.Variants };
                }).ToArray();
                rows.Add(new { profile.Id, meter.InputMode, meter.VariedStroke, modes });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                // A missing or unreadable capture profile is shown as unavailable, never as calibrated.
                System.Diagnostics.Trace.TraceWarning("Game mode report: {0}", e.Message);
            }
        }
        return rows.ToArray();
    }
}
