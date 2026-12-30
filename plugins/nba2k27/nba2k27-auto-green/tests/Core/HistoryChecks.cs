using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

/// <summary>What Studio saves for a shot, for a review of it, and for every way a timing change can end.</summary>
internal static class HistoryChecks
{
    private static int _runs;
    // The options Studio writes an entry with. A rule has only one of its values, and JSON has no form for a missing JsonElement.
    private static readonly JsonSerializerOptions Studio = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false), new MissingValue() }
    };
    // Added to every row by Studio, so an add-on may not declare them.
    private static readonly string[] Reserved = ["id", "sequence", "timestampUtc", "ticks", "clockId", "sessionId", "payloadVersion", "streamJoin", "streamInterval"];

    private enum Ends { Saved, SaveFailed, Rejected }

    /// <summary>Plays Studio's part in HandleOcrFeedback, including how it words a change that was refused or not saved.</summary>
    private sealed class Game
    {
        private readonly NbaMeterEvidence _evidence = new();
        private readonly NbaFeedbackSession _policy;
        private VisionSettings _settings;
        private FeedbackContext? _last;
        // Receipts start again in every run, so each game needs its own.
        private readonly string _run = $"{++_runs:x32}";
        private long _clock = Stopwatch.Frequency;
        private int _id;
        internal double Timing, Tempo;

        internal Game(NbaMeterSettings meter)
        {
            _settings = VisionSettings.Default with { TempoCorrectionMs = 0, PluginAssistance = meter.Export() };
            _policy = new(_settings, _evidence);
        }

        internal JsonElement Shot(string timing, string tempo = "none", Ends ends = Ends.Saved, bool cancelled = false)
        {
            long ms = Stopwatch.Frequency / 1000;
            _clock += 2 * Stopwatch.Frequency;
            int id = ++_id;
            var receipt = new VisionActionReceipt(id, 1, id, _clock, _clock + 46 * ms, _clock + 65 * ms, 54, .85, "key", _run)
            {
                EligibleForFeedback = true, ActualStartedTimestamp = _clock, ActualAnchorTimestamp = _clock + 46 * ms,
                TriggerSample = new(_clock - 500 * ms, 0, 0, 0, 0), CorrectionMs = Timing, TempoCorrectionMs = Tempo,
                Outcome = cancelled ? VisionActionOutcome.Cancelled : VisionActionOutcome.Completed,
                CancellationReason = cancelled ? "Trigger released" : null, StreamTelemetry = new("stable", "", true, 0, null, 3)
            };
            if (timing != "excellent")
                _evidence.Publish(new(1, id, receipt.AnchorTimestamp, _clock - 90 * ms, timing == "late" ? "reversed" : "short", timing == "late" ? 0 : 11, 11, 18, 25));
            var banner = cancelled ? null : new ShotFeedbackAnalysis.ParsedBanner("rhythm", timing, tempo, "PRIVATE SCREEN TEXT", null, "25'0");
            _last = Context(receipt, banner, _clock + Stopwatch.Frequency);
            return Record(_policy.Evaluate(_last), ends);
        }

        internal JsonElement Review(Ends ends = Ends.Saved)
        {
            var shot = _last!;
            var again = Context(shot.Receipt with { CorrectionMs = Timing, TempoCorrectionMs = Tempo }, shot.Result, shot.CaptureTicks);
            return Record(_policy.ReviewLast(again)!, ends);
        }

        private FeedbackContext Context(VisionActionReceipt receipt, object? result, long captured) =>
            new(receipt, result, captured, 1, null, _settings with { TempoCorrectionMs = Tempo }, Timing, true, true, Guid.Empty, "Example guard");

        private JsonElement Record(FeedbackDecision plan, Ends ends)
        {
            string status = plan.Message;
            if (plan.ProposedCorrectionMs.HasValue || plan.ProposedTempoCorrectionMs.HasValue)
            {
                if (ends == Ends.Rejected) status = "Timing update was not applied because the result or controller session changed.";
                else
                {
                    Timing = plan.ProposedCorrectionMs ?? Timing;
                    Tempo = plan.ProposedTempoCorrectionMs ?? Tempo;
                    if (ends == Ends.SaveFailed) status += " Applied for this session. Saving the correction failed. The disk is full.";
                    else if (plan.ProposedCorrectionMs is { } saved) _settings = _settings.WithFeedbackCorrection("key", saved);
                }
            }
            var entry = JsonSerializer.SerializeToElement(plan.Describe(Timing, status), Studio);
            Check(Number(entry, "nextCorrectionMs") == Timing && Number(entry, "nextTempoCorrectionMs") == Tempo,
                $"A change that ended as {ends} was recorded as {Number(entry, "nextCorrectionMs")} and {Number(entry, "nextTempoCorrectionMs")} ms, but {Timing} and {Tempo} ms are in use.");
            return entry;
        }
    }

    internal static void Run(bool print = false)
    {
        var schema = new Nba2K27VisionPlugin(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))) is IHistoryPlugin plugin
            ? plugin.History : throw new Exception("Auto-Green declares no history.");
        var entries = Examples();
        Declared(schema);
        Mapped(schema, entries);
        if (print) Console.WriteLine(JsonSerializer.Serialize(new { schema, entries }, Studio));
        else Console.WriteLine($"SUCCESS history version {schema.Version}, {entries.Count} saved examples, reviews and unsaved timing.");
    }

    // Every entry below comes from the add-on's own feedback session.
    private static Dictionary<string, JsonElement> Examples()
    {
        var meter = new NbaMeterSettings { ConsecutiveMissesRequired = 2, GameMode = "theater" };
        var entries = new Dictionary<string, JsonElement>();

        var game = new Game(meter);
        var held = entries["held"] = game.Shot("late");
        Ended(held, null, proposed: null, proposedTempo: null);
        var saved = entries["saved"] = game.Shot("late");
        Ended(saved, "persisted", game.Timing, null);
        Check(game.Timing < 0 && Number(saved, "previousCorrectionMs") == 0, "Two late shots did not move the timing.");

        // The review corrects the same shot from the value now in use. It is not another shot.
        entries["reviewed"] = game.Shot("early");
        double before = game.Timing;
        var review = entries["review"] = game.Review();
        Ended(review, "persisted", game.Timing, null);
        Check(game.Timing != before && Number(review, "previousCorrectionMs") == before, "The review did not start from the timing in use.");
        foreach (string name in new[] { "runId", "receiptId" })
            Check(JsonElement.DeepEquals(review.GetProperty(name), entries["reviewed"].GetProperty(name)), $"The review lost its attempt's {name}.");
        Check(entries.Where(e => e.Key != "review").All(e => !e.Value.GetProperty("manualReview").GetBoolean()) && review.GetProperty("manualReview").GetBoolean(),
            "A review and an attempt could not be told apart.");
        Check(!review.GetProperty("feedbackEligible").GetBoolean(), "A review counted as tuning evidence.");

        // Nothing changed, but the proposal is still on record.
        game = new(meter);
        game.Shot("late", "slow");
        var rejected = entries["rejected"] = game.Shot("late", "slow", Ends.Rejected);
        Ended(rejected, "rejected", Number(rejected, "proposedCorrectionMs"), Number(rejected, "proposedTempoCorrectionMs"));
        Check(game is { Timing: 0, Tempo: 0 } && Number(rejected, "proposedCorrectionMs") < 0 && Number(rejected, "proposedTempoCorrectionMs") is not (null or 0),
            "A refused proposal was applied or lost.");

        // Both values are in use and will be gone after a restart. The next good shot saves them without changing them.
        game = new(meter);
        game.Shot("late", "slow");
        var failed = entries["saveFailed"] = game.Shot("late", "slow", Ends.SaveFailed);
        Ended(failed, "saveFailed", game.Timing, game.Tempo);
        Check(game.Timing < 0 && game.Tempo != 0 && failed.GetProperty("adjustedTempo").GetBoolean(), "A change in use was recorded as not applied.");
        var retried = entries["savedLater"] = game.Shot("excellent", "excellent");
        Ended(retried, "persisted", game.Timing, null);
        Check(Number(retried, "previousCorrectionMs") == game.Timing && !retried.GetProperty("adjusted").GetBoolean(), "Saving a value again counted as a change.");

        var cancelled = entries["cancelled"] = game.Shot("early", cancelled: true);
        Ended(cancelled, null, null, null);

        // Ten greens, then ten misses at another timing. The earlier timing comes back and the row says why.
        game = new(new NbaMeterSettings { ConsecutiveMissesRequired = 100, GameMode = "theater", Policy = new() { Rollback = true } }) { Timing = 2 };
        for (int i = 0; i < 10; i++) game.Shot("excellent", "excellent");
        game.Timing = 7;
        for (int i = 0; i < 9; i++) Check(Text(game.Shot("late"), "adjustmentMethod") != "rollback", "Rolled back too early.");
        var rollback = entries["rollback"] = game.Shot("late");
        Ended(rollback, "persisted", 2, 0);
        Check(Text(rollback, "adjustmentMethod") == "rollback" && game.Timing == 2, "A rollback was recorded as if nothing had adjusted the timing.");
        return entries;
    }

    private static void Ended(JsonElement entry, string? outcome, double? proposed, double? proposedTempo) =>
        Check(Text(entry, "saveOutcome") == outcome && Number(entry, "proposedCorrectionMs") == proposed && Number(entry, "proposedTempoCorrectionMs") == proposedTempo,
            $"Expected {outcome ?? "no change"} for {proposed} and {proposedTempo} ms, got {Text(entry, "saveOutcome") ?? "no change"} for {Number(entry, "proposedCorrectionMs")} and {Number(entry, "proposedTempoCorrectionMs")} ms.");

    private static void Declared(HistorySchema schema)
    {
        Check(schema.Version > 0 && schema.Tables.Select(t => t.Name).Distinct().Count() == schema.Tables.Count, "Studio would refuse this history.");
        Check(schema.Tables.Count(t => t.Role == HistoryRole.Attempt) == 1 && schema.Tables.Single(t => t.Role == HistoryRole.Review).Marker == "manualReview",
            "Studio could not tell attempts and reviews apart.");
        foreach (var table in schema.Tables)
        {
            var names = table.Fields.Select(f => f.Name).ToArray();
            string[] fromStudio = table.Role == HistoryRole.Review ? ["attemptId"] : [];
            Check(names.Distinct().Count() == names.Length && !names.Intersect([.. Reserved, .. fromStudio]).Any(), $"{table.Name} repeats a field or uses one of Studio's names.");
            Check(table.Discard.Contains("rawText") && !table.Fields.Any(f => f.From.Any(path => table.Discard.Contains(path.Split('.')[0]))), $"{table.Name} would keep screen text.");
            Check(!table.Summary.Except([.. names, .. fromStudio]).Any(), $"{table.Name} summarizes an unknown field.");
            void Known(HistoryRule rule)
            {
                Check(new object?[] { rule.All, rule.Any, rule.Segment, rule.Field }.Count(part => part is not null) == 1
                    && (rule.Field is null || (names.Contains(rule.Field) && rule.Op is "eq" or "ne" or "in"))
                    && (rule.Segment is null || table.Segments.ContainsKey(rule.Segment)), $"{table.Name} has a group with an unknown field.");
                foreach (var part in rule.All ?? rule.Any ?? []) Known(part);
            }
            foreach (var rule in table.Segments.Values) Known(rule);
        }
    }

    // A renamed value in the entry must fail here, and not become an empty column.
    private static void Mapped(HistorySchema schema, Dictionary<string, JsonElement> entries)
    {
        foreach (var (name, entry) in entries)
        {
            var table = schema.Tables.Single(t => t.Role == (name == "review" ? HistoryRole.Review : HistoryRole.Attempt));
            foreach (var field in table.Fields)
                Check(field.From.All(path => entry.TryGetProperty(path.Split('.')[0], out _)), $"{table.Name}.{field.Name} reads a value the {name} entry does not have.");
            Check(entry.EnumerateObject().All(p => table.Discard.Contains(p.Name) || !p.Value.GetRawText().Contains("PRIVATE", StringComparison.Ordinal)),
                $"The {name} entry repeats screen text outside the discarded value.");
        }
    }

    private static double? Number(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.Null ? null : value.GetDouble() : throw new Exception($"The entry has no {name}.");
    private static string? Text(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) ? value.GetString() : throw new Exception($"The entry has no {name}.");
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private sealed class MissingValue : JsonConverter<JsonElement>
    {
        public override JsonElement Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => JsonElement.ParseValue(ref reader);
        public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options)
        {
            if (value.ValueKind == JsonValueKind.Undefined) writer.WriteNullValue(); else value.WriteTo(writer);
        }
    }
}
