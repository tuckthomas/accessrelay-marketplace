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
    private readonly History _standing = new(), _moving = new(), _minimalGreen = new(true);
    private readonly Dictionary<string, History> _groupHistories = [];
    private bool? _coverageLayout;
    private NbaMeterSettings _preferences = NbaMeterSettings.Read(settings);
    private long _tuningChangedAt;
    private int _misses;
    private const double LobbyShiftMinTravelMs = 25;
    private const double LobbyShiftDamping = 0.70;
    private const double LobbyShiftMaxStepMs = 60;
    private const double InterMatchGapSeconds = 90;
    private double _lobbyLatencyBiasMs;
    private long _lastLobbyShotTicks;
    private long _lobbySessionGeneration;
    private string? _lobbyConfigurationKey;
    private Guid? _lobbyProfileId;
    private int _lobbyLargeMissDir, _lobbyLargeMissCount;
    private bool _lobbyVerifiedInterMatch;
    private int _sessionMissDirection;
    private long _sessionMissGeneration;
    private string? _sessionMissKey;
    private void ResetLobbyBias()
    {
        _lobbyLatencyBiasMs = 0;
        _lobbyVerifiedInterMatch = false;
        _lastLobbyShotTicks = 0;
        _lobbyLargeMissDir = 0;
        _lobbyLargeMissCount = 0;
    }
    // The timing the last graded shot actually used, with its own finish. A
    // later move must not change what a review of that shot starts from.
    private (long Id, string RunId, double Timing, NbaMeterFinish? Finish, NbaShotVariation Variation, NbaBackupReason? Backup)? _lastShot;
    private sealed record TimingStatus(double CorrectionMs, string? PendingDirection, int PendingCount, int RequiredCount,
        int ConsecutiveMisses, string? MissDirection);
    private sealed class History(bool minimalGreen = false)
    {
        internal readonly NbaLiveTiming Distance = new(false, minimalGreen), Coverage = new(true, minimalGreen);
        internal readonly NbaLiveTiming MatchDistance = new(false, minimalGreen), Unlabeled = new(false, minimalGreen);
        internal NbaLiveTiming? Track;
        internal int Direction, TempoDirection, Excellent, VerifiedTops, BaselineFinishes;
        internal int? PendingRequired;
        private long _lastEvidence, _generation;
        private string? _key, _run;
        private Guid? _profile;
        private double _streamAdjustment;
        private bool _unclear;
        internal void Reset(NbaLiveTiming? track)
        {
            Direction = TempoDirection = Excellent = VerifiedTops = BaselineFinishes = 0;
            PendingRequired = null;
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
            if (active && Direction != 0 && PendingRequired is { } effective) required = effective;
            int pending = active && Math.Abs(Direction) < required ? Direction : 0;
            int run = active ? Direction : 0;
            static string? Grade(int value) => value == 0 ? null : value > 0 ? "early" : "late";
            return new(correction, Grade(pending), Math.Abs(pending), required, Math.Abs(run), Grade(run));
        }
    }
    private VisionCrop _primary = ShotFeedbackAnalysis.BuildBannerSearchCrop(settings.TrainingCapture.FeedbackRegion);

    public bool Enabled { get; } = settings.PluginAssistance.HasValue;
    public JsonElement? CaptureTimingSettings(FeedbackContext context)
    {
        var receipt = context.Receipt;
        if (profile is null || profile.Id != context.ProfileId || !context.CanAdjust(context.CurrentCorrectionMs) ||
            evidence?.Timing.Snapshot(receipt.ConfigurationKey, receipt.SessionGeneration, context.CurrentCorrectionMs)
                is not { } live) return null;
        var meter = profile.ResolveMeter(context.Settings);
        if (!meter.AutoOcrTiming) return null;
        var updated = meter.WithTimingPreset(receipt.ConfigurationKey, live);
        if (Nba2K27GameModes.Find(meter.GameMode) is not null)
        {
            string groupKey = meter.ShotGroupKey(profile, context.Settings);
            var existing = meter.ShotGroupDeltas?.GetValueOrDefault(groupKey);
            var deltas = NbaShotTiming.ExtractGroupDeltas(live, context.CurrentCorrectionMs, existing);
            if (deltas.Count > 0) updated = updated.WithShotGroupDeltas(groupKey, deltas);
        }
        return updated.Export();
    }

    public void FeedbackTuningChanged(VisionSettings updated)
    {
        var previous = _preferences;
        _preferences = NbaMeterSettings.Read(updated);
        if (!_preferences.AutoOcrTiming) evidence?.Timing.ClearStartingValues();
        if (evidence is not null) evidence.Timing.PoseOptions = _preferences.PoseOptions;
        // Pose-only edits are picked up on the next press. A late banner
        // still belongs to the group selected when that shot began.
        if (previous.AutoOcrTiming == _preferences.AutoOcrTiming &&
            previous.ConsecutiveMissesRequired == _preferences.ConsecutiveMissesRequired) return;
        _tuningChangedAt = Stopwatch.GetTimestamp();
        foreach (var history in new[] { _standing, _moving, _minimalGreen })
        {
            history.Reset(null);
        }
        _groupHistories.Clear();
        _sessionMissDirection = 0;
        ResetLobbyBias();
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
        bool saveGroup = false;
        bool rhythmMode = active.PluginAssistance is { } modeJson
            && (!modeJson.TryGetProperty("inputMode", out var modeProp) || modeProp.GetString() == "rhythm");
        var opening = evidence?.Timing.Find(latestReceipt.SessionGeneration, latestReceipt.ShotToken);
        bool moving = rhythmMode && (opening?.Moving ?? NbaShotTiming.Moving(latestReceipt.TriggerSample));
        bool minimalGreen = opening?.MinimalGreen == true;
        bool coverage = read.Coverage is not null || read.RawText.Contains("COVERAGE", StringComparison.Ordinal);
        bool distance = read.Distance is not null || read.RawText.Contains("DISTANCE", StringComparison.Ordinal);
        if (context.Current && context.AssignedTrigger && result is not null && read.Disposition is null && (coverage || distance))
        {
            // The HUD layout is observable even when a cancelled stroke cannot train timing.
            if (online != false) evidence?.Timing.ObserveLayout(latestReceipt, coverage);
            if (_coverageLayout is { } previous && previous != coverage)
            {
                _standing.Reset(null); _moving.Reset(null); _minimalGreen.Reset(null);
                foreach (var saved in _groupHistories.Values) saved.Reset(null);
                _sessionMissDirection = 0;
                ResetLobbyBias();
            }
            _coverageLayout = coverage;
        }
        bool postFade = opening?.PostFade == true;
        string? variant = opening?.Lane;
        bool isolated = minimalGreen || postFade;
        var history = minimalGreen ? _minimalGreen : _standing;
        if (variant is not null && !_groupHistories.TryGetValue(variant, out history))
            _groupHistories[variant] = history = new(minimalGreen);
        double offset = opening is not null ? opening.Offset : 0;
        double shotTiming = currentTiming + offset;
        double? movingNext = null, minimalGreenNext = null;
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
            _lastShot = (latestReceipt.Id, latestReceipt.RunId, latestReceipt.CorrectionMs + offset, finish, variation, backupReason);
        string? activeModeId = Nba2K27GameModes.Normalize(meterSettings.GameMode);
        bool isOnlineMode = online == true || (activeModeId is not null && Nba2K27GameModes.Find(activeModeId)?.IsOnline == true);
        bool hasSavedBaseline = active.FeedbackTimingCorrections?.ContainsKey(latestReceipt.ConfigurationKey) == true;
        if (_lobbySessionGeneration != latestReceipt.SessionGeneration ||
            _lobbyConfigurationKey != latestReceipt.ConfigurationKey ||
            _lobbyProfileId != context.ProfileId)
        {
            ResetLobbyBias();
            _lobbySessionGeneration = latestReceipt.SessionGeneration;
            _lobbyConfigurationKey = latestReceipt.ConfigurationKey;
            _lobbyProfileId = context.ProfileId;
        }
        bool interMatchGap = _lastLobbyShotTicks > 0 && context.CaptureTicks > _lastLobbyShotTicks &&
            Stopwatch.GetElapsedTime(_lastLobbyShotTicks, context.CaptureTicks).TotalSeconds >= InterMatchGapSeconds;
        if (isOnlineMode && hasSavedBaseline && _lobbyLatencyBiasMs != 0 &&
            Math.Abs((currentTiming - savedTiming) - _lobbyLatencyBiasMs) > 0.001)
            _lobbyLatencyBiasMs = 0;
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
        bool shareMatch = false;
        int appliedMissDirection = 0;
        double backupDelta = 0;
        string? learningBlocked = review ? null : read.Disposition ?? (!current ? "A newer attempt or session superseded this grade."
            : rhythmMode && read.ShotType == "timing" ? "Plain TIMING feedback cannot tune a rhythm shot."
            : _feedbackLearning.Check(latestReceipt, read, active.MaximumLatenessMs));
        if (review) return Review();
        if (learningBlocked is null && (latestReceipt.CorrectionMs != currentTiming || latestReceipt.TempoCorrectionMs != active.TempoCorrectionMs))
            learningBlocked = "This shot used an earlier correction. Waiting for feedback from the current setting.";
        if (learningBlocked is null && opening?.StartingCorrectionMs is { } seed &&
            (seed != shotTiming || opening.Competitive != coverage || !coverage && !distance))
        {
            evidence?.Timing.ClearStartingValues();
            learningBlocked = "The starting timing did not match this shot’s settings or feedback layout. Timing held.";
        }
        if (learningBlocked is null && opening is { AwaitingGreen: true } &&
            !(opening.Competitive && opening.Moving))
            learningBlocked = "The opening color measurement was incomplete. Timing held.";
        if (learningBlocked is null && evidence is not null && isolated && opening is not null)
        {
            double expectedOffset = evidence.Timing.Offset(opening, latestReceipt.ConfigurationKey);
            if (offset != expectedOffset)
                learningBlocked = "This shot used the previous timing. Waiting for the next result.";
        }
        if (minimalGreen && learningBlocked is null && !latestReceipt.UsedTimingBackup && !context.CanAdjust(shotTiming))
            learningBlocked = "Timing held because this shot could not be validated.";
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
        if (autoAdjust && policy.Rollback && clean && !moving && !minimalGreen && offset == 0 &&
            _guard.Observe(read.Timing == "excellent" && read.Tempo is "excellent" or "none",
                currentTiming, active.TempoCorrectionMs) is { } restore)
            return Plan(restore.Timing, "Regression across two sets of ten clean shots. Restoring the earlier timing.",
                proposedTempo: context.CanAdjustTempo(restore.Tempo) ? restore.Tempo : null);
        if (!autoAdjust)
        {
            // Keep the last verified release available for a capture gap,
            // without modifying its adjustment or accepting tuning evidence.
            if (learningBlocked is null && assignedTrigger && !strokeClamped && !latestReceipt.UsedTimingBackup &&
                variation.CleanReference && _lobbyLatencyBiasMs == 0 && read is { ShotType: "rhythm", Timing: "excellent" } && finish is { VerifiedTop: true })
                evidence?.Remember(latestReceipt, finish);
            string grade = NbaShotNotices.Grade(read.Timing) ?? "Feedback unavailable";
            return Plan(null, read.Disposition ?? (latestReceipt.Outcome == VisionActionOutcome.Cancelled
                ? CancellationMessage(latestReceipt.CancellationReason)
                : $"{grade}. Auto-tuning is off. Timing held at {shotTiming:+0.0##;-0.0##;0.0} ms."));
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
            // Fix the seed at the correction actually used on this shot, even
            // when an ambiguous finish prevents the first grade from tuning it.
            if (minimalGreen && context.CanAdjust(shotTiming)) minimalGreenNext = shotTiming;
            // Only the result banner identifies the layout. A distance grade and a
            // coverage grade must never form a pair, even on the same controller profile.
            bool match = online != false && (opening?.Competitive == true || coverage);
            var track = read.ShotType != "rhythm" ? null :
                coverage ? history.Coverage : !distance ? history.Unlabeled : match ? history.MatchDistance : history.Distance;
            bool changed = track?.ExpectedCorrection is { } expected && expected != shotTiming;
            if (history.Track != track || changed)
            {
                if (history.Track is not null) evidence?.Forget(moving, minimalGreen, variant);
                history.Reset(track);
            }
            // Stream and profile changes apply to pending grades in every group,
            // including those absent from the current possession.
            _standing.Prepare(context);
            _moving.Prepare(context);
            _minimalGreen.Prepare(context);
            foreach (var groupHistory in _groupHistories.Values) groupHistory.Prepare(context);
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
            bool cleanPersistent = variation.CleanReference && _lobbyLatencyBiasMs == 0;
            if (interMatchGap && isOnlineMode && hasSavedBaseline)
            {
                if (_lobbyLatencyBiasMs != 0) _lobbyVerifiedInterMatch = true;
                history.Excellent = 0;
                history.Direction = 0;
                _lobbyLargeMissDir = 0;
                _lobbyLargeMissCount = 0;
            }
            if (track is not null && !strokeClamped && context.CanAdjust(shotTiming) &&
                finish is { CapWidthPx: >= 5 } measured &&
                double.IsFinite(measured.CapWidthPx + measured.ClosestPx + measured.StoppedPx))
            {
                string layout = coverage ? "coverage" : !distance ? "unlabeled" : match ? "matchDistance" : "distance";
                string group = isolated ? (variant ?? (minimalGreen ? "minimalGreen" : "postFade")) : "stationary";
                if (track.Response.Bind(profile, _fingerprint, context, group, layout, measured)) history.Reset(track);
                response = track.Response.Observe(shotTiming, latestReceipt.AnchorLatenessMs,
                    read.Timing, measured.MeasuredPosition, measured,
                    eligibleForStart: cleanPersistent && !isolated && opening?.VisibleGreen == true &&
                        latestReceipt.StreamDelayAdjustmentMs == 0,
                    learn: cleanPersistent);
            }
            settledNearRim = settledNearRim && response is not null && finish!.SettledWithin(response.UncertaintyPx);
            if (read is { ShotType: "rhythm", Timing: "excellent" } && evidence is not null)
            {
                if (finish is { VerifiedTop: true } && !strokeClamped)
                {
                    if (cleanPersistent) evidence.Remember(latestReceipt, finish);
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
            if (learningBlocked is null && cleanPersistent && !moving && !postFade && opening?.Gather?.Contest != true &&
                evidence?.MatchForecastRate(latestReceipt.SessionGeneration, latestReceipt.ShotToken) is { } shotRate)
                evidence.ObserveReferenceRate(shotRate);
            NbaLiveTiming.FillAdjustment? preMeasure = effectiveTiming is "early" or "slightlyEarly" or "late" or "slightlyLate"
                ? NbaLiveTiming.Measure(effectiveTiming, finish, out _) : null;
            if (preMeasure is { } rawPre && response is not null) preMeasure = response.Scale(rawPre);
            string? timingHoldReason = strokeClamped ? null : variation.HoldTiming(effectiveTiming, preMeasure, response, finish);
            bool tempoHeld = !strokeClamped && variation.HoldTempo(read.Tempo);
            bool freshLobby = _lastLobbyShotTicks == 0 || interMatchGap;
            bool uncontested = opening?.Gather?.Contest != true && read.Coverage is null or "Wide Open" or "Open" or "Semi Open";
            bool largeCleanTravel = isOnlineMode && hasSavedBaseline && !isolated && !strokeClamped &&
                variation.CleanReference && uncontested &&
                effectiveTiming is "early" or "slightlyEarly" or "late" or "slightlyLate" &&
                timingHoldReason is null && response is { ReliableFinish: true } &&
                preMeasure is { TravelMs: >= LobbyShiftMinTravelMs };
            if (largeCleanTravel)
            {
                int dir = Math.Sign(preMeasure!.Value.CalculatedDeltaMs);
                if (_lobbyLargeMissDir == dir) _lobbyLargeMissCount++;
                else { _lobbyLargeMissDir = dir; _lobbyLargeMissCount = 1; }
            }
            else if (effectiveTiming == "excellent")
            {
                _lobbyLargeMissDir = 0;
                _lobbyLargeMissCount = 0;
            }
            if (largeCleanTravel && freshLobby)
            {
                double rawTravel = preMeasure!.Value.CalculatedDeltaMs;
                double damped = Math.CopySign(Math.Min(LobbyShiftMaxStepMs, Math.Abs(rawTravel) * LobbyShiftDamping), rawTravel);
                double stepMs = Math.CopySign(NbaLiveTiming.RoundedMagnitude(Math.Abs(damped)), rawTravel);
                double nextTarget = currentTiming + stepMs;
                if (context.CanAdjust(nextTarget))
                {
                    bool hasTempo = read.ShotType == "rhythm" && read.Tempo is not ("none" or "");
                    double? lobbySuggestedTempo = null;
                    double? lobbyProposedTempo = null;
                    if (!hasTempo || tempoHeld)
                    {
                        history.TempoDirection = 0;
                    }
                    else
                    {
                        var tempoOnly = ShotFeedbackAnalysis.ComputeAdaptiveTempoStep(active.TempoCorrectionMs, read.Tempo, ref history.TempoDirection);
                        if (tempoOnly.DeltaMs != 0 && Math.Abs(history.TempoDirection) >= 2)
                        {
                            lobbySuggestedTempo = tempoOnly.NextCorrectionMs;
                            history.TempoDirection = 0;
                            if (!strokeClamped && context.CanAdjustTempo(tempoOnly.NextCorrectionMs))
                                lobbyProposedTempo = tempoOnly.NextCorrectionMs;
                        }
                    }
                    _lobbyLatencyBiasMs = Math.Abs(nextTarget - savedTiming) < NbaLiveTiming.Quantum ? 0 : nextTarget - savedTiming;
                    _lobbyVerifiedInterMatch = false;
                    history.Direction = 0;
                    history.Excellent = 0;
                    _lobbyLargeMissDir = 0;
                    _lobbyLargeMissCount = 0;
                    _sessionMissDirection = 0;
                    track?.SkipMiss();
                    track?.SetExpectedCorrection(nextTarget);
                    calculation = preMeasure;
                    adjustmentMethod = "lobbyLatencySync";
                    confirmedMagnitude = Math.Abs(rawTravel);
                    _lastLobbyShotTicks = context.CaptureTicks;
                    return Plan(nextTarget,
                        $"Lobby latency shifted ({rawTravel:+0.#;-0.#;0} ms measured). Session timing {currentTiming:+0.###;-0.###;0} → {nextTarget:+0.###;-0.###;0} ms (base {savedTiming:+0.###;-0.###;0} ms preserved).",
                        lobbySuggestedTempo, lobbyProposedTempo, lobbySessionOnly: true);
                }
            }
            var readForStep = read with { Timing = effectiveTiming };
            bool allowApexTrim = variation.CleanReference && !isolated && !strokeClamped &&
                opening?.VisibleGreen == true && latestReceipt.StreamDelayAdjustmentMs == 0 &&
                !latestReceipt.StreamDelayChanging && uncontested;
            var step = ShotFeedbackAnalysis.ComputeAdaptiveFeedback(shotTiming, active.TempoCorrectionMs,
                readForStep, strokeClamped, ref history.Direction, ref history.TempoDirection, ref history.Excellent,
                liveAssistance: true, liveTiming: track, finish: finish,
                consecutiveMissesRequired: required, response: response, sessionMissStreak: sessionMissStreak,
                variation: variation, timingHoldReason: timingHoldReason, tempoHeld: tempoHeld,
                uncontested: uncontested, allowApexTrim: allowApexTrim);
            history.PendingRequired = step.PendingRequired;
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
            bool baselineEligible = cleanPersistent && track is not null && !isolated && !strokeClamped && !step.Changed &&
                read.Timing == "excellent" && effectiveTiming == "excellent" && finish is { Samples: >= 6 } &&
                latestReceipt.StreamDelayAdjustmentMs == 0 && context.CanAdjust(shotTiming);
            history.Confirm(read.CaptureTicks, baselineEligible && finish!.VerifiedTop, baselineEligible && settledNearRim);
            if (!strokeClamped && read.ShotType == "rhythm") _lastLobbyShotTicks = context.CaptureTicks;
            string note = adjustmentMethod == "settled" ? "The fill settled near the top. " :
                adjustmentMethod == "uncertainty" ? "The gap is within the meter’s measurement uncertainty. " :
                adjustmentMethod == "recovery" ? "Returning to a previously successful release. " : "";
            // Keep the actual timing decision separate from the tempo summary.
            // A previous pending grade must never explain a new, excluded shot.
            if (step.Timing.DeltaMs == 0)
                heldNotice = read.Timing == "excellent" ? note + NbaShotNotices.Held(shotTiming) : step.Timing.Reason;
            if (isolated)
            {
                string group = GroupName();
                double clampedNext = Math.Clamp(step.Timing.NextCorrectionMs,
                    currentTiming - NbaShotTiming.MaxGroupTrimMs, currentTiming + NbaShotTiming.MaxGroupTrimMs);
                track?.SetExpectedCorrection(clampedNext);
                if (evidence is null || !context.CanAdjust(clampedNext))
                {
                    heldNotice = evidence is null ? "No timing data for this shot group." : "The group correction is outside the allowed range.";
                    return Plan(null, group + " shot. " + heldNotice + " Timing held.", step.SuggestedPracticeTempoMs, proposedTempo);
                }
                if (clampedNext == shotTiming && step.Timing.DeltaMs != 0)
                    heldNotice = "Timing held at the shot group's adjustment limit.";
                if (minimalGreen) minimalGreenNext = clampedNext;
                else movingNext = clampedNext;
                // Only minimal-green and post-fade shots keep a bounded trim around mode timing.
                var preset = meterSettings.TimingPresets?.GetValueOrDefault(latestReceipt.ConfigurationKey);
                double? savedGroup = variant is not null
                    ? preset?.Variants is { } values && values.TryGetValue(variant, out double value) ? value : null
                    : minimalGreen ? preset?.MinimalGreen : null;
                saveGroup = !strokeClamped && savedGroup != clampedNext;
                // Retry a failed combined save with the active shared value,
                // even if this grade changed only its group.
                bool retry = !strokeClamped && currentTiming != savedTiming && context.CanAdjust(currentTiming);
                return Plan(retry ? currentTiming : null, group + " shot. " + note + step.Message, step.SuggestedPracticeTempoMs, proposedTempo);
            }
            // Ask Studio to save each accepted shared adjustment and carry any
            // bounded minimal-green or post-fade trim along with it.
            bool timingChangedStep = step.Changed && step.Timing.DeltaMs != 0;
            if (isOnlineMode && hasSavedBaseline && _lobbyLatencyBiasMs != 0)
            {
                if (_lobbyVerifiedInterMatch && !timingChangedStep && read.Timing == "excellent" &&
                    effectiveTiming == "excellent" && history.Excellent >= 2 && context.CanAdjust(currentTiming))
                {
                    _lobbyLatencyBiasMs = 0;
                    _lobbyVerifiedInterMatch = false;
                    shareMatch = !strokeClamped;
                    return Plan(currentTiming, note + $"Proven across matches; saved base timing {currentTiming:+0.###;-0.###;0} ms.",
                        step.SuggestedPracticeTempoMs, proposedTempo, lobbySessionOnly: false);
                }
                if (timingChangedStep)
                {
                    double nextLobbyBias = step.Timing.NextCorrectionMs - savedTiming;
                    _lobbyLatencyBiasMs = Math.Abs(nextLobbyBias) < NbaLiveTiming.Quantum ? 0 : nextLobbyBias;
                    return Plan(step.Timing.NextCorrectionMs, note + step.Message, step.SuggestedPracticeTempoMs, proposedTempo, lobbySessionOnly: true);
                }
                return Plan(null, note + step.Message, step.SuggestedPracticeTempoMs, proposedTempo, lobbySessionOnly: true);
            }
            shareMatch = timingChangedStep && !strokeClamped;
            bool saveCurrent = !strokeClamped && shotTiming != savedTiming && context.CanAdjust(shotTiming);
            return Plan(timingChangedStep ? step.Timing.NextCorrectionMs : saveCurrent ? shotTiming : null,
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

        string GroupName() => postFade ? "Post fade" : minimalGreen ? "Minimal-green" : "Normal";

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
            double inUse = currentTiming + (!isolated ? 0 : opening is not null && evidence is not null
                ? evidence.Timing.Offset(opening, latestReceipt.ConfigurationKey) : offset);
            double target = shot.Timing + delta;
            if (isolated)
                target = Math.Clamp(target, currentTiming - NbaShotTiming.MaxGroupTrimMs, currentTiming + NbaShotTiming.MaxGroupTrimMs);
            if (Math.Abs(target - inUse) < NbaLiveTiming.Quantum)
                return Plan(null, lead + $"Timing is already corrected for it, at {inUse:+0.###;-0.###;0} ms.");
            if (isolated && evidence is null || !context.CanAdjust(target))
                return Plan(null, lead + "The new timing is outside the allowed range. Timing held.");
            adjustmentMethod = "manualReview";
            confirmedMagnitude = Math.Abs(delta);
            history.Reset(history.Track);
            _sessionMissDirection = 0;
            string moved = lead + $"The fill {gap.Description}. Timing {inUse:+0.###;-0.###;0} → {target:+0.###;-0.###;0} ms.";
            if (!isolated)
            {
                if (isOnlineMode && hasSavedBaseline && _lobbyLatencyBiasMs != 0)
                {
                    double nextLobbyBias = target - savedTiming;
                    _lobbyLatencyBiasMs = Math.Abs(nextLobbyBias) < NbaLiveTiming.Quantum ? 0 : nextLobbyBias;
                    return Plan(target, moved, lobbySessionOnly: true);
                }
                shareMatch = true;
                return Plan(target, moved);
            }
            if (minimalGreen) minimalGreenNext = target;
            else movingNext = target;
            saveGroup = true;
            return Plan(null, moved);
        }

        FeedbackDecision Plan(double? proposed, string message, double? suggestedTempo = null, double? proposedTempo = null, bool lobbySessionOnly = false)
        {
            if (backupReason is not null)
                message = $"Backup timing used. {backupReason.Description} {message}";
            if (opening?.PostFade == true && !message.StartsWith("Post fade", StringComparison.Ordinal))
                message = "Post fade. " + message;
            if (policy.Limits)
            {
                var before = (proposed, proposedTempo, movingNext, minimalGreenNext);
                proposed = _guard.Limit(policy, "timing", currentTiming, proposed);
                proposedTempo = _guard.Limit(policy, "tempo", active.TempoCorrectionMs, proposedTempo);
                movingNext = _guard.Limit(policy, "move:" + variant, shotTiming, movingNext);
                minimalGreenNext = _guard.Limit(policy, "minimal:" + variant, shotTiming, minimalGreenNext);
                if (before != (proposed, proposedTempo, movingNext, minimalGreenNext))
                {
                    message = "Auto-Tune adjustment limited by the shot profile.";
                    heldNotice = message;
                    if (lobbySessionOnly) _lobbyLatencyBiasMs = (proposed ?? currentTiming) - savedTiming;
                }
            }
            bool saveTiming = !lobbySessionOnly && (proposed.HasValue || proposedTempo.HasValue || saveGroup);
            NbaTimingPreset? projection = null;
            if (!lobbySessionOnly && proposed is { } next && evidence is not null)
            {
                projection = evidence.Timing.Project(latestReceipt, next, movingNext, minimalGreenNext, shareMatch);
                if (!projection.Valid || !context.CanAdjust(next))
                {
                    projection = null;
                    movingNext = minimalGreenNext = proposed = null;
                    saveTiming = false;
                    message = "The combined timing could not be stored. Timing held.";
                    heldNotice = message;
                }
            }
            else if (!lobbySessionOnly && (movingNext.HasValue || minimalGreenNext.HasValue))
                evidence!.Timing.Applied(latestReceipt, currentTiming, movingNext, minimalGreenNext);
            bool published = false;
            JsonElement? Accepted()
            {
                if (projection is null || proposed is not { } shared) return null;
                evidence!.Timing.PublishTiming(latestReceipt, shared, projection);
                published = true;
                if (!meterSettings.VariedStroke && activeModeId is not null && profile?.MeterTimingDirectory is { } dir)
                    new Nba2K27ShotProfileStore(dir).RecordModeTiming(activeModeId, meterSettings.ShotGroupKey(profile, active), shared);
                bool hasPresets = projection is not { Moving: null, MinimalGreen: null, Variants: null };
                if (!hasPresets && activeModeId is null) return null;
                var updated = hasPresets ? meterSettings.WithTimingPreset(latestReceipt.ConfigurationKey, projection) : meterSettings;
                if (activeModeId is not null && profile is not null && hasPresets)
                {
                    string groupKey = meterSettings.ShotGroupKey(profile, active);
                    var deltas = NbaShotTiming.ExtractGroupDeltas(projection, shared,
                        meterSettings.ShotGroupDeltas?.GetValueOrDefault(groupKey));
                    if (deltas.Count > 0) updated = updated.WithShotGroupDeltas(groupKey, deltas);
                }
                return !hasPresets && updated == meterSettings ? null : updated.Export();
            }
            return new(proposed, message, (applied, status) =>
            {
                if (projection is not null && !published)
                    movingNext = minimalGreenNext = null;
                var minimalHistory = _minimalGreen;
                double minimalOffset;
                if (minimalGreen && opening is not null && evidence is not null)
                {
                    minimalHistory = history;
                    minimalOffset = evidence.Timing.Offset(opening, latestReceipt.ConfigurationKey);
                }
                else if (opening?.Competitive == true && evidence is not null)
                {
                    if (!_groupHistories.TryGetValue(NbaShotTiming.MatchMinimal, out minimalHistory))
                        _groupHistories[NbaShotTiming.MatchMinimal] = minimalHistory = new(true);
                    minimalOffset = evidence.Timing.LaneOffset(latestReceipt.SessionGeneration,
                        latestReceipt.ConfigurationKey, NbaShotTiming.MatchMinimal);
                }
                else minimalOffset = evidence?.Timing.MinimalGreenOffset(latestReceipt.SessionGeneration,
                    latestReceipt.ConfigurationKey) ?? NbaShotTiming.MinimalGreenSeedMs;
                double minimal = applied + minimalOffset;
                bool timingChanged = applied != currentTiming ||
                    (minimalGreenNext ?? movingNext) is { } groupNext && groupNext != shotTiming;
                if (timingChanged && !review && appliedMissDirection != 0)
                    _sessionMissDirection = ShotFeedbackAnalysis.NextStreak(_sessionMissDirection, appliedMissDirection);
                double appliedTempo = proposedTempo is { } nextT && status == message ? nextT : active.TempoCorrectionMs;
                return BuildOcrEntry(context, read, latestReceipt,
                    expectedPreAnchorMs, actualPreAnchorMs, strokeClamped, currentTiming, applied,
                    active.TempoCorrectionMs, appliedTempo, status, finish, calculation, observations, adjustmentMethod, effectiveTiming,
                    evidence?.Adjustment(moving, minimalGreen, variant) ?? 0, backupDelta, moving, opening, offset, movingNext, minimalGreenNext,
                    learningBlocked is null, suggestedTempo, savedTiming, saveTiming, history.VerifiedTops, timingChanged, autoAdjust,
                    _standing.Snapshot(latestReceipt.SessionGeneration, applied, required),
                    minimalHistory.Snapshot(latestReceipt.SessionGeneration, minimal, required), response, confirmedMagnitude,
                    history.BaselineFinishes, bracketDecision, review, variation, _lobbyLatencyBiasMs, activeModeId, opening?.Gather?.Contest == true,
                    backupReason);
            }) { SessionOnly = lobbySessionOnly || !saveTiming, ProposedTempoCorrectionMs = proposedTempo, AcceptTimingSettings = lobbySessionOnly || projection is null ? null : Accepted, Notify = review ? null : Notice };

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
                double before = isolated ? shotTiming : currentTiming;
                double after = !isolated ? applied : projection is not null && !published ? before : minimalGreenNext ?? movingNext ?? before;
                bool backup = latestReceipt.UsedTimingBackup;
                // Studio replaces the message when it could not apply or save the change.
                bool problem = status != message;
                bool adjusted = problem || (backup ? backupDelta != 0 : after != before);
                if (!(profile?.ShotNotices ?? new()).Wants(read.Timing == "excellent", adjusted)) return null;
                string lead = (isolated ? GroupName() + " shot. " : "") + NbaShotNotices.Result(grade, finish) + ". ";
                if (problem || backup) return lead + status;
                if (adjusted) return lead + NbaShotNotices.Change(before, after);
                if (!autoAdjust) return lead + "Auto-tuning is off. " + NbaShotNotices.Held(after);
                return lead + (learningBlocked ?? heldNotice ?? status);
            }
        }
    }

    private static object BuildOcrEntry(FeedbackContext context, OcrFeedbackRead read, VisionActionReceipt receipt,
        double? expectedPreAnchorMs, double? actualPreAnchorMs, bool strokeClamped,
        double prevCorr, double nextCorr, double prevTempo, double nextTempo, string message,
        NbaMeterFinish? finish, NbaLiveTiming.FillAdjustment? calculation, NbaLiveTiming.Evidence observations,
        string? adjustmentMethod, string effectiveTiming, double backupAdjustmentMs, double backupDeltaMs,
        bool moving, NbaShotTiming.Attempt? opening, double offset, double? movingNext, double? minimalGreenNext,
        bool qualified, double? suggestedPracticeTempoMs, double savedTiming, bool timingSaveRequested, int verifiedTops,
        bool timingChanged, bool autoTuneEnabled, TimingStatus normalTiming, TimingStatus minimalGreenTiming,
        NbaReleaseEstimate? releaseResponse, double? confirmedMagnitude, int baselineFinishes, string? bracketDecision, bool manualReview,
        NbaShotVariation variation, double lobbyLatencyBiasMs, string? gameMode, bool contested, NbaBackupReason? backupReason) => new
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
        receipt.SessionGeneration, receipt.ConfigurationKey, normalTiming, minimalGreenTiming,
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
        baseOffsetMs = savedTiming, lobbyLatencyBiasMs, lobbySyncApplied = adjustmentMethod == "lobbyLatencySync",
        verifiedTops, baselineFinishes, settledNearRim = finish?.SettledNearRim,
        startingCorrectionMs = opening?.StartingCorrectionMs, bracketDecision, timingSaveRequested,
        receipt.DecoderRecoveryMs, receipt.StreamDelayAdjustmentMs, receipt.StreamDelayChanging,
        combinedCorrectionMs = receipt.UsedTimingBackup ? (double?)null :
            receipt.CorrectionMs + offset + receipt.DecoderRecoveryMs - receipt.StreamDelayAdjustmentMs,
        forecastTargetFromPressMs = receipt is { TriggerSample: { } trigger, ForecastTargetTimestamp: { } forecast }
            ? Stopwatch.GetElapsedTime(trigger.Timestamp, forecast).TotalMilliseconds - offset : (double?)null,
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
        calibrationGroup = opening?.Lane,
        forecastGroup = opening?.ForecastGroup ?? (moving ? "moving" : "stationary"),
        poseGroup = opening?.PostFade == true ? null : opening?.Variant, gatherPose = opening?.Gather, poseOptions = opening?.Pose,
        poseLabelVerified = !manualReview && opening is { PostFade: false, Gather.Reliable: true } && qualified && read.Disposition is null &&
            read.ShotType == "rhythm" && !strokeClamped && !receipt.UsedCaptureGapTiming && !receipt.UsedTimingBackup &&
            receipt.EligibleForFeedback && receipt.Outcome == VisionActionOutcome.Completed && receipt.StreamTelemetry?.CanAdapt == true &&
            context.CanAdjust(receipt.CorrectionMs + offset) && finish is { Samples: >= 6 } &&
            effectiveTiming is "excellent" or "early" or "late" or "slightlyEarly" or "slightlyLate",
        greenRatio = opening?.GreenRatio, greenRatioSamples = opening?.Ratios ?? [],
        greenRatioThreshold = NbaShotTiming.GreenThreshold,
        greenEvidence = opening?.GreenEvidence.ToString(), greenRatioMargin = opening?.GreenMargin,
        movementOffsetMs = (moving || opening?.Variant is not null) && opening?.MinimalGreen != true ? offset : 0,
        minimalGreenOffsetMs = opening?.MinimalGreen == true ? offset : 0,
        effectiveCorrectionMs = receipt.CorrectionMs + offset, nextMovingCorrectionMs = movingNext,
        sharedDeltaMs = nextCorr - prevCorr,
        nextGroupOffsetMs = (minimalGreenNext ?? movingNext) - nextCorr,
        nextMinimalGreenCorrectionMs = minimalGreenNext, minimalGreenDeltaMs = minimalGreenNext - (receipt.CorrectionMs + offset),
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
        suggestedPracticeTempoMs, message
    };
}
