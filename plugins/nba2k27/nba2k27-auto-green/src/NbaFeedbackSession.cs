using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Each run has its own HUD search, duplicate detection and adaptive timing history.</summary>
internal sealed class NbaFeedbackSession(VisionSettings settings, NbaMeterEvidence? evidence = null, bool? online = null,
    Nba2K27ShotProfile? profile = null) : IVisionFeedbackSession
{
    private readonly string? _fingerprint = profile?.ConfigurationFingerprint;
    private readonly ShotFeedbackBannerSequence _sequence = new();
    private readonly NbaTuningGuard _guard = new();
    private readonly ShotFeedbackLearningGate _feedbackLearning = new();
    private readonly History _history = new();
    private bool? _coverageLayout;
    private NbaMeterSettings _preferences = NbaMeterSettings.Read(settings);
    private long _tuningChangedAt;
    private int _misses;
    private int _sessionMissDirection;
    private long _sessionMissGeneration;
    private string? _sessionMissKey;
    // The timing the last graded shot actually used, with its own finish. A
    // later move must not change what a review of that shot starts from.
    private (long Id, string RunId, double Timing, NbaMeterFinish? Finish, NbaShotVariation Variation, NbaBackupReason? Backup)? _lastShot;
    private sealed record TimingStatus(double CorrectionMs, string? PendingDirection, int PendingCount, int RequiredCount,
        int ConsecutiveMisses, string? MissDirection);
    private sealed class History
    {
        internal readonly NbaLiveTiming Distance = new(false), Coverage = new(true);
        internal readonly NbaLiveTiming MatchDistance = new(false), Unlabeled = new(false);
        internal NbaLiveTiming? Track;
        internal int Direction, TempoDirection, Excellent, VerifiedTops, BaselineFinishes;
        private long _lastEvidence, _generation;
        private string? _key, _run;
        private Guid? _profile;
        private double _streamAdjustment;
        private bool _unclear;
        internal void Reset(NbaLiveTiming? track)
        {
            Direction = TempoDirection = Excellent = VerifiedTops = BaselineFinishes = 0;
            _lastEvidence = 0; _unclear = false;
            Track = track;
            track?.Restart();
        }
        internal void Prepare(FeedbackContext context)
        {
            var receipt = context.Receipt;
            if (_generation != receipt.SessionGeneration || _key != receipt.ConfigurationKey ||
                _run != receipt.RunId || _profile != context.ProfileId)
            {
                Reset(Track);
                _generation = receipt.SessionGeneration;
                _key = receipt.ConfigurationKey;
                _run = receipt.RunId;
                _profile = context.ProfileId;
            }
            double adjustment = receipt.DecoderRecoveryMs - receipt.StreamDelayAdjustmentMs;
            if (_lastEvidence != 0 && (context.CaptureTicks <= _lastEvidence ||
                Math.Abs(_streamAdjustment - adjustment) >= 1))
                Reset(Track);
            if (_lastEvidence == 0) _streamAdjustment = adjustment;
        }

        // One ambiguous observation is not counterevidence. Never combine
        // it with a stale result, another layout or an opposed direction.
        internal void Unclear()
        {
            BaselineFinishes = VerifiedTops = 0;
            Track?.StopAcceleration();
            if (_unclear || _lastEvidence == 0) Reset(Track);
            else _unclear = true;
            TempoDirection = 0;
        }
        internal void Confirm(long ticks, bool verifiedTop, bool settledNearRim)
        {
            _lastEvidence = ticks;
            _unclear = false;
            VerifiedTops = verifiedTop ? VerifiedTops + 1 : 0;
            BaselineFinishes = verifiedTop || settledNearRim ? BaselineFinishes + 1 : 0;
        }

        internal TimingStatus Snapshot(long generation, double correction, int required)
        {
            // A defensive possession can take much longer than the shot itself.
            // Only a change of context or contrary evidence breaks the pair.
            bool active = generation == _generation && _lastEvidence != 0 &&
                (Track?.ExpectedCorrection is null || Track.ExpectedCorrection == correction);
            int pending = active && Math.Abs(Direction) < required ? Direction : 0;
            int run = active ? Direction : 0;
            static string? Grade(int value) => value == 0 ? null : value > 0 ? "early" : "late";
            return new(correction, Grade(pending), Math.Abs(pending), required, Math.Abs(run), Grade(run));
        }
    }
    private VisionCrop _primary = ShotFeedbackAnalysis.BuildBannerSearchCrop(settings.TrainingCapture.FeedbackRegion);

    public bool Enabled { get; } = settings.PluginAssistance.HasValue;
    public void FeedbackTuningChanged(VisionSettings updated)
    {
        var previous = _preferences;
        _preferences = NbaMeterSettings.Read(updated);
        if (evidence is not null) evidence.Timing.PoseOptions = _preferences.PoseOptions;
        // Pose settings change the next observation, never the release correction.
        if (previous.AutoOcrTiming == _preferences.AutoOcrTiming &&
            previous.ConsecutiveMissesRequired == _preferences.ConsecutiveMissesRequired) return;
        _tuningChangedAt = Stopwatch.GetTimestamp();
        _history.Reset(null);
        _sessionMissDirection = 0;
        evidence?.ClearPendingGrades();
    }
    public TimeSpan ReadWindow => TimeSpan.FromSeconds(3);
    internal static string CancellationMessage(string? reason)
    {
        string detail = reason?.Trim() ?? "";
        if (detail.Length == 0) return "Attempt cancelled. Feedback is diagnostic only.";
        string end = detail[^1] is '.' or '!' or '?' ? "" : ".";
        return $"Attempt cancelled: {detail}{end} Feedback is diagnostic only.";
    }

    public VisionCrop SearchRegion(TimeSpan? elapsed)
    {
        if (elapsed is null || elapsed == TimeSpan.Zero) _misses = 0;
        return elapsed?.TotalMilliseconds > 1200 && _misses >= 5 && _misses % 2 == 1
            ? ShotFeedbackAnalysis.SelectSearchCrop(2 + (_misses / 2) % 4, _primary) : _primary;
    }

    public FeedbackObservation Observe(VisionCrop crop, VisionTextRegion[] regions, long captureTicks, long lastClearTicks)
    {
        var banner = ShotFeedbackAnalysis.ParseFeedback(regions);
        if (lastClearTicks < captureTicks) _sequence.ConfirmClear(lastClearTicks);
        var fresh = _sequence.Observe(captureTicks, banner, ShotFeedbackAnalysis.HasHeading(regions), crop == _primary);
        var heading = banner is null ? null : regions.FirstOrDefault(r => r.Confidence >= .8 && ShotFeedbackAnalysis.HasHeading([r]));
        if (banner is null) _misses++; else _misses = 0;
        if (banner?.BannerBounds is { } box && crop != _primary)
            _primary = ShotFeedbackAnalysis.BuildBannerSearchCrop(ShotFeedbackAnalysis.ProjectCrop(crop, box));
        return new(fresh?.StartedAt ?? 0, fresh?.Banner, heading);
    }

    public StrokeFeedbackVerdict? EvaluateCapturedStroke(object result)
    {
        if (result is not ShotFeedbackAnalysis.ParsedBanner banner) return null;
        if (banner.ShotType == "timing") return new(false, "Button shot — use the right stick");
        return banner.Tempo switch
        {
            "excellent" => new(true, "Excellent Tempo"),
            "slightlyFast" => new(false, "Slightly Fast"),
            "fast" => new(false, "Too Fast"),
            "slightlySlow" => new(false, "Slightly Slow"),
            "slow" => new(false, "Too Slow"),
            _ => new(false, "Tempo not read"),
        };
    }

    public FeedbackDecision Evaluate(FeedbackContext context) => Evaluate(context, review: false);

    // Contract 19. The player asked to correct the timing from the last shot.
    public FeedbackDecision? ReviewLast(FeedbackContext context) => Evaluate(context, review: true);

    private FeedbackDecision Evaluate(FeedbackContext context, bool review)
    {
        var latestReceipt = context.Receipt;
        var result = context.Result as ShotFeedbackAnalysis.ParsedBanner;
        var read = new OcrFeedbackRead(latestReceipt.Id, latestReceipt.RunId, result?.ShotType ?? "unrecognized",
            result?.Timing ?? "none", result?.Tempo ?? "none", result?.RawText ?? "", context.CaptureTicks,
            context.ProcessingMs, result?.Distance, result?.Coverage, context.Disposition);
        var currentTiming = context.CurrentCorrectionMs;
        var active = context.Settings;
        double savedTiming = active.FeedbackCorrection(latestReceipt.ConfigurationKey, true);
        bool rhythmMode = active.PluginAssistance is { } modeJson
            && (!modeJson.TryGetProperty("inputMode", out var modeProp) || modeProp.GetString() == "rhythm");
        var opening = evidence?.Timing.Find(latestReceipt.SessionGeneration, latestReceipt.ShotToken);
        bool moving = rhythmMode && (opening?.Moving ?? NbaShotTiming.Moving(latestReceipt.TriggerSample));
        bool coverage = read.Coverage is not null || read.RawText.Contains("COVERAGE", StringComparison.Ordinal);
        bool distance = read.Distance is not null || read.RawText.Contains("DISTANCE", StringComparison.Ordinal);
        if (context.Current && context.AssignedTrigger && result is not null && read.Disposition is null && (coverage || distance))
        {
            // The HUD layout is observable even when a cancelled stroke cannot train timing.
            if (online != false) evidence?.Timing.ObserveLayout(latestReceipt, coverage);
            if (_coverageLayout is { } previous && previous != coverage)
            {
                _history.Reset(null);
                _sessionMissDirection = 0;
            }
            _coverageLayout = coverage;
        }
        var history = _history;
        var finish = evidence?.Match(latestReceipt);
        var reviewed = _lastShot is { } prior && prior.Id == latestReceipt.Id && prior.RunId == latestReceipt.RunId ? _lastShot : null;
        if (review) finish = reviewed?.Finish;
        NbaBackupReason? backupReason = latestReceipt.UsedTimingBackup && latestReceipt.Outcome == VisionActionOutcome.Completed
            ? latestReceipt.UsedCaptureGapTiming ? NbaBackupReason.CaptureGap
                : reviewed?.Backup ?? evidence?.BackupReason(latestReceipt) ?? NbaBackupReason.Unavailable
            : null;
        NbaLiveTiming.FillAdjustment? calculation = null;
        NbaLiveTiming.Evidence observations = default;
        string? adjustmentMethod = null;
        string? heldNotice = null;
        NbaReleaseEstimate? response = null;
        double? confirmedMagnitude = null;
        string? bracketDecision = null;
        var effectiveTiming = read.Timing;
        var current = context.Current;
        var assignedTrigger = context.AssignedTrigger;
        var meterSettings = profile?.ResolveMeter(active) ?? NbaMeterSettings.Read(active);
        // Studio supplies the current correction during review. Recomputing the
        // original release shift from it would count any adjustment as jitter.
        var variation = review && reviewed is { } original ? original.Variation :
            NbaShotVariation.From(context, meterSettings, evidence);
        if (!review && latestReceipt.Outcome == VisionActionOutcome.Completed)
            _lastShot = (latestReceipt.Id, latestReceipt.RunId, latestReceipt.CorrectionMs, finish, variation, backupReason);
        string? activeModeId = Nba2K27GameModes.Normalize(meterSettings.GameMode);
        var policy = meterSettings.Policy;
        _guard.Start(latestReceipt.SessionGeneration, latestReceipt.ConfigurationKey);
        bool autoAdjust = active.PluginAssistance.HasValue && meterSettings.AutoOcrTiming && !policy.Locked;
        int required = meterSettings.ConsecutiveMissesRequired;
        double? expectedPreAnchorMs = latestReceipt.AnchorTimestamp >= latestReceipt.StartedTimestamp && latestReceipt.AnchorTimestamp > 0
            ? Stopwatch.GetElapsedTime(latestReceipt.StartedTimestamp, latestReceipt.AnchorTimestamp).TotalMilliseconds : null;
        double? actualPreAnchorMs = latestReceipt.ActualStartedTimestamp > 0 && latestReceipt.ActualAnchorTimestamp >= latestReceipt.ActualStartedTimestamp
            ? Stopwatch.GetElapsedTime(latestReceipt.ActualStartedTimestamp, latestReceipt.ActualAnchorTimestamp).TotalMilliseconds
            : null;
        bool strokeClamped = expectedPreAnchorMs > 0 && actualPreAnchorMs + 2.5 < expectedPreAnchorMs;
        int appliedMissDirection = 0;
        double backupDelta = 0;
        string? learningBlocked = review ? null : read.Disposition ?? (!current ? "A newer attempt or session superseded this grade."
            : rhythmMode && read.ShotType == "timing" ? "Plain TIMING feedback cannot tune a rhythm shot."
            : _feedbackLearning.Check(latestReceipt, read, active.MaximumLatenessMs));
        if (review) return Review();
        if (learningBlocked is null && (latestReceipt.CorrectionMs != currentTiming || latestReceipt.TempoCorrectionMs != active.TempoCorrectionMs))
            learningBlocked = "This shot used an earlier correction. Waiting for feedback from the current setting.";
        if (_tuningChangedAt > 0 && (latestReceipt.TriggerSample?.Timestamp ?? latestReceipt.StartedTimestamp) <= _tuningChangedAt)
            learningBlocked ??= "This shot started before the tuning setting changed. Timing held.";
        bool clean = learningBlocked is null && assignedTrigger && !strokeClamped && !latestReceipt.UsedTimingBackup
            && !latestReceipt.UsedCaptureGapTiming && latestReceipt.StreamTelemetry?.CanAdapt == true
            && !latestReceipt.StreamDelayChanging && latestReceipt.EligibleForFeedback && latestReceipt.Outcome == VisionActionOutcome.Completed
            && opening?.Gather?.Contest != true && read.Coverage is null or "Open" or "Wide Open"
            && (read.ShotType != "rhythm" || read.Tempo is "none" or "excellent" or "fast" or "slow" or "slightlyFast" or "slightlySlow")
            && read.Timing is "excellent" or "early" or "late" or "slightlyEarly" or "slightlyLate";
        if (policy.Filter && !clean)
        {
            learningBlocked ??= "Sample excluded by the clean-shot filter.";
            return Plan(null, learningBlocked);
        }
        if (autoAdjust && policy.Rollback && clean &&
            _guard.Observe(read.Timing == "excellent" && read.Tempo is "excellent" or "none",
                currentTiming, active.TempoCorrectionMs) is { } restore)
        {
            adjustmentMethod = "rollback";
            return Plan(restore.Timing, "Regression across two sets of ten clean shots. Restoring the earlier timing.",
                proposedTempo: context.CanAdjustTempo(restore.Tempo) ? restore.Tempo : null);
        }
        if (!autoAdjust)
        {
            // Keep the last verified release available for a capture gap,
            // without modifying its adjustment or accepting tuning evidence.
            if (learningBlocked is null && assignedTrigger && !strokeClamped && !latestReceipt.UsedTimingBackup &&
                variation.CleanReference && read is { ShotType: "rhythm", Timing: "excellent" } && finish is { VerifiedTop: true })
                evidence?.Remember(latestReceipt, finish, meterSettings.TargetProgress, meterSettings.ShotMeterGraphic == "Curve");
            string grade = NbaShotNotices.Grade(read.Timing) ?? "Feedback unavailable";
            return Plan(null, read.Disposition ?? (latestReceipt.Outcome == VisionActionOutcome.Cancelled
                ? CancellationMessage(latestReceipt.CancellationReason)
                : $"{grade}. Auto-tuning is off. Timing held at {currentTiming:+0.0##;-0.0##;0.0} ms."));
        }
        if (learningBlocked is null && assignedTrigger && read.ShotType == "rhythm")
            evidence?.Timing.Confirm(latestReceipt);
        if (latestReceipt.UsedTimingBackup)
        {
            if (latestReceipt.UsedCaptureGapTiming) return Plan(null, "Live timing unchanged.");
            if (policy.Limits) return Plan(null, "Timing held while correction limits are active.");
            if (learningBlocked is null && assignedTrigger && !strokeClamped && read.ShotType == "rhythm" &&
                evidence is not null)
                backupDelta = evidence.RefineBackup(latestReceipt, finish, read.Timing, required,
                    out calculation, out observations, out adjustmentMethod, out response);
            if (backupDelta != 0) confirmedMagnitude = adjustmentMethod switch
            {
                "recovery" => Math.Abs(backupDelta),
                "travel" or "learnedTravel" => observations.SmallestTravelMs,
                _ => observations.SmallestWidthMs
            };
            return Plan(null, learningBlocked ?? (backupDelta != 0
                ? $"Backup adjusted by {backupDelta:+0.###;-0.###;0} ms. Live timing unchanged."
                : "Live timing unchanged."));
        }
        if (learningBlocked is null && assignedTrigger)
        {
            // Only the result banner identifies the layout. A distance grade and a
            // coverage grade must never form a pair, even on the same controller profile.
            bool match = online != false && (opening?.Competitive == true || coverage);
            var track = read.ShotType != "rhythm" ? null :
                coverage ? history.Coverage : !distance ? history.Unlabeled : match ? history.MatchDistance : history.Distance;
            bool changed = track?.ExpectedCorrection is { } expected && expected != currentTiming;
            if (history.Track != track || changed)
            {
                if (history.Track is not null) evidence?.Forget();
                history.Reset(track);
            }
            history.Prepare(context);
            var position = finish?.MeasuredPosition;
            bool ContradictsGrade(string? measured) => (measured, read.Timing) is
                ("short", "late" or "slightlyLate") or ("reversed", "early" or "slightlyEarly");
            bool settledNearRim = opening?.VisibleGreen == true &&
                read is { ShotType: "rhythm", Timing: "excellent" } && finish is { SettledNearRim: true };
            if ((finish?.Conflicting == true && !settledNearRim) || ContradictsGrade(position))
            {
                history.Reset(track);
                _sessionMissDirection = 0;
                effectiveTiming = "unresolved";
                return Plan(null, finish?.Conflicting == true ? "The meter and fill measurements disagree. Timing held."
                    : "The measured finish and timing grade disagree. Timing held.");
            }
            if (track is not null && !strokeClamped && context.CanAdjust(currentTiming) &&
                finish is { CapWidthPx: >= 5 } measured &&
                double.IsFinite(measured.CapWidthPx + measured.ClosestPx + measured.StoppedPx))
            {
                string layout = coverage ? "coverage" : !distance ? "unlabeled" : match ? "matchDistance" : "distance";
                if (track.Response.Bind(profile, _fingerprint, context, layout, measured)) history.Reset(track);
                response = track.Response.Observe(currentTiming, latestReceipt.AnchorLatenessMs,
                    read.Timing, measured.MeasuredPosition, measured,
                    eligibleForStart: variation.CleanReference && opening?.VisibleGreen == true &&
                        latestReceipt.StreamDelayAdjustmentMs == 0,
                    learn: variation.CleanReference);
            }
            settledNearRim = settledNearRim && response is not null && finish!.SettledWithin(response.UncertaintyPx);
            if (read is { ShotType: "rhythm", Timing: "excellent" } && evidence is not null)
            {
                if (finish is { VerifiedTop: true } && !strokeClamped)
                {
                    if (variation.CleanReference) evidence.Remember(latestReceipt, finish, meterSettings.TargetProgress, meterSettings.ShotMeterGraphic == "Curve");
                }
                else if (settledNearRim) adjustmentMethod = "settled";
                else if (response is { WithinUncertainty: true })
                {
                    // A near-rim success can end a miss streak without being
                    // promoted to a verified physical top or a backup release.
                    adjustmentMethod = "uncertainty";
                }
                else if (response is { ReliableFinish: false })
                {
                    history.Unclear();
                    effectiveTiming = "unresolved";
                    return Plan(null, "2K reported Excellent. The fill movement was uncertain, so timing was held.");
                }
                // A streamed frame can miss the peak. Honor the grade without
                // promoting this frame to a verified backup release.
                else adjustmentMethod = "gameGrade";
            }
            if (_sessionMissGeneration != latestReceipt.SessionGeneration || _sessionMissKey != latestReceipt.ConfigurationKey)
            {
                _sessionMissGeneration = latestReceipt.SessionGeneration;
                _sessionMissKey = latestReceipt.ConfigurationKey;
                _sessionMissDirection = 0;
            }
            int fullDir = strokeClamped ? 0 : effectiveTiming switch { "early" => 1, "late" => -1, _ => 0 };
            int sessionMissStreak = fullDir != 0 && Math.Sign(_sessionMissDirection) == fullDir
                ? Math.Abs(_sessionMissDirection) + 1 : 0;
            if (variation.CleanReference && opening?.Gather?.Contest != true &&
                evidence?.MatchForecastRate(latestReceipt.SessionGeneration, latestReceipt.ShotToken) is { } shotRate)
                evidence.ObserveReferenceRate(shotRate);
            NbaLiveTiming.FillAdjustment? preMeasure = effectiveTiming is "early" or "slightlyEarly" or "late" or "slightlyLate"
                ? NbaLiveTiming.Measure(effectiveTiming, finish, out _) : null;
            if (preMeasure is { } rawPre && response is not null) preMeasure = response.Scale(rawPre);
            string? timingHoldReason = strokeClamped ? null : variation.HoldTiming(effectiveTiming, preMeasure, response, finish);
            bool tempoHeld = !strokeClamped && variation.HoldTempo(read.Tempo);
            bool uncontested = opening?.Gather?.Contest != true && read.Coverage is null or "Wide Open" or "Open" or "Semi Open";
            var readForStep = read with { Timing = effectiveTiming };
            bool allowApexTrim = variation.CleanReference && !strokeClamped &&
                opening?.VisibleGreen == true && latestReceipt.StreamDelayAdjustmentMs == 0 &&
                !latestReceipt.StreamDelayChanging && uncontested;
            var step = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(currentTiming, active.TempoCorrectionMs,
                readForStep, strokeClamped, ref history.Direction, ref history.TempoDirection, ref history.Excellent,
                liveAssistance: true, liveTiming: track, finish: finish,
                consecutiveMissesRequired: required, response: response, sessionMissStreak: sessionMissStreak,
                variation: variation, timingHoldReason: timingHoldReason, tempoHeld: tempoHeld,
                uncontested: uncontested, allowApexTrim: allowApexTrim);
            double? proposedTempo = !strokeClamped && step.Tempo.DeltaMs != 0 && context.CanAdjustTempo(step.Tempo.NextCorrectionMs)
                ? step.Tempo.NextCorrectionMs : null;
            if (effectiveTiming == "excellent" || strokeClamped) _sessionMissDirection = 0;
            else if (step.Changed && step.Timing.DeltaMs != 0)
                appliedMissDirection = Math.Sign(step.Timing.DeltaMs);
            calculation = track?.Calculation;
            observations = track?.Observations ?? default;
            adjustmentMethod = track?.Method == "apexTrim" ? "apexTrim"
                : adjustmentMethod ?? (timingHoldReason is not null ? "variationHeld" : track?.Method);
            confirmedMagnitude = track?.ConfirmedMagnitudeMs;
            bracketDecision = track?.BracketDecision;
            bool baselineEligible = variation.CleanReference && track is not null && !strokeClamped && !step.Changed &&
                read.Timing == "excellent" && effectiveTiming == "excellent" && finish is { Samples: >= 6 } &&
                latestReceipt.StreamDelayAdjustmentMs == 0 && context.CanAdjust(currentTiming);
            history.Confirm(read.CaptureTicks, baselineEligible && finish!.VerifiedTop, baselineEligible && settledNearRim);
            string note = adjustmentMethod == "settled" ? "The fill settled near the top. " :
                adjustmentMethod == "uncertainty" ? "The gap is within the meter’s measurement uncertainty. " :
                adjustmentMethod == "recovery" ? "Returning to a previously successful release. " : "";
            // Keep the actual timing decision separate from the tempo summary.
            // A previous pending grade must never explain a new, excluded shot.
            if (step.Timing.DeltaMs == 0)
                heldNotice = read.Timing == "excellent" ? note + NbaShotNotices.Held(currentTiming) : step.Timing.Reason;
            // Every eligible result updates the same mode correction through Studio.
            bool timingChangedStep = step.Changed && step.Timing.DeltaMs != 0;
            bool saveCurrent = !strokeClamped && currentTiming != savedTiming && context.CanAdjust(currentTiming);
            return Plan(timingChangedStep ? step.Timing.NextCorrectionMs : saveCurrent ? currentTiming : null,
                note + step.Message, step.SuggestedPracticeTempoMs, proposedTempo);
        }
        string passiveMessage = read.Disposition ?? (latestReceipt.Outcome == VisionActionOutcome.Cancelled
            ? CancellationMessage(latestReceipt.CancellationReason)
            : learningBlocked is not null ? learningBlocked
            : read.ShotType == "unrecognized"
            ? $"Shot #{read.ReceiptId} completed, but OCR did not find a RHYTHM/TIMING banner{(string.IsNullOrWhiteSpace(read.RawText) ? "." : $" (saw: {read.RawText}).")}"
            : rhythmMode && read.ShotType == "timing"
            ? $"OCR ignored non-rhythm TIMING result ({read.Timing}); correction unchanged."
            : $"OCR read: {read.ShotType.ToUpperInvariant()} · {read.Timing}{(read.Tempo is not ("none" or "") ? $" · {read.Tempo}" : "")}");
        return Plan(null, passiveMessage);

        // One full correction from the measured gap, however small. It ignores
        // the grade's thresholds, but not a finish that could not be measured.
        FeedbackDecision Review()
        {
            const string lead = "Re-examined the last shot. ";
            if (!autoAdjust) return Plan(null, lead + "Auto-tuning is off, so timing was held.");
            if (reviewed is not { } shot || result is null || !current || !assignedTrigger)
                return Plan(null, lead + "It has no result to correct from. Timing held.");
            if (latestReceipt.UsedTimingBackup) return Plan(null, lead + "Live timing held.");
            if (strokeClamped) return Plan(null, lead + "The stroke started behind schedule. Timing held.");
            if (rhythmMode && read.ShotType == "timing")
                return Plan(null, lead + "Button timing cannot tune a rhythm shot. Timing held.");
            if (latestReceipt.UsedCaptureGapTiming) return Plan(null, lead + "Video paused during the release. Timing held.");
            if (!latestReceipt.EligibleForFeedback) return Plan(null, lead + "Controller output timing was not verified. Timing held.");
            if (latestReceipt.StreamDelayChanging) return Plan(null, lead + "Stream delay was changing during the shot. Timing held.");
            if (latestReceipt.StreamTelemetry?.CanAdapt != true)
                return Plan(null, lead + (latestReceipt.StreamTelemetry?.Message ?? "No stream timing data was recorded. Timing held."));
            if (!context.CanAdjust(currentTiming)) return Plan(null, lead + "The current timing failed validation. Timing held.");
            if (variation.Outlier)
                return Plan(null, lead + "That shot used a deliberate jitter outlier. Timing held.");
            var measured = NbaLiveTiming.MeasureReview(read.Timing, finish, out string reason);
            if (measured is not { } gap) return Plan(null, lead + reason);
            double adjustedDelta = gap.DeltaMs + variation.ShiftMs;
            double floor = Math.Max(NbaLiveTiming.Quantum, variation.MotionUncertaintyMs);
            if (variation.Noisy && Math.Sign(gap.DeltaMs) * adjustedDelta <= floor)
                return Plan(null, lead + "The miss is within release variation and motion uncertainty. Timing held.");
            double delta = variation.ShiftMs != 0
                ? Math.CopySign(NbaLiveTiming.RoundedMagnitude(Math.Min(100, Math.Abs(adjustedDelta))), gap.DeltaMs)
                : gap.DeltaMs;
            double target = shot.Timing + delta;
            if (Math.Abs(target - currentTiming) < NbaLiveTiming.Quantum)
                return Plan(null, lead + $"Timing is already corrected for it, at {currentTiming:+0.###;-0.###;0} ms.");
            if (!context.CanAdjust(target))
                return Plan(null, lead + "The new timing is outside the allowed range. Timing held.");
            adjustmentMethod = "manualReview";
            confirmedMagnitude = Math.Abs(delta);
            history.Reset(history.Track);
            _sessionMissDirection = 0;
            string moved = lead + $"The fill {gap.Description}. Timing {currentTiming:+0.###;-0.###;0} → {target:+0.###;-0.###;0} ms.";
            return Plan(target, moved);
        }

        FeedbackDecision Plan(double? proposed, string message, double? suggestedTempo = null, double? proposedTempo = null)
        {
            if (backupReason is not null)
                message = $"Backup timing used. {backupReason.Description} {message}";
            if (policy.Limits)
            {
                var before = (proposed, proposedTempo);
                proposed = _guard.Limit(policy, "timing", currentTiming, proposed);
                proposedTempo = _guard.Limit(policy, "tempo", active.TempoCorrectionMs, proposedTempo);
                if (before != (proposed, proposedTempo))
                {
                    message = "Auto-Tune adjustment limited by the shot profile.";
                    heldNotice = message;
                }
            }
            if (proposed is { } next && !context.CanAdjust(next))
            {
                proposed = null;
                heldNotice = message = "The timing could not be stored. Timing held.";
            }
            bool saveTiming = proposed.HasValue || proposedTempo.HasValue;
            JsonElement? Accepted()
            {
                if (proposed is not { } shared) return null;
                evidence?.CorrectionAccepted(latestReceipt, shared);
                if (!meterSettings.VariedStroke && activeModeId is not null && profile?.MeterTimingDirectory is { } dir)
                    new Nba2K27ShotProfileStore(dir).RecordModeTiming(activeModeId, meterSettings.ShotGroupKey(profile, active), shared);
                return null;
            }
            return new(proposed, message, (applied, status) =>
            {
                bool timingChanged = applied != currentTiming;
                if (timingChanged && !review && appliedMissDirection != 0)
                    _sessionMissDirection = ShotFeedbackAnalysis.NextStreak(_sessionMissDirection, appliedMissDirection);
                string? outcome = saveTiming ? SaveOutcome(message, status) : null;
                double appliedTempo = proposedTempo is { } nextT && outcome != "rejected" ? nextT : active.TempoCorrectionMs;
                return BuildOcrEntry(context, read, latestReceipt,
                    expectedPreAnchorMs, actualPreAnchorMs, strokeClamped, currentTiming, applied,
                    active.TempoCorrectionMs, appliedTempo, status, finish, calculation, observations, adjustmentMethod, effectiveTiming,
                    evidence?.BackupAdjustmentMs ?? 0, backupDelta, moving, opening,
                    learningBlocked is null, suggestedTempo, savedTiming, saveTiming, proposed, proposedTempo, outcome, history.VerifiedTops, timingChanged, autoAdjust,
                    history.Snapshot(latestReceipt.SessionGeneration, applied, required), response, confirmedMagnitude,
                    history.BaselineFinishes, bracketDecision, review, variation, activeModeId, opening?.Gather?.Contest == true,
                    backupReason);
            }) { SessionOnly = !saveTiming, ProposedTempoCorrectionMs = proposedTempo, AcceptTimingSettings = proposed.HasValue ? Accepted : null, Notify = review ? null : Notice };

            // Contract 20. Studio calls this after Describe, with the timing now in use.
            string? Notice(double applied, string status)
            {
                if (!current) return null;
                if (latestReceipt.Outcome == VisionActionOutcome.Cancelled)
                {
                    if (!(profile?.ShotNotices ?? new()).Enabled) return null;
                    string detail = latestReceipt.CancellationReason?.Trim() ?? "";
                    return detail.Length == 0 ? "Shot cancelled before release." : $"Shot cancelled: {detail}";
                }
                if (read.Disposition is not null || NbaShotNotices.Grade(read.Timing) is not { } grade) return null;
                bool backup = latestReceipt.UsedTimingBackup;
                // Studio replaces the message when it could not apply or save the change.
                bool problem = status != message;
                bool adjusted = problem || (backup ? backupDelta != 0 : applied != currentTiming);
                if (!(profile?.ShotNotices ?? new()).Wants(read.Timing == "excellent", adjusted)) return null;
                string lead = NbaShotNotices.Result(grade, finish) + ". ";
                if (problem || backup) return lead + status;
                if (adjusted) return lead + NbaShotNotices.Change(currentTiming, applied);
                if (!autoAdjust) return lead + "Auto-tuning is off. " + NbaShotNotices.Held(applied);
                return lead + (learningBlocked ?? heldNotice ?? status);
            }
        }
    }

    // Studio keeps the message when a proposed change is in use and saved, adds the reason when it could not be saved,
    // and replaces it when nothing was applied. These are the names Studio's timing history uses.
    private static string SaveOutcome(string message, string status) => status == message ? "persisted"
        : status.StartsWith(message, StringComparison.Ordinal) ? "saveFailed" : "rejected";

    private static object BuildOcrEntry(FeedbackContext context, OcrFeedbackRead read, VisionActionReceipt receipt,
        double? expectedPreAnchorMs, double? actualPreAnchorMs, bool strokeClamped,
        double prevCorr, double nextCorr, double prevTempo, double nextTempo, string message,
        NbaMeterFinish? finish, NbaLiveTiming.FillAdjustment? calculation, NbaLiveTiming.Evidence observations,
        string? adjustmentMethod, string effectiveTiming, double backupAdjustmentMs, double backupDeltaMs,
        bool moving, NbaShotTiming.Attempt? opening,
        bool qualified, double? suggestedPracticeTempoMs, double savedTiming, bool timingSaveRequested,
        double? proposedCorrectionMs, double? proposedTempoCorrectionMs, string? saveOutcome, int verifiedTops,
        bool timingChanged, bool autoTuneEnabled, TimingStatus normalTiming,
        NbaReleaseEstimate? releaseResponse, double? confirmedMagnitude, int baselineFinishes, string? bracketDecision, bool manualReview,
        NbaShotVariation variation, string? gameMode, bool contested, NbaBackupReason? backupReason) => new
    {
        timestampUtc = DateTimeOffset.UtcNow, gameMode, contested,
        venue = Nba2K27GameModes.Find(gameMode)?.Venue ?? gameMode,
        teamSize = Nba2K27GameModes.Find(gameMode)?.TeamSize,
        actualReleaseFromPressMs = receipt.TriggerSample is { } physical && receipt.ActualAnchorTimestamp > physical.Timestamp
            ? Stopwatch.GetElapsedTime(physical.Timestamp, receipt.ActualAnchorTimestamp).TotalMilliseconds : (double?)null,
        autoTuneEnabled,
        // A review repeats the last shot's evidence. It is not another shot.
        manualReview,
        profileId = context.ProfileId?.ToString() ?? "",
        profileName = context.ProfileName ?? "",
        receipt.SessionGeneration, receipt.ConfigurationKey, normalTiming,
        read.ReceiptId, read.RunId, receipt.ShotToken, read.CaptureTicks, read.ShotType, read.Timing, read.Tempo, read.Distance, read.Coverage, read.RawText,
        effectiveTiming, meterFinish = finish?.MeasuredPosition, ribbonFinish = finish?.Position, closestToTopPx = finish?.ClosestPx,
        stoppedFromTopPx = finish?.StoppedPx, meterCapWidthPx = finish?.CapWidthPx, meterSamples = finish?.Samples,
        inferredMeterCap = finish?.InferredCap, fillRetreatPx = finish?.FillRetreatPx, backupAdjustmentMs, backupDeltaMs,
        fillTrajectory = finish?.Fill, fillTurn = finish?.Turn,
        anchorFromHalfMs = finish?.AnchorFromHalfMs + receipt.AnchorLatenessMs,
        releaseResponse,
        fillSpeedPxPerMs = finish?.FillSpeedPxPerMs ?? finish?.ApproachSpeedPxPerMs,
        fillSpeedSource = finish?.FillSpeedPxPerMs is not null ? "endpoint" :
            finish?.ApproachSpeedPxPerMs is not null ? "approach" : null,
        retractionSpeedPxPerMs = finish?.RetractionSpeedPxPerMs,
        discontinuousRise = finish?.DiscontinuousRise,
        adjustmentSpeedSource = calculation?.SpeedSource,
        adjustmentMethod, measuredShots = observations.Gaps, timedShots = observations.Timed,
        confirmedMagnitudeMs = confirmedMagnitude ?? (adjustmentMethod switch
        {
            "travel" or "learnedTravel" => observations.SmallestTravelMs,
            "proportional" or "learned" => observations.SmallestWidthMs, _ => null
        }),
        fillErrorPx = calculation?.GapPx,
        fillTravelMs = calculation?.TravelMs, calculatedFillDeltaMs = calculation?.CalculatedDeltaMs,
        peakSplitRows = finish?.PeakSplitRows, settledSolidRows = finish?.SettledSolidRows, capRetreat = finish?.CapRetreat,
        capContactSamples = finish?.CapContactSamples, settledCapContacts = finish?.SettledCapContacts,
        openingProgress = opening?.OpeningProgress, strokeProgress = finish?.StrokeShell?.Progress,
        savedCorrectionBeforeMs = savedTiming, sessionOffsetMs = receipt.CorrectionMs - savedTiming,
        verifiedTops, baselineFinishes, settledNearRim = finish?.SettledNearRim,
        bracketDecision, timingSaveRequested,
        receipt.DecoderRecoveryMs, receipt.StreamDelayAdjustmentMs, receipt.StreamDelayChanging,
        combinedCorrectionMs = receipt.UsedTimingBackup ? (double?)null :
            receipt.CorrectionMs + receipt.DecoderRecoveryMs - receipt.StreamDelayAdjustmentMs,
        forecastTargetFromPressMs = receipt is { TriggerSample: { } trigger, ForecastTargetTimestamp: { } forecast }
            ? Stopwatch.GetElapsedTime(trigger.Timestamp, forecast).TotalMilliseconds : (double?)null,
        closestFromAnchorMs = finish?.ClosestFromAnchorMs,
        whiteLineSamples = finish?.WhiteLineSamples, firstWhiteLinePx = finish?.FirstWhiteLinePx,
        lastWhiteLinePx = finish?.LastWhiteLinePx, closestWhiteLinePx = finish?.ClosestWhiteLinePx,
        whiteLineClosestMs = finish?.WhiteLineClosestMs,
        strokeRimY = finish?.StrokeShell?.Rim, strokeFootY = finish?.StrokeShell?.Foot,
        strokeRailWidthPx = finish?.StrokeShell?.Width, strokeCurvature = finish?.StrokeShell?.Curvature,
        strokeFillY = finish?.StrokeShell?.LeadingEdge, strokeParkedLineY = finish?.StrokeShell?.ParkedLine,
        receipt.UsedCaptureGapTiming, receipt.UsedTimingBackup,
        backupReason = backupReason?.Description, backupUncertaintyMs = backupReason?.UncertaintyMs, backupUncertaintyLimitMs = backupReason?.LimitMs,
        backupOutputValidated = receipt.UsedTimingBackup
            ? ShotFeedbackLearningGate.ValidBackupOutput(receipt, read.CaptureTicks, context.Settings.MaximumLatenessMs) : (bool?)null,
        receipt.Outcome, receipt.CancellationReason, receipt.ActualStartedTimestamp, receipt.ActualAnchorTimestamp,
        receipt.AnchorLatenessMs, receipt.EligibleForFeedback, receipt.StreamTelemetry,
        actionCorrectionMs = receipt.CorrectionMs, actionTempoCorrectionMs = receipt.TempoCorrectionMs,
        timingGroup = opening?.ForecastGroup ?? (moving ? "moving" : "stationary"),
        movingAtPress = opening?.MovingAtPress ?? moving,
        leftTriggerHeld = opening?.LeftTriggerHeld, postFade = opening?.PostFade,
        competitive = opening?.Competitive == true, movement = opening?.Movement,
        forecastGroup = opening?.ForecastGroup ?? (moving ? "moving" : "stationary"),
        poseGroup = opening?.PostFade == true ? null : opening?.Variant, gatherPose = opening?.Gather, poseOptions = opening?.Pose,
        poseLabelVerified = !manualReview && opening is { PostFade: false, Gather.Reliable: true } && qualified && read.Disposition is null &&
            read.ShotType == "rhythm" && !strokeClamped && !receipt.UsedCaptureGapTiming && !receipt.UsedTimingBackup &&
            receipt.EligibleForFeedback && receipt.Outcome == VisionActionOutcome.Completed && receipt.StreamTelemetry?.CanAdapt == true &&
            context.CanAdjust(receipt.CorrectionMs) && finish is { Samples: >= 6 } &&
            effectiveTiming is "excellent" or "early" or "late" or "slightlyEarly" or "slightlyLate",
        greenRatio = opening?.GreenRatio, greenRatioSamples = opening?.Ratios ?? [],
        greenRatioThreshold = NbaShotTiming.GreenThreshold,
        greenEvidence = opening?.GreenEvidence.ToString(), greenRatioMargin = opening?.GreenMargin,
        effectiveCorrectionMs = receipt.CorrectionMs, sharedDeltaMs = nextCorr - prevCorr,
        feedbackEligible = !manualReview && qualified && read.Disposition is null && read.ShotType != "unrecognized" && effectiveTiming != "unresolved"
            && !receipt.UsedTimingBackup && !receipt.UsedCaptureGapTiming && receipt.EligibleForFeedback
            && receipt.Outcome == VisionActionOutcome.Completed && receipt.StreamTelemetry?.CanAdapt == true,
        feedbackContext = string.Join(" / ", new[] { read.ShotType, read.Distance, read.Coverage }.OfType<string>()),
        read.Disposition,
        receipt.TriggerSample,
        triggerToStrokeStartMs = receipt.TriggerSample is { } press && receipt.ActualStartedTimestamp >= press.Timestamp
            ? Stopwatch.GetElapsedTime(press.Timestamp, receipt.ActualStartedTimestamp).TotalMilliseconds : (double?)null,
        read.ProcessingMs, strokeDurationMs = receipt.StrokeDurationMs,
        appliedTimingJitterMs = receipt.AppliedTimingJitterMs,
        appliedTempoJitterMs = receipt.AppliedTempoJitterMs,
        effectiveTimingJitterMs = variation.TimingMs,
        effectiveTempoJitterMs = variation.TempoMs,
        releaseShiftMs = variation.ShiftMs,
        motionUncertaintyMs = variation.MotionUncertaintyMs,
        appliedAxisDrift = receipt.AppliedAxisDrift,
        appliedCurve = JsonNamingPolicy.CamelCase.ConvertName(receipt.AppliedCurve.ToString()),
        appliedContextLoad = receipt.AppliedContextLoad,
        isJitterOutlier = receipt.IsJitterOutlier,
        expectedPreAnchorMs, actualPreAnchorMs, strokeClamped,
        adjusted = timingChanged || nextTempo != prevTempo,
        adjustedTiming = timingChanged,
        adjustedTempo = nextTempo != prevTempo,
        previousCorrectionMs = prevCorr, nextCorrectionMs = nextCorr, deltaMs = nextCorr - prevCorr,
        previousTempoCorrectionMs = prevTempo, nextTempoCorrectionMs = nextTempo, tempoDeltaMs = nextTempo - prevTempo,
        // What was asked for and how it ended. The values above are the ones in use.
        proposedCorrectionMs, proposedTempoCorrectionMs, saveOutcome,
        suggestedPracticeTempoMs, message
    };
}
