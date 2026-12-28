using System.Text.Json;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>
/// The usual fill speed of one jump shot's meter, measured from the player's own recent rises.
/// A short rise shows where the fill is much better than how fast it moves, so an early forecast
/// leans on this speed only as far as those rises agree with each other.
/// </summary>
internal sealed class NbaFillPace
{
    internal const int Capacity = 12, Required = 5;
    // The forecast's curve is an approximation, so never claim to know the speed better than this.
    private const double MinimumSpread = .015;
    private const int MaximumBytes = 4096;
    // Fill per ms in rim units, and its relative spread from one rise to the next.
    internal readonly record struct Learned(double Rate, double Spread);
    private sealed record Document(string Key, double[] Rates);

    private readonly object _gate = new();
    private readonly List<double> _rates = [];
    private string? _path, _key;
    private bool _changed;
    private Learned? _current;

    internal Learned? Current { get { lock (_gate) return _current; } }
    internal int Count { get { lock (_gate) return _rates.Count; } }

    private static bool Valid(double rate) => double.IsFinite(rate) && rate is >= .0005 and <= .01;

    internal void Observe(double rate)
    {
        if (!Valid(rate)) return;
        lock (_gate)
        {
            if (_rates.Count == Capacity) _rates.RemoveAt(0);
            _rates.Add(rate);
            _changed = true;
            Refresh();
        }
    }

    // The key names the jump shot and meter. Any other setup starts over.
    internal void Open(string? directory, Guid profile, string key)
    {
        string? path = directory is null ? null : Path.Combine(directory, "MeterTiming", $"{profile:N}.fill-pace.json");
        lock (_gate)
        {
            if (_key == key && _path == path) return;
            Write();
            (_path, _key, _changed) = (path, key, false);
            _rates.Clear();
            _rates.AddRange(Read());
            Refresh();
        }
    }

    internal void Save() { lock (_gate) Write(); }

    private void Refresh()
    {
        _current = null;
        if (_rates.Count < Required) return;
        var sorted = _rates.Order().ToArray();
        double usual = .5 * (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]);
        double spread = Math.Sqrt(sorted.Sum(r => (r / usual - 1) * (r / usual - 1)) / (sorted.Length - 1));
        // The newest rise is the first sign that the jump shot or meter changed.
        double newest = Math.Abs(_rates[^1] / usual - 1);
        _current = new(usual, Math.Max(MinimumSpread, Math.Max(spread, newest)));
    }

    private double[] Read()
    {
        try
        {
            if (_path is null || !File.Exists(_path)) return [];
            using var input = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is <= 0 or > MaximumBytes) return [];
            return JsonSerializer.Deserialize<Document>(input, JsonSerializerOptions.Web) is { Rates: { Length: <= Capacity } rates } saved &&
                saved.Key == _key && rates.All(Valid) ? rates : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private void Write()
    {
        if (!_changed || _path is null || _key is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            Nba2K27ShotProfileStore.WriteAtomically(_path, JsonSerializer.SerializeToUtf8Bytes(new Document(_key, [.. _rates]), JsonSerializerOptions.Web));
            _changed = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* The speed in memory remains usable. */ }
    }
}
