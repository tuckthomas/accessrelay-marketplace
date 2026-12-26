using System.Text.Json;
using AccessRelayStudio.Packs.Nba2K27;

// Consume an exported Diagnostics test plan and run the actual detector twice.
// All replay output goes to the simulated controller in MeterDiagnosticChecks.
internal static class RecordingComparison
{
    internal static void Run(string recording, string plan, string destination)
    {
        using var settings = JsonDocument.Parse(File.ReadAllBytes(plan));
        var input = settings.RootElement;
        var json = NbaMeterSettings.Json;
        Directory.CreateDirectory(destination);
        var baseline = RunOne("current", "correction", "confidence");
        var candidate = RunOne("candidate", "offset", "threshold");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(recording, "diagnostic.json")));
        var labels = input.GetProperty("results").EnumerateArray().ToDictionary(
            row => row.GetProperty("clip").GetString()!, row => row.TryGetProperty("expected", out var x) ? x.GetString() : null);
        var clips = new List<object>();
        foreach (var shot in manifest.RootElement.GetProperty("clips").EnumerateArray())
        {
            string name = $"shot-{shot.GetProperty("number").GetInt32():D5}";
            if (!labels.TryGetValue(name, out var label)) continue;
            using var data = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(recording, name + ".json")));
            long press = shot.GetProperty("pressTicks").GetInt64();
            var frames = data.RootElement.GetProperty("frames").EnumerateArray()
                .Select(f => f.GetProperty("captureTicks").GetInt64()).Where(t => t >= press).ToHashSet();
            double frequency = data.RootElement.GetProperty("stopwatchFrequency").GetDouble();
            object Summary((long Ticks,double Remaining)[] rows)
            {
                var matches = rows.Where(x => frames.Contains(x.Ticks)).ToArray();
                bool hit = matches.Length > 0;
                return new { forecasts = matches.Length,
                    targetFromPressMs = hit ? (matches[0].Ticks - press) * 1000 / frequency + matches[0].Remaining : (double?)null,
                    result = label switch { "yes" => hit ? "Hit" : "Miss", "no" => hit ? "False positive" : "Clear", _ => "Unlabeled" } };
            }
            clips.Add(new { name, label, current = Summary(baseline), candidate = Summary(candidate) });
        }
        if (clips.Count == 0) throw new InvalidDataException("No chosen clips in this recording.");
        File.WriteAllText(Path.Combine(destination, "comparison.json"), JsonSerializer.Serialize(clips, json));
        Console.WriteLine($"SUCCESS compared {clips.Count} diagnostic clips.");
        (long, double)[] RunOne(string name, string timing, string threshold)
        {
            var path = Path.Combine(destination, name + ".json");
            MeterDiagnosticChecks.Inspect(recording, path, effectiveCorrection: input.GetProperty(timing).GetDouble(),
                minimumConfidence: input.GetProperty(threshold).GetDouble());
            using var data = JsonDocument.Parse(File.ReadAllBytes(path));
            return data.RootElement.GetProperty("rows").EnumerateArray()
                .Where(row => row.GetProperty("accepted").ValueKind == JsonValueKind.True &&
                    row.GetProperty("signal").TryGetProperty("timeToTargetMs",out var t) && t.ValueKind == JsonValueKind.Number)
                .Select(row => (row.GetProperty("ticks").GetInt64(),row.GetProperty("signal").GetProperty("timeToTargetMs").GetDouble()))
                .ToArray();
        }
    }
}
