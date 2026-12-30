using System.Text.Json;
using AccessRelayStudio.Core;
using static AccessRelayStudio.Core.HistoryFieldType;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Tells Studio how to read the entries NbaFeedbackSession describes. Studio stores them without knowing the game.
/// Raise Version when a table, field or group changes. A field whose meaning changes gets a new name.</summary>
internal static class NbaHistorySchema
{
    private const string NotRecorded = "the build that wrote this row did not record it", NotMeasured = "not measured for this attempt",
        OldFile = "imported, and the old row lacks it", Unclassified = "unclassified";
    private static readonly string[] Early = ["early", "slightlyEarly"], Late = ["late", "slightlyLate"],
        Grades = ["early", "slightlyEarly", "excellent", "slightlyLate", "late"];

    internal static readonly HistorySchema Current = new(1, [Attempts(), Reviews()]);

    private static HistoryTable Attempts() => new("ShotAttempts",
    [
        Field("runId", filter: true, empty: OldFile),
        Field("receiptId", Integer, OldFile),
        Field("sessionGeneration", Integer, NotRecorded),
        Field("shotToken", Integer, NotRecorded),
        Field("captureTicks", Ticks, NotRecorded, unit: "ticks"),
        Field("profileId", filter: true),
        Field("profileName"),
        Field("gameMode", filter: true, empty: Unclassified),
        Field("venue", empty: Unclassified),
        Field("teamSize", Integer, "unclassified, or the mode has no fixed size", unit: "players"),
        Field("configurationKey", filter: true, empty: NotRecorded),
        Field("shotType", filter: true),
        Field("timing", filter: true) with { Values = ["none", .. Grades] },
        Field("effectiveTiming", empty: NotRecorded),
        Field("tempo", filter: true, empty: "no tempo result was read"),
        Field("coverage", filter: true, empty: "the result showed no coverage"),
        Field("distance", empty: "the result showed no distance"),
        Field("outcome", filter: true, empty: NotRecorded) with { Values = ["completed", "cancelled"] },
        Field("cancellationReason", empty: "the attempt was not cancelled"),
        Field("disposition", empty: "a result was read"),
        Field("feedbackEligible", HistoryFieldType.Boolean, NotRecorded, filter: true),
        Field("contested", HistoryFieldType.Boolean, NotRecorded),
        Field("strokeClamped", HistoryFieldType.Boolean),
        Field("usedTimingBackup", HistoryFieldType.Boolean, NotRecorded, filter: true),
        Field("usedCaptureGapTiming", HistoryFieldType.Boolean, NotRecorded),
        Field("backupReason", empty: "backup timing was not used, or its reason was not recorded"),
        Field("movingAtPress", HistoryFieldType.Boolean, NotRecorded, filter: true),
        Field("streamCanAdapt", HistoryFieldType.Boolean, NotRecorded) with { From = ["streamTelemetry.canAdapt"] },
        Field("streamDelayChanging", HistoryFieldType.Boolean, NotRecorded),
        Ms("streamDelayAdjustmentMs", NotRecorded),
        Ms("pingMs", NotMeasured) with { From = ["streamTelemetry.latest.pingMs", "streamTelemetry.direct.rttMs"] },
        Field("pingSource", empty: NotMeasured) with { From = ["streamTelemetry.latest.source", "streamTelemetry.direct.rttSource"] },
        Ms("streamJitterMs", NotMeasured) with { From = ["streamTelemetry.direct.jitterMs"] },
        Ms("streamDecodeMs", NotMeasured) with { From = ["streamTelemetry.direct.decodeMs"] },
        Ms("actionCorrectionMs", NotRecorded),
        Ms("actionTempoCorrectionMs", NotRecorded),
        Ms("previousCorrectionMs", NotRecorded),
        Ms("nextCorrectionMs", NotRecorded),
        Ms("previousTempoCorrectionMs", NotRecorded),
        Ms("nextTempoCorrectionMs", NotRecorded),
        Ms("sessionOffsetMs", NotRecorded),
        Ms("strokeDurationMs", NotRecorded),
        Ms("actualReleaseFromPressMs", NotMeasured),
        Ms("forecastTargetFromPressMs", NotMeasured),
        Field("fillSpeedPxPerMs", Real, NotMeasured, unit: "px/ms"),
        Field("fillSpeedSource", empty: NotMeasured),
        Field("adjustmentMethod", empty: "timing was not adjusted"),
        Field("message"),
    ])
    {
        Role = HistoryRole.Attempt, Discard = ["rawText"],
        Summary = ["profileId", "profileName", "gameMode", "runId", "sessionGeneration", "receiptId", "shotType", "timing", "tempo",
            "coverage", "actionCorrectionMs", "cancellationReason", "disposition", "feedbackEligible", "message"],
        Segments = new Dictionary<string, HistoryRule>
        {
            // A result was read for a shot that was released.
            ["graded"] = All(In("timing", Grades), In("cancellationReason", null, ""), In("disposition", null, "")),
            // An Excellent release with any other reported tempo is not a green.
            ["green"] = All(Segment("graded"), Is("timing", "excellent"), In("tempo", null, "", "none", "excellent")),
            ["early"] = All(Segment("graded"), In("timing", Early)),
            ["late"] = All(Segment("graded"), In("timing", Late)),
            // Fit to tune from. A value an old row lacks does not exclude it, except for feedbackEligible.
            ["clean"] = All(Segment("graded"), Is("feedbackEligible", true),
                Not("contested", true), Not("strokeClamped", true), Not("usedTimingBackup", true), Not("usedCaptureGapTiming", true),
                Not("streamDelayChanging", true), Not("streamCanAdapt", false), In("coverage", null, "", "Open", "Wide Open"),
                new() { Any = [Not("shotType", "rhythm"), In("tempo", "none", "excellent", "fast", "slow", "slightlyFast", "slightlySlow")] }),
        },
    };

    /// <summary>A review repeats the evidence of an attempt under the same run and receipt. It is a row of its own and never counts as a shot.
    /// Studio adds attemptId from the run and receipt, so it is in the summary and not among the fields.</summary>
    private static HistoryTable Reviews() => new("ShotReviews",
    [
        Field("profileId", filter: true),
        Field("gameMode", filter: true, empty: Unclassified),
        Ms("previousCorrectionMs", NotRecorded),
        Ms("nextCorrectionMs", NotRecorded),
        Field("adjustmentMethod", empty: "timing was held"),
        Field("message"),
    ])
    {
        Role = HistoryRole.Review, Marker = "manualReview", Discard = ["rawText"],
        Summary = ["attemptId", "previousCorrectionMs", "nextCorrectionMs", "message"],
    };

    private static HistoryField Field(string name, HistoryFieldType type = Text, string? empty = null, bool filter = false, string? unit = null) =>
        new(name, type, [name]) { Empty = empty, Filter = filter, Unit = unit };
    private static HistoryField Ms(string name, string empty) => Field(name, Real, empty, unit: "ms");
    private static HistoryRule All(params HistoryRule[] rules) => new() { All = rules };
    private static HistoryRule Segment(string name) => new() { Segment = name };
    private static HistoryRule In(string field, params string?[] values) => Rule(field, "in", values);
    private static HistoryRule Is(string field, object value) => Rule(field, "eq", value);
    /// <summary>Also true when the row has no value.</summary>
    private static HistoryRule Not(string field, object value) => Rule(field, "ne", value);
    private static HistoryRule Rule(string field, string op, object value) =>
        new() { Field = field, Op = op, Value = JsonSerializer.SerializeToElement(value) };
}
