using System.Text.Json;

namespace AccessRelayStudio.Packs.Nba2K27;

// A sample is a tracked, settled landing after a completed move. Unknown outcomes are excluded.
// This only breaks close ties among already eligible candidates.
internal sealed class MovePerformance
{
    internal sealed record Score(int Samples, int Open, double TotalGainFt);
    private readonly Dictionary<string, Score> _scores = new();
    private readonly string? _file;
    private bool _dirty;
    internal const int MinimumSamples = 12;

    internal MovePerformance(string? file = null)
    {
        _file = file;
        if (file == null || !File.Exists(file)) return;
        try
        {
            foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, Score>>(File.ReadAllBytes(file)) ?? [])
                if (value is { Samples: > 0, Open: >= 0 } && value.Open <= value.Samples) _scores[key] = value;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    internal IReadOnlyDictionary<string, Score> Scores => _scores;

    internal void Record(string goal, string file, int hand, bool open, double gain)
    {
        if (!double.IsFinite(gain) || hand is not (-1 or 1)) return;
        string key = $"{goal}/{file}/{hand}";
        var old = _scores.GetValueOrDefault(key) ?? new(0, 0, 0);
        _scores[key] = new(old.Samples + 1, old.Open + (open ? 1 : 0), old.TotalGainFt + gain);
        _dirty = true;
    }

    internal double Bonus(string goal, string file, int hand)
    {
        if (!_scores.TryGetValue($"{goal}/{file}/{hand}", out var score) || score.Samples < MinimumSamples) return 0;
        return Math.Clamp((score.Open + 2.0) / (score.Samples + 4) - .5, 0, .4);
    }

    // Take the snapshot under the session lock. File IO runs on the HUD worker outside it.
    internal Action? Snapshot()
    {
        if (!_dirty || _file == null) return null;
        _dirty = false;
        var snapshot = new Dictionary<string, Score>(_scores);
        return () =>
        {
            try
            {
                File.WriteAllBytes(_file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(snapshot));
                File.Move(_file + ".tmp", _file, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        };
    }
}
