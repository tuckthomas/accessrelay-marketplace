using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Causal meter progression; the protruding, input-driven tempo tick is never the clock.</summary>
internal sealed class NbaMeterPredictor(Nba2K27ShotProfile profile, NbaMeterSettings configuration, VisionSettings settings,
    INbaMeterDetector? detector = null) : IVisionClassifiedPredictor, IVisionCaptureGapTiming, IVisionPosePredictor
{
    private readonly INbaMeterDetector _detector = FollowName(detector ?? NbaMeterDetectorFactory.Create(configuration), profile, settings);
    internal const string Searching = "Searching for the shot meter.";
    internal const string UncertainMatch = "Waiting for a clearer view of the shot meter.";
    internal const string LostMatch = "Could not confirm the shot meter's position. Return to neutral.";
    private readonly NbaMeterEndpoint _endpoint = new(profile.MeterEvidence);
    private long _landmark, _earlyLandmark, _halfLandmark, _lastSequence;
    private readonly NbaMeterSweepTiming _standingSweeps = new(configuration.TargetProgress);
    private readonly NbaMeterSweepTiming _movingSweeps = new(configuration.TargetProgress);
    private readonly NbaMeterSweepTiming _minimalGreenSweeps = new(configuration.TargetProgress);
    private readonly NbaMeterSweepTiming _postFadeSweeps = new(configuration.TargetProgress);
    private readonly NbaMeterSweepTiming _matchPostFadeSweeps = new(configuration.TargetProgress);
    private readonly Dictionary<string, NbaMeterSweepTiming> _groupSweeps = [];
    private readonly NbaPoseGather _gather = new();
    private readonly NbaPoseOptions _initialPose = configuration.PoseOptions;
    private NbaPoseOptions NextPose => profile.MeterEvidence.Timing.PoseOptions ?? _initialPose;
    public bool PoseDetectionEnabled => (_opening?.Pose ?? NextPose).Enabled;
    public VisionCaptureModelSet PoseModels => Nba2K27AutomaticCapture.Models;
    public VisionPoseRequest? PoseRequest { get; private set; }
    public VisionPoseRequest? SceneFocus { get; private set; }
    private NbaMeterSweepTiming _sweepTiming
    {
        get
        {
            if (_opening is { PostFade: true } fade)
                return fade.Competitive ? _matchPostFadeSweeps : _postFadeSweeps;
            if (_opening?.Lane is not { } lane)
                return _opening?.MinimalGreen == true ? _minimalGreenSweeps : _moving ? _movingSweeps : _standingSweeps;
            if (!_groupSweeps.TryGetValue(lane, out var timing))
                _groupSweeps[lane] = timing = new(configuration.TargetProgress);
            return timing;
        }
    }
    private static INbaMeterDetector FollowName(INbaMeterDetector detector, Nba2K27ShotProfile profile, VisionSettings settings)
    {
        var names = profile.MeterEvidence.Names;
        names.Select(profile.PlayerLabel(settings), profile.MeterTimingDirectory);
        detector.Names = new(names);
        return detector;
    }

    private NbaShotTiming.Attempt? _opening;
    private readonly NbaMeterTimingStore? _timingStore = profile.MeterTimingDirectory is { } directory
        ? new(directory, profile.Id, configuration.TuningContextKey(profile, settings),
            configuration.ShotMeterGraphic, configuration.ShotMeterSize, configuration.ShotMeterPlacement, profile.CameraView)
        : null;
    private readonly string _paceKey = profile.ConfigurationFingerprint + ":" + configuration.ShotMeterGraphic;
    private readonly (double Time, double Progress)[] _history = new (double, double)[NbaMeterForecast.HistoryCapacity];
    private readonly double[] _clockOffsets = new double[NbaMeterForecast.HistoryCapacity];
    private int RecentCount => Math.Min(_count, NbaMeterForecast.RecentSamples);
    private ReadOnlySpan<(double Time, double Progress)> Recent => _history.AsSpan(_count - RecentCount, RecentCount);
    private bool _usingSourcePts;
    private double _lastPtsMs, _lastCaptureSampleMs;
    private int _count, _width, _height;
    private long _holdStart, _hostHoldStart, _lastCapture, _lastDetection, _hostShotToken, _generation = -1;
    private double _bestUncertainty = double.PositiveInfinity, _bestLimit, _bestConfidence;
    private string? _attemptFailure, _timingLimit, _firstShortForecast;
    private const double RailOnlyGraceMs = 40;
    private const double IdentityGraceMs = 70;
    private const double MinimumVelocityWindowMs = 58;
    private const double MaximumForecastTauMs = 550;
    private const double EarlyHorizonMs = 175;
    private bool UseSweepTemplates => configuration.TargetProgress <= .85;
    private double MissedTargetProgress => Math.Min(configuration.TargetProgress, .82);
    private bool _held, _forecasted, _awaitingStrokeConfirmation, _strokeAnchored;
    private bool _moving;
    private bool _checkingPostFade;
    private long _lastForecast;
    private double? _riseRate;
    private bool _backupOffered, _riseReversed;
    private bool _acquired;
    private bool _curvedMeter;
    private bool _sawPreShotClear;
    private NbaMeterDetector.Measurement? _last;
    public string Name => "Meter geometry";
    public VisionColorRules ColorRules { get; } = new(
        NbaMeterDetector.Hue(configuration.TargetRed, configuration.TargetGreen, configuration.TargetBlue),
        configuration.ColorToleranceDegrees, 100, 40, 148, configuration.ShotMeterGraphic == "Arrow 2" ? 24 : 22,
        115, 85, 65, 0, 60);
    public VisionControllerAction Action { get; } = configuration.Action(profile, settings);
    public bool CanArm => profile.UsesShotMeter && _width > 0 && _height > 0;
    public string Status => CanArm ? "Meter detection is ready." : "Waiting for a live frame.";
    public double MaximumGapMs { get; private set; } = IdentityGraceMs;

    private long? Backup(VisionSignalContext context, out bool aligned)
    {
        aligned = false;
        bool sameShot = context.ShotToken == _hostShotToken;
        if (Action.Kind != VisionActionKind.RightStickStroke || !Action.UsesAssignedTrigger ||
            context.ShotToken <= 0 || sameShot && (_riseReversed || _attemptFailure is not null)) return null;
        // Do not start a normal backup while the LT-held rise is unresolved,
        // including a capture gap before the first frame for this press.
        if (sameShot ? _checkingPostFade : configuration.TargetProgress == NbaMeterSweepTiming.PostFadeTarget &&
            NbaShotTiming.LeftTriggerAtPress(context)) return null;
        return profile.MeterEvidence.Backup(context, Action.ConfigurationKey,
            sameShot ? _landmark : 0, sameShot ? _earlyLandmark : 0, out aligned);
    }

    public long? OnCaptureGap(VisionSignalContext context)
    {
        long? anchor = Backup(context, out _);
        // A gap breaks visual identity, not the learned scale or an already
        // scheduled controller deadline. Never carry the old fill across it.
        ClearAttempt();
        _endpoint.Reset();
        _held = false;
        _holdStart = _hostHoldStart = 0;
        return anchor;
    }

    public VisionSignalObservation Observe(ReadOnlySpan<byte> bgra, int width, int height, int stride,
        long sequence, long generation, long captureTicks, VisionSignalContext context)
        => ObservePixels(bgra, width, height, stride, sequence, generation, captureTicks, context);

    public VisionSignalObservation ObserveClassified(IVisionClassifiedFrame frame, int width, int height,
        long sequence, long generation, long captureTicks, VisionSignalContext context)
        => ObservePixels(new MeterPixels(frame, width, height), width, height, checked(width * 4),
            sequence, generation, captureTicks, context);

    private VisionSignalObservation ObservePixels(MeterPixels bgra, int width, int height, int stride,
        long sequence, long generation, long captureTicks, VisionSignalContext context)
    {
        long began = Stopwatch.GetTimestamp();
        PoseRequest = SceneFocus = null;
        if (width <= 0 || height <= 0 || stride < width * 4 || bgra.Length < checked(stride * height))
            throw new InvalidDataException("The meter predictor needs a complete BGRA frame.");
        if (_generation != generation || _width != width || _height != height)
        {
            Reset();
            _generation = generation;
            _width = width;
            _height = height;
            profile.MeterEvidence.Pace.Open(profile.MeterTimingDirectory, profile.Id, _paceKey);
            if (_timingStore is not null)
            {
                _standingSweeps.Restore(_timingStore.Load(width, height, out var rails, out var moving, out var minimalGreen,
                    out var postFade, out var matchPostFade));
                if (_standingSweeps.CompletedSweeps < 2)
                    _standingSweeps.SeedBaseline(_timingStore.LoadBaseline(width, height, profile, configuration, settings));
                _movingSweeps.Restore(moving);
                _minimalGreenSweeps.Restore(minimalGreen);
                _postFadeSweeps.Restore(postFade);
                _matchPostFadeSweeps.Restore(matchPostFade);
                foreach (var (name, curves) in _timingStore.LoadGroups(width, height))
                    (_groupSweeps[name] = new(configuration.TargetProgress)).Restore(curves);
                _detector.RestoreRails(rails);
            }
        }
        bool freshInput = context.InputTimestamp > 0 && captureTicks - context.InputTimestamp < Stopwatch.Frequency / 10
            && context.InputTimestamp - captureTicks < Stopwatch.Frequency / 10;
        if (!freshInput) return Fail("Physical input timing is stale or unavailable. Return to neutral.");
        if (!_endpoint.Active && _last is { } tracked && context.StrokeAnchorTimestamp > 0 &&
            context.ShotToken == _hostShotToken)
            _endpoint.Begin(context, tracked, _landmark, _earlyLandmark, Recent, _halfLandmark);
        if (context.StrokeAnchorTimestamp > 0 && context.ShotToken == _hostShotToken)
            _strokeAnchored = true;
        if (_strokeAnchored) LearnPace();
        _endpoint.Observe(_detector, bgra, width, height, stride, captureTicks, context);
        bool assigned = Action.UsesAssignedTrigger;
        bool hasControllerAction = !string.IsNullOrEmpty(Action.ControllerActionPluginId);
        bool tap = context.Armed && Action.ContinueAfterTriggerRelease;
        // Finish measuring the same sweep if its target arrives after the host completed a tap.
        if (tap && context.Physical.HasValue && context.ShotToken == 0 && _hostShotToken > 0 &&
            _forecasted && _acquired && !_sweepTiming.Finished && captureTicks > _lastCapture &&
            (captureTicks - _lastCapture) * 1000d / Stopwatch.Frequency <= settings.EstimatedVideoDelayMs + IdentityGraceMs)
        {
            var tail = _detector.Detect(bgra, width, height, stride, captureTicks);
            _sweepTiming.Observe(tail, _detector.Ambiguous, captureTicks * 1000d / Stopwatch.Frequency, true);
            return Observation("Controller action ended. Finishing the meter measurement.");
        }
        bool held = context.Physical is { } input && (tap ? context.ShotToken > 0 :
            configuration.InputMode == "rhythm"
                ? (context.VirtualTriggerHeld
                    || (context.AssignedTriggerMask != 0
                        ? (ControlMap.PressedMask(input, context.HeldPaddles) & context.AssignedTriggerMask) != 0
                        : hasControllerAction
                            ? (context.HoldStartedTimestamp > 0 || context.ShotToken > 0)
                            : Action.IsTriggerHeld(input, context.HeldPaddles)))
                : (input.Buttons & (ushort)settings.ShootButton) != 0);
        if (!held)
        {
            bool invalid = _forecasted;
            if (_hostShotToken > 0 && !_strokeAnchored) _sweepTiming.ResolveUnstroked();
            ClearAttempt(); _held = false; _holdStart = _hostHoldStart = 0;
            if (_detector.Names is { } idleNames) idleNames.DuringShot = false;
            if (context.Armed && context.Physical.HasValue)
                _detector.ObserveIndicator(bgra, width, height, stride, captureTicks);
            if (_detector.PlayerIndicator is { } mark) SceneFocus = NbaPlayerScene.Focus(mark, captureTicks);
            return Observation(assigned ? "Waiting for your assigned shot control." : "Waiting for your shoot hold.", invalidate: invalid);
        }
        long transition = tap ? context.ShotStartedTimestamp : context.HoldStartedTimestamp;
        long physicalStart = transition > 0 && transition <= context.InputTimestamp ? transition : 0;
        // A release/repress between video frames is still a new physical attempt.
        if (!_held || (physicalStart > 0 && _hostHoldStart > 0 && physicalStart != _hostHoldStart))
        {
            if (_hostShotToken > 0 && !_strokeAnchored) _sweepTiming.ResolveUnstroked();
            ClearAttempt();
            _holdStart = physicalStart > 0 ? physicalStart : captureTicks;
            _hostHoldStart = physicalStart;
            _held = true;
        }
        else if (physicalStart > 0 && _hostHoldStart == 0) _holdStart = _hostHoldStart = physicalStart;
        if (context.Armed && physicalStart == 0)
            return Fail("Shot trigger timing is unavailable. Release the trigger before the next attempt.");
        bool actionEnded = _hostShotToken > 0 && context.ShotToken == 0;
        if (context.ShotToken > 0 && context.ShotToken != _hostShotToken)
        {
            _hostShotToken = context.ShotToken;
            _halfLandmark = 0;
            _moving = Action.Kind == VisionActionKind.RightStickStroke && NbaShotTiming.Moving(context.TriggerSample);
            var timing = profile.MeterEvidence.Timing;
            ResolveSweeps();
            bool measureGreen = context.Armed &&
                Action.Kind == VisionActionKind.RightStickStroke && _detector is NbaMeterDetector;
            _opening = timing.Begin(context, Action.ConfigurationKey, _moving, measureGreen,
                scoreboard: profile.IsOnline && measureGreen && NbaMatch.Scoreboard(bgra, width, height, stride),
                online: profile.IsOnline, pose: NextPose);
            _moving = _opening.Moving;
            _checkingPostFade = _opening.LeftTriggerHeld && Action.Kind == VisionActionKind.RightStickStroke &&
                assigned && configuration.TargetProgress == NbaMeterSweepTiming.PostFadeTarget;
            if (_moving) _sweepTiming.SeedFrom(_standingSweeps);
            // Even with tuning off, wait for explicit approval before
            // admitting a completed sweep into the learned forecast.
            _sweepTiming.StartShot(timing, context, context.Armed && Action.UsesAssignedTrigger &&
                settings.PluginAssistance.HasValue);
        }
        if (_lastCapture > 0 && (captureTicks <= _lastCapture || (captureTicks - _lastCapture) * 1000d / Stopwatch.Frequency > 70))
            return Fail("Frame cadence broke. Return to neutral before the next attempt.");
        bool adjacent = _lastDetection == _lastCapture && sequence == _lastSequence + 1;
        _lastSequence = sequence;
        _lastCapture = captureTicks;
        double heldMs = Math.Max(0, (captureTicks - _holdStart) * 1000d / Stopwatch.Frequency);
        if (_detector.Names is { } names) names.DuringShot = true;
        if (!_acquired && context.Armed && _attemptFailure is null)
            _detector.ObserveIndicator(bgra, width, height, stride, captureTicks);
        if (captureTicks >= _holdStart && heldMs <= settings.MaximumShotDurationMs &&
            _attemptFailure is null && !_acquired && context.Armed && _opening is { Pose.Enabled: true } poseShot && assigned &&
            Action.Kind == VisionActionKind.RightStickStroke && context.StrokeAnchorTimestamp == 0)
        {
            var mark = _detector.PlayerIndicator;
            if (!_gather.Locked)
            {
                _gather.Observe(context, captureTicks, width, height, mark);
                if (heldMs >= NbaPoseGather.WindowMs) LockGather();
                else PoseRequest = new(NbaPoseGather.ModelCrop(mark), _holdStart + Stopwatch.Frequency * NbaPoseGather.WindowMs / 1000)
                    { Subject = mark is { } point ? new(point.X, point.Y) : null };
            }
            if (poseShot.Pose.MeterSearch) _detector.Prioritize(_gather.Area(captureTicks, mark));
        }
        if (captureTicks < _holdStart || heldMs < Action.HoldQualificationMs)
            return Observation(tap ? "Waiting for a frame captured after the shot started." : "Qualifying the shot trigger hold.");
        if (heldMs > settings.MaximumShotDurationMs) return Fail("Shot expired. Release the shot trigger before the next shot.");
        if (_attemptFailure is { } failure) return Observation(failure, invalidate: true);
        bool anchored = context.StrokeAnchorTimestamp > 0 && captureTicks >= context.StrokeAnchorTimestamp;
        var measured = _detector.Detect(bgra, width, height, stride, captureTicks);
        double sampleMs = captureTicks * 1000d / Stopwatch.Frequency;
        if (actionEnded)
        {
            // A valid, already-identified sweep can finish teaching after local output ends.
            if (_acquired)
            {
                _sweepTiming.Observe(measured, _detector.Ambiguous, sampleMs, true);
                if (!_strokeAnchored) _sweepTiming.ResolveUnstroked();
            }
            return Observation("Controller action ended. Check controller status and return to neutral.");
        }
        // A missing frame can finish processing during the first output report.
        // Never issue a replacement unless the host confirms that motion began.
        if (_awaitingStrokeConfirmation && context.StrokeAnchorTimestamp == 0)
            return Fail("Meter tracking was lost before the stroke started. Return to neutral.");
        _awaitingStrokeConfirmation = false;
        double acquisition = _moving || _checkingPostFade || _opening?.LeftTriggerHeld == true ? Math.Max(1500, configuration.AcquisitionWindowMs) : configuration.AcquisitionWindowMs;
        if (!_acquired && heldMs > acquisition + settings.EstimatedVideoDelayMs)
            return Fail("No new meter appeared inside the input acquisition window. Return to neutral.");
        if (_detector.Ambiguous)
        {
            _sweepTiming.Observe(null, true, sampleMs, _acquired || _forecasted);
            if (!_acquired && !_forecasted) return Observation(UncertainMatch);
            if (_forecasted && Action.Kind == VisionActionKind.RightStickStroke && anchored)
                return ContinueStroke("Meter temporarily unclear after stroke start; finishing the committed stroke.");
            if (_last is not { } uncertain || !CanRestartSearch(uncertain)) return Fail(LostMatch);
            // One unclear frame keeps an established rise. A weak or expired one starts over.
            if (uncertain.Score < .78 && _count <= 2 ||
                (captureTicks - _lastDetection) * 1000d / Stopwatch.Frequency > IdentityGraceMs) RestartSearch();
            return Observation(UncertainMatch);
        }
        if (_last is { MeasuredFill:true } && measured is { MeasuredFill:false }) measured=null;
        if (measured is not { } meter)
        {
            if (_acquired && _last is { MeasuredFill: true } && _detector.HasRailIdentity &&
                (captureTicks - _lastDetection) * 1000d / Stopwatch.Frequency <= Math.Min(RailOnlyGraceMs, settings.MaximumFrameAgeMs))
                return Observation("Meter rails tracked; waiting for a measured fill edge.");
            if (_forecasted && Action.Kind == VisionActionKind.RightStickStroke)
            {
                // Measure the whole gap from the last forecasted rise. Missing
                // readings never refresh its capture time or stroke deadline.
                if (context.StrokeAnchorTimestamp == 0 && !_riseReversed &&
                    _last is { MeasuredFill: true } edge && edge.Score >= settings.MinimumConfidence &&
                    // A fresh measured rise after a valid forecast may be too uncertain
                    // to replace it. Keep the original deadline without extending its age.
                    _lastForecast > 0 && _lastForecast <= _lastDetection && _count >= 2 &&
                    edge.Progress - _history[_count - 2].Progress >= 1 / edge.Height &&
                    (captureTicks - _lastForecast) * 1000d / Stopwatch.Frequency <= Math.Min(IdentityGraceMs, settings.MaximumFrameAgeMs))
                    return Observation("Waiting for the rising meter. Keeping the existing stroke deadline.");
                // Only the host knows whether motion began while Detect was running.
                _awaitingStrokeConfirmation = context.StrokeAnchorTimestamp == 0;
                return ContinueStroke("Meter temporarily missing. Only an already-started stroke may finish.");
            }
            if (_forecasted) return Fail("Meter tracking was lost before the timing anchor. Return to neutral.");
            if (_last is not { MeasuredFill:true }) _count = 0;
            if (!_acquired) _sawPreShotClear = true;
            if (_last is { } missedLast && (captureTicks - _lastDetection) * 1000d / Stopwatch.Frequency > IdentityGraceMs)
            {
                if (!CanRestartSearch(missedLast))
                    return Fail("Meter identity expired while detection was missing. Return to neutral.");
                RestartSearch();
            }
            return Observation(_last is null ? Searching
                : "Meter temporarily missing; retaining identity without a timing forecast.");
        }
        if (_last is { } staleLast && (captureTicks - _lastDetection) * 1000d / Stopwatch.Frequency > IdentityGraceMs)
        {
            if (!CanRestartSearch(staleLast))
                return Fail("Meter identity expired before reacquisition. Return to neutral.", meter);
            RestartSearch();
        }
        bool PriorFill() => meter.Progress >= .70 || (meter.Progress > .5 && !_sawPreShotClear)
            || (heldMs < 250 && meter.Progress + 1 / Math.Max(1, meter.TravelPx) >= Math.Min(.5, configuration.TargetProgress / 2));
        if (!_acquired && PriorFill())
        {
            _detector.Reset();
            return Observation("Waiting for a new meter after the previous shot.");
        }
        if (_last is null && meter.Progress <= .03)
        {
            _sawPreShotClear = true;
            return Observation("Meter outline seen; waiting for the interior fill to advance.", meter);
        }
        if (_last is { } previous)
        {
            bool posJump = !meter.ConfirmedRelocation && (Math.Abs(meter.TargetX - previous.TargetX) > width * .12 ||
                Math.Abs(meter.TargetY - previous.TargetY) > height * .15);
            double scale = meter.Height / previous.Height;
            bool badScale = scale is < .7 or > 1.4;
            bool backward = meter.Progress < previous.Progress - .12;
            // A resolved downward edge contradicts the rising sweep used to schedule this stroke.
            // Withdraw it while the paddle still owns down. Any replacement must qualify anew.
            if ((_forecasted || _backupOffered) && context.StrokeAnchorTimestamp == 0 && previous.MeasuredFill && meter.MeasuredFill
                && !posJump && !badScale && !backward
                && previous.Progress - meter.Progress > Math.Max(.015, 2 / meter.TravelPx))
            {
                _forecasted = _backupOffered = false; _count = 0;
                _riseReversed = true;
                _riseRate = null;
                _halfLandmark = 0;
                _sweepTiming.BeginHold(learn: false);
                _last = meter; _lastDetection = captureTicks;
                _timingLimit = "The measured fill reversed before stroke start. The pending forecast was withdrawn.";
                return Observation(_timingLimit, meter) with { WithdrawPendingForecast = true };
            }
            if (!previous.MeasuredFill && meter.MeasuredFill && !_forecasted && context.StrokeAnchorTimestamp == 0
                && !posJump && !badScale)
            {
                // The outline and the measured strip use different rail lengths. Keep tracking the
                // same meter, but fit its rise from the first directly measured edge.
                _sweepTiming.BeginHold(useOpeningCrossing: true);
                _count = 0;
                _usingSourcePts = false;
                _lastPtsMs = _lastCaptureSampleMs = 0;
                _curvedMeter = false;
                _bestConfidence = 0;
                _bestUncertainty = double.PositiveInfinity;
                _timingLimit = _firstShortForecast = null;
            }
            else if (posJump || badScale || backward)
            {
                if (CanRestartSearch(previous))
                {
                    RestartSearch();
                    if (meter.Score < .80)
                        return Observation(Searching);
                    if (PriorFill())
                        return Observation("Waiting for a newly appearing meter, rather than a prior shot's result.");
                }
                else if (posJump)
                    return Fail("Meter position jumped outside the tracked region. Return to neutral.", meter);
                else if (badScale)
                    return Fail($"Meter scale changed to {scale:F2} times its previous height. Return to neutral.", meter);
                else
                    return Fail($"Meter fill moved backward by {(previous.Progress - meter.Progress) * 100:F1} percentage points. Return to neutral.", meter);
            }
        }
        if (!_gather.Locked && _opening is { Pose.Enabled: true }) LockGather();
        if (_opening is { AwaitingGreen: true } shot && !_forecasted && !_backupOffered &&
            meter.MeasuredFill && meter.Progress >= .08 && meter.Score >= Math.Max(.65, settings.MinimumConfidence) &&
            _detector is NbaMeterDetector curve && curve.OpeningGreen(bgra, width, height, stride, meter) is { } ratio)
        {
            var currentSweep = _sweepTiming;
            _opening = profile.MeterEvidence.Timing.ObserveGreen(shot, Action.ConfigurationKey, ratio, meter.Progress, width, height);
            if (!ReferenceEquals(currentSweep, _sweepTiming))
            {
                _sweepTiming.SeedFrom(_standingSweeps);
                _sweepTiming.AdoptOpening(currentSweep);
            }
        }
        // A gray meter requires confirmation on a second frame. Keep the
        // first sample in the fit once it has passed that check.
        if (!_forecasted && _count == 0 && _last is not { MeasuredFill: true } && meter.InferredCap &&
            _detector is NbaMeterDetector { ConfirmedGrayOpening: { } opening } &&
            opening.Ticks >= _holdStart && opening.Ticks < captureTicks &&
            (captureTicks - opening.Ticks) * 1000d / Stopwatch.Frequency <= IdentityGraceMs &&
            opening.Meter.Score >= settings.MinimumConfidence && opening.Meter.Progress > .03 &&
            opening.Meter.Progress < meter.Progress)
        {
            double openingMs = opening.Ticks * 1000d / Stopwatch.Frequency;
            _sweepTiming.BeginHold(useOpeningCrossing: true);
            _sweepTiming.Observe(opening.Meter, false, openingMs, true);
            _history[_count++] = (openingMs, opening.Meter.Progress);
            _last = opening.Meter;
            _lastDetection = opening.Ticks;
        }
        if (!_acquired) _detector.Prioritize(null);
        _acquired = true;
        bool measuredRise = false;
        // Align fallback to the same rising fill level when the gather or
        // catch animation took a different amount of time on this shot.
        if (meter.MeasuredFill && meter.Score >= settings.MinimumConfidence &&
            _last is { MeasuredFill: true } before && before.Score >= settings.MinimumConfidence &&
            _lastDetection >= _holdStart && meter.Progress > before.Progress)
        {
            measuredRise = true;
            long Crossing(double level) => before.Progress < level && meter.Progress >= level
                ? _lastDetection + (long)Math.Round((captureTicks - _lastDetection) *
                    (level - before.Progress) / (meter.Progress - before.Progress)) : 0;
            if (_earlyLandmark == 0) _earlyLandmark = Crossing(configuration.TargetProgress * .20);
            if (_landmark == 0) _landmark = Crossing(configuration.TargetProgress * .40);
            // Mid-stroke samples bypass the forecast history. Retain a real
            // halfway crossing for calibration without feeding that fit.
            if (_halfLandmark == 0 && adjacent && Stopwatch.GetElapsedTime(_lastDetection, captureTicks).TotalMilliseconds <= 42)
            {
                _halfLandmark = Crossing(.5);
                if (_halfLandmark > 0) _endpoint.ObserveHalf(context, _halfLandmark);
            }
        }
        var activeSweep = _sweepTiming;
        var sweep = activeSweep.Observe(meter, false, sampleMs, true, canRestartRise: !_forecasted && context.StrokeAnchorTimestamp == 0);
        if (_checkingPostFade && _opening is { } candidate && !_forecasted && !_backupOffered &&
            context.StrokeAnchorTimestamp == 0 && meter.MeasuredFill && meter.Score >= Math.Max(.65, settings.MinimumConfidence) &&
            activeSweep.IsPostFadeOpening(meter.Progress) is { } fade)
        {
            _checkingPostFade = false;
            if (fade)
            {
                _opening = profile.MeterEvidence.Timing.LockPostFade(candidate, Action.ConfigurationKey);
                _moving = _opening.Moving;
                sweep = _sweepTiming.AdoptPostFade(activeSweep, meter, sampleMs);
            }
        }
        // A tap owns down even if the user has already released the control. Once two
        // measured edges confirm a missed target, return to neutral immediately so
        // feedback can be attributed while the result is still on screen.
        if (tap && Action.Kind == VisionActionKind.RightStickStroke && !_forecasted &&
            context.StrokeAnchorTimestamp == 0 && _count >= 4 && _last is { MeasuredFill: true } prior &&
            meter.MeasuredFill && prior.Score >= settings.MinimumConfidence && meter.Score >= settings.MinimumConfidence &&
            prior.Progress >= MissedTargetProgress && meter.Progress >= MissedTargetProgress)
        {
            if (!_strokeAnchored) _sweepTiming.ResolveUnstroked();
            _timingLimit ??= _firstShortForecast;
            return Fail("The meter passed the target before a full stroke could be scheduled.", meter);
        }
        if (Math.Abs(meter.Bow) > 1e-6) _curvedMeter = true;
        _last = meter; _lastDetection = captureTicks;
        if (meter.Progress <= .03) return Observation("Meter acquired; waiting for the interior fill to advance.", meter);
        if (_backupOffered && !_forecasted && context.StrokeAnchorTimestamp > 0)
            return Observation("Backup stroke started. Tracking the finish.", meter);
        // The host exposes the anchor only after motion starts. The visible
        // fill can cross the prediction target before that corrected anchor.
        // Keep measuring the rise without replacing or completing the stroke.
        if (_forecasted && measuredRise && Action.Kind == VisionActionKind.RightStickStroke && context.StrokeAnchorTimestamp > captureTicks)
            return Observation("Tracking the rising meter during the upstroke.", meter);
        // Saturation can finish an actually anchored stroke, but is never a new timing estimate.
        if (_forecasted && anchored && meter.Progress >= .5)
            return ContinueStroke("Meter fill saturated after the timing anchor; finishing the committed stroke.", meter);
        double captureSampleMs = captureTicks * 1000d / Stopwatch.Frequency;
        double? ptsMs = context.SourcePtsNs is >= 0 ? context.SourcePtsNs.Value / 1_000_000d : null;
        if (_count == 0)
        {
            _usingSourcePts = ptsMs.HasValue;
            _lastPtsMs = ptsMs ?? 0;
            _lastCaptureSampleMs = captureSampleMs;
        }
        else if (_usingSourcePts)
        {
            bool validPts = ptsMs is { } p && p > _lastPtsMs &&
                Math.Abs((p - _lastPtsMs) - (captureSampleMs - _lastCaptureSampleMs)) <= 40;
            if (validPts)
            {
                _lastPtsMs = ptsMs!.Value;
                _lastCaptureSampleMs = captureSampleMs;
            }
            else
            {
                for (int i = 0; i < _count; i++)
                    _history[i] = (_history[i].Time + _clockOffsets[i], _history[i].Progress);
                _usingSourcePts = false;
            }
        }
        double historyTime = _usingSourcePts ? ptsMs!.Value : captureSampleMs;
        if (_count == _history.Length)
        {
            Array.Copy(_history, 1, _history, 0, _history.Length - 1);
            Array.Copy(_clockOffsets, 1, _clockOffsets, 0, _clockOffsets.Length - 1);
            _count--;
        }
        _history[_count] = (historyTime, meter.Progress);
        _clockOffsets[_count] = _usingSourcePts ? captureSampleMs - ptsMs!.Value : 0;
        _count++;
        if (_curvedMeter && !UseSweepTemplates && !_strokeAnchored && meter.MeasuredFill && meter.Progress <= .85 &&
            _opening is { LeftTriggerHeld: false })
            _riseRate = NbaMeterForecast.MeasureRate(_history.AsSpan(0, _count), meter.TravelPx) ?? _riseRate;
        if (_checkingPostFade) return Observation("Measuring the opening rise for a possible post fade.", meter);
        if (!UseSweepTemplates) sweep = null;
        double span = Recent[^1].Time - Recent[0].Time;
        bool canFitVelocity = _count >= 4 && span >= MinimumVelocityWindowMs;
        if (_count < 4 || (!canFitVelocity && sweep is null)) return Observation("Measuring the meter's fill velocity.", meter);
        bool beforeStroke = Action.Kind == VisionActionKind.RightStickStroke && context.StrokeAnchorTimestamp == 0;
        bool unscheduled = !_forecasted && beforeStroke;
        var forecast = canFitVelocity ? NbaMeterForecast.Predict(Recent, RecentCount, configuration.TargetProgress,
            _curvedMeter ? meter.TravelPx : meter.Height, _curvedMeter,
            pace: UseSweepTemplates || _opening is not { LeftTriggerHeld: false } ? null : profile.MeterEvidence.Pace.Current) : null;
        // Scheduled strokes still need a fresh forecast at motion start. On a
        // continuous rise, retry a noisy short fit against the longer measured
        // history. ExtendRise requires both estimates to agree within uncertainty.
        double fitLimit = _forecasted && forecast is { Tau: > EarlyHorizonMs }
            ? Math.Min(settings.MaximumUncertaintyMs, NbaMeterForecast.EarlyLimitMs) : settings.MaximumUncertaintyMs;
        if (beforeStroke && (unscheduled || adjacent) && !UseSweepTemplates && _curvedMeter && measuredRise &&
            forecast is { Tau: > 0 and <= MaximumForecastTauMs } && forecast.Uncertainty > fitLimit)
            forecast = NbaMeterForecast.ExtendRise(_history.AsSpan(0, _count), forecast, configuration.TargetProgress, meter.TravelPx);
        if (UseSweepTemplates && sweep is { Tau: >=0 } && (forecast is null || sweep.Uncertainty < forecast.Uncertainty)) forecast=sweep;
        double velocity = forecast?.Velocity ?? 0;
        if (forecast is null)
        {
            if (_forecasted) return Fail("Fill velocity became unreliable before a validated completion. Return to neutral.", meter, velocity);
            if (meter.Progress >= .88 && double.IsFinite(_bestUncertainty)) return UnforecastedCompletion(meter, velocity);
            return Observation("Fill velocity is not yet reliable.", meter, velocity);
        }
        double tau = forecast.Tau, uncertainty = forecast.Uncertainty;
        if (_usingSourcePts && _count >= 3)
        {
            int samples = RecentCount;
            Span<double> sortedOffsets = stackalloc double[samples];
            _clockOffsets.AsSpan(_count - samples, samples).CopyTo(sortedOffsets);
            sortedOffsets.Sort();
            double medianOffset = 0.5 * (sortedOffsets[(samples - 1) / 2] + sortedOffsets[samples / 2]);
            tau -= Math.Clamp(_clockOffsets[_count - 1] - medianOffset, -12, 12);
        }
        double confidence = Math.Clamp(meter.Score, 0, 1);
        // A rising fill can pass the raw target while a previously qualified
        // shot still has time left on its group-specific release.
        double groupOffset = _opening?.Offset ?? 0;
        bool pendingRelease = _forecasted && measuredRise && adjacent &&
            Action.Kind == VisionActionKind.RightStickStroke && tau + groupOffset > 0 &&
            (captureTicks - _lastForecast) * 1000d / Stopwatch.Frequency <= Math.Min(IdentityGraceMs, settings.MaximumFrameAgeMs);
        if (tau < 0 && !pendingRelease)
        {
            if (_forecasted) return Fail("The forecast target passed without a validated completion. Return to neutral.", meter, velocity);
            if (meter.Progress >= configuration.TargetProgress && double.IsFinite(_bestUncertainty)) return UnforecastedCompletion(meter, velocity);
            return Observation("The observed target has passed. Return to neutral.", meter, velocity, confidence, uncertainty, invalidate: _forecasted);
        }
        double? scaledStrokeMs = configuration.DynamicTempoScaling && _curvedMeter &&
            Action.Kind == VisionActionKind.RightStickStroke && forecast.NormalizedRate > 0
            ? ComputeScaledStrokeMs(forecast.NormalizedRate)
            : null;
        double minimumLead = 0;
        if (unscheduled)
        {
            minimumLead = context.MinimumStrokeLeadMs is { } hostLead
                ? hostLead + (scaledStrokeMs is { } dynMs ? Action.AnchorTimeFraction * (dynMs - configuration.StrokeDurationMs) : 0)
                : (settings.EstimatedVideoDelayMs + settings.EstimatedInputDelayMs - settings.CorrectionMs
                    + Action.AnchorTimeFraction * Math.Clamp((scaledStrokeMs ?? configuration.StrokeDurationMs) + settings.TempoCorrectionMs, 8, 500)
                    - settings.MaximumLatenessMs);
        }
        double effectiveMaxUncertainty = settings.MaximumUncertaintyMs;
        if (tau > EarlyHorizonMs)
        {
            // The stroke must start before either the corrected live deadline
            // or a reserved backup. The latter already includes its correction.
            double remaining = tau + groupOffset - minimumLead;
            if (unscheduled && _landmark > 0 && Backup(context, out bool aligned) is { } anchor && aligned)
            {
                double toStart = ToStrokeStart(anchor);
                if (CanReserve(meter, toStart)) remaining = Math.Min(remaining, toStart);
            }
            effectiveMaxUncertainty = unscheduled
                ? NbaMeterForecast.UncertaintyLimit(settings.MaximumUncertaintyMs, remaining - Stopwatch.GetElapsedTime(began).TotalMilliseconds)
                : Math.Min(settings.MaximumUncertaintyMs, NbaMeterForecast.EarlyLimitMs);
        }
        if (tau <= MaximumForecastTauMs && double.IsFinite(uncertainty))
        {
            if (uncertainty < _bestUncertainty) (_bestUncertainty, _bestLimit) = (uncertainty, effectiveMaxUncertainty);
            _bestConfidence = Math.Max(_bestConfidence, confidence);
        }
        if (tau > MaximumForecastTauMs || !double.IsFinite(uncertainty) || uncertainty > effectiveMaxUncertainty || confidence < settings.MinimumConfidence)
        {
            if (!_forecasted && meter.Progress >= .88 && double.IsFinite(_bestUncertainty))
                return UnforecastedCompletion(meter, velocity);
            // Withhold updates during fit noise. The host requires a recent valid forecast
            // at stroke start; noisy frames do not refresh that deadline's freshness.
            string reason = !double.IsFinite(uncertainty) ? "Live uncertainty could not be measured."
                : uncertainty > effectiveMaxUncertainty ? $"Live uncertainty {uncertainty:0.##} ms exceeded the {effectiveMaxUncertainty:0.##} ms limit."
                : tau > MaximumForecastTauMs ? "The live forecast was too far ahead."
                : $"Meter confidence was {confidence:P0} (minimum {settings.MinimumConfidence:P0}).";
            string message = UseSweepTemplates && meter.MeasuredFill && _sweepTiming.CompletedSweeps < 2
                ? $"Learning this meter's timing ({_sweepTiming.CompletedSweeps} of 2 completed sweeps). Keep the trial running."
                : reason;
            return Observation(message, meter, velocity, confidence, uncertainty, limit: effectiveMaxUncertainty, backupReason: reason);
        }
        // The host adds the shared saved correction once. Apply only the learned
        // difference for the group selected before the first forecast. A
        // backup already includes the correction of its verified reference.
        tau += groupOffset;
        // Before the first forecast, only the lead check below decides
        // whether to keep waiting. A settling fit must not cancel the hold.
        if (tau < 0 && !unscheduled) return Fail("The corrected target has already passed. Return to neutral.", meter, velocity);
        if (forecast.NormalizedRate > 0)
            profile.MeterEvidence.NoteForecastRate(context.SessionGeneration, context.ShotToken, forecast.NormalizedRate);
        // An accelerating fit can briefly put the target in the past while the fill
        // is still near the bottom. Sending that estimate would cancel the physical
        // hold permanently. Allow the next real frame to establish a usable estimate.
        if (unscheduled)
        {
            // The host supplied the frame age at entry. Charge this frame's analysis once.
            minimumLead += Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            if (tau < Math.Max(0, minimumLead))
            {
                _firstShortForecast ??= $"The first qualified forecast left {tau:F1} ms. A complete stroke required at least {minimumLead:F1} ms.";
                if (meter.Progress >= Math.Min(configuration.TargetProgress * .8, .68))
                    _timingLimit ??= _firstShortForecast;
                return Observation(_timingLimit ?? "The meter is still filling. Waiting for a prediction with time for the full upstroke.",
                    meter, velocity, confidence, uncertainty, limit: effectiveMaxUncertainty,
                    backupReason: $"Only {tau:F1} ms remained for a stroke requiring {minimumLead:F1} ms.");
            }
        }
        _forecasted = true;
        _lastForecast = captureTicks;
        if (configuration.VariedStroke && configuration.DynamicTempoScaling)
            profile.MeterEvidence.NoteStroke(context.SessionGeneration, context.ShotToken,
                captureTicks + (long)Math.Round(tau * Stopwatch.Frequency / 1000), scaledStrokeMs ?? configuration.StrokeDurationMs);
        return Observation(_opening?.PostFade == true ? "Post fade forecast ready." : "Meter fill forecast ready.",
            meter, velocity, confidence, uncertainty, tau, strokeDurationMs: scaledStrokeMs);

        void LockGather()
        {
            PoseRequest = null;
            var gather = _gather.Lock(captureTicks, _detector.PlayerIndicator, _opening?.MovingAtPress ?? _moving);
            if (gather is null || _opening is null) return;
            var previousSweep = _sweepTiming;
            _opening = profile.MeterEvidence.Timing.LockGather(_opening, Action.ConfigurationKey, gather);
            _moving = _opening.Moving;
            if (!ReferenceEquals(_sweepTiming, previousSweep))
            {
                _sweepTiming.SeedFrom(_standingSweeps);
                _sweepTiming.AdoptOpening(previousSweep);
            }
        }

        VisionSignalObservation ContinueStroke(string message, NbaMeterDetector.Measurement? current = null)
            => Observation(message, current, uncertainty: 1000) with { ContinueCommittedAction = true };

        VisionSignalObservation Fail(string message, NbaMeterDetector.Measurement? current = null, double velocity = 0)
        {
            if (_hostShotToken > 0 && !_strokeAnchored) _sweepTiming.ResolveUnstroked();
            _attemptFailure = !_forecasted && _timingLimit is { } limit ? limit + " " + message : message;
            _forecasted = false; _count = 0;
            return Observation(_attemptFailure, current, velocity, invalidate: true);
        }

        VisionSignalObservation UnforecastedCompletion(NbaMeterDetector.Measurement current, double currentVelocity)
            => Observation(_timingLimit ??= $"Meter reached its cap without a usable forecast. Best uncertainty was {_bestUncertainty:F1} ms (limit {_bestLimit:F1} ms). Highest geometry score was {_bestConfidence:F2}.",
                current, currentVelocity, _bestConfidence, _bestUncertainty);

        double ToStrokeStart(long anchor) => (anchor - captureTicks) * 1000d / Stopwatch.Frequency
            - Action.AnchorTimeFraction * configuration.EffectiveStrokeMs(settings);

        bool CanReserve(NbaMeterDetector.Measurement? found, double toStart) =>
            _opening?.AwaitingGreen != true && toStart is > 0 and <= IdentityGraceMs && _acquired && _count >= 2 &&
            found is { MeasuredFill: true } rising && rising.Score >= settings.MinimumConfidence &&
            rising.Progress < MissedTargetProgress &&
            rising.Progress - _history[_count - 2].Progress >= 1 / rising.TravelPx;

        VisionSignalObservation Observation(string message, NbaMeterDetector.Measurement? found = null, double velocity = 0,
            double? confidence = null, double uncertainty = 0, double? tau = null, bool invalidate = false, double? strokeDurationMs = null,
            double? limit = null, string? backupReason = null)
        {
            MaximumGapMs = IdentityGraceMs;
            long? backup = null;
            if (!_forecasted && !invalidate && context.StrokeAnchorTimestamp == 0 &&
                Backup(context, out bool aligned) is { } anchor)
            {
                // Wait for a missed frame even at 30 Hz. When the last good
                // start is near, leave the host time to wake its stroke timer.
                double toStart = ToStrokeStart(anchor);
                if (toStart > 0) MaximumGapMs = Math.Clamp(toStart - 8, 35, IdentityGraceMs);
                // A delayed gather shifts the entire rise. With fresh video never let
                // the old button-to-stroke time commit ahead of this shot's rise.
                if (aligned && CanReserve(found, toStart))
                {
                    backup = anchor;
                    _backupOffered = true;
                    if (limit is { } max && uncertainty <= max)
                        backupReason += $" Uncertainty {uncertainty:0.##} ms (limit {max:0.##} ms).";
                    var detail = new NbaBackupReason(backupReason ?? "Too few reliable fill readings before stroke start.",
                        limit.HasValue && double.IsFinite(uncertainty) ? uncertainty : null, limit);
                    profile.MeterEvidence.NoteBackup(context, anchor, detail);
                    message = "Backup timing aligned to the current fill. " + detail.Description;
                }
            }
            double contextLoad = 0;
            if (_opening is { } open)
            {
                if (open.Moving) contextLoad += 0.28;
                if (open.PostFade) contextLoad += 0.22;
                if (open.MinimalGreen) contextLoad += 0.25;
                if (open.Gather is { Reliable: true, Contest: true }) contextLoad += 0.35;
                if (open.Movement?.SprintReleaseMs is <= 250) contextLoad += 0.20;
            }
            return new(sequence, captureTicks, found.HasValue, found?.Bounds, found?.Progress ?? 0, configuration.TargetProgress,
                velocity, tau, confidence ?? found?.Score ?? 0, double.IsFinite(uncertainty) ? uncertainty : 1000, message, _count,
                Stopwatch.GetElapsedTime(began).TotalMilliseconds, width, height, invalidate)
                { ForecastLimit = _timingLimit, BackupAnchorTimestamp = backup, ContextLoad = Math.Clamp(contextLoad, 0, 1), StrokeDurationMs = strokeDurationMs };
        }
    }

    internal double ComputeScaledStrokeMs(double normalizedRate)
    {
        double baseMs = configuration.StrokeDurationMs;
        double refRate = profile.MeterEvidence.ReferenceRate;
        // The UI accepts 8–500 ms. Keep the selected duration inside the
        // scaling interval even when it lies outside the usual 20–180 ms.
        double minMs = Math.Max(Math.Min(20, baseMs), baseMs * 0.65);
        double maxMs = Math.Min(Math.Max(180, baseMs), baseMs * 1.75);
        return Math.Clamp(baseMs * (refRate / normalizedRate), minMs, maxMs);
    }

    // The held stick is what keeps the player gathering, and letting it go early
    // plays a pump fake. Until a stroke has been offered, a lost match only shows
    // that the tracker followed the wrong thing or lost sight of it, so look again.
    // The acquisition window still bounds the hold. A finished rise has nothing left.
    private bool CanRestartSearch(NbaMeterDetector.Measurement candidate)
        => !_forecasted && !_backupOffered && candidate.Progress < MissedTargetProgress;
    private void RestartSearch()
    {
        _landmark = _earlyLandmark = _halfLandmark = 0;
        if (_opening is { AwaitingGreen: true, Ratios.Length: > 0 } shot)
            _opening = profile.MeterEvidence.Timing.RestartOpening(shot);
        _sweepTiming.BeginHold();
        _riseRate = null;
        _timingLimit = _firstShortForecast = null;
        _count = 0; _usingSourcePts = false; _lastPtsMs = _lastCaptureSampleMs = 0;
        _acquired = false; _curvedMeter = false; _last = null; _lastDetection = 0;
        _bestConfidence = 0; _bestUncertainty = double.PositiveInfinity;
        _detector.Reset();
    }
    // Each shot teaches its own measured speed once, never the blended one. The controller's
    // stroke does not matter here, so a mode whose shots all start too late can still learn.
    private void LearnPace()
    {
        if (_riseRate is { } rate) profile.MeterEvidence.Pace.Observe(rate);
        _riseRate = null;
    }
    private void ClearAttempt()
    {
        LearnPace();
        _gather.Reset();
        PoseRequest = null;
        MaximumGapMs = IdentityGraceMs;
        _lastForecast = 0;
        _opening = null;
        _moving = false;
        _checkingPostFade = false;
        _backupOffered = _riseReversed = false;
        _landmark = _earlyLandmark = _halfLandmark = 0;
        _sweepTiming.BeginHold();
        _count = 0; _usingSourcePts = false; _lastPtsMs = _lastCaptureSampleMs = 0;
        _awaitingStrokeConfirmation = _forecasted = _acquired = _curvedMeter = _sawPreShotClear = _strokeAnchored = false;
        _last = null; _lastCapture = _lastDetection = 0;
        _attemptFailure = _timingLimit = _firstShortForecast = null; _bestConfidence = 0; _hostShotToken = 0;
        _bestUncertainty = double.PositiveInfinity;
        _detector.Reset();
    }
    private void ResolveSweeps()
    {
        var timing = profile.MeterEvidence.Timing;
        _standingSweeps.Resolve(timing);
        _movingSweeps.Resolve(timing);
        _minimalGreenSweeps.Resolve(timing);
        _postFadeSweeps.Resolve(timing);
        _matchPostFadeSweeps.Resolve(timing);
        foreach (var group in _groupSweeps.Values) group.Resolve(timing);
    }

    public void Reset()
    {
        _endpoint.Reset();
        ResolveSweeps();
        if (_standingSweeps.HasNewSweeps || _movingSweeps.HasNewSweeps || _minimalGreenSweeps.HasNewSweeps ||
            _postFadeSweeps.HasNewSweeps || _matchPostFadeSweeps.HasNewSweeps ||
            _groupSweeps.Values.Any(group => group.HasNewSweeps) || _detector.RailsChanged)
            _timingStore?.Save(_width, _height, _standingSweeps.Snapshot(), _detector.Rails,
                _movingSweeps.Snapshot(), _minimalGreenSweeps.Snapshot(), _postFadeSweeps.Snapshot(), _matchPostFadeSweeps.Snapshot(),
                _groupSweeps.ToDictionary(group => group.Key, group => group.Value.Snapshot()));
        ClearAttempt();
        profile.MeterEvidence.Pace.Save();
        _standingSweeps.Reset();
        _movingSweeps.Reset();
        _minimalGreenSweeps.Reset();
        _postFadeSweeps.Reset();
        _matchPostFadeSweeps.Reset();
        _groupSweeps.Clear();
        _held = false;
        _holdStart = _hostHoldStart = 0;
        _generation = -1;
        _width = _height = 0;
        _detector.ResetSession();
    }
    public void Dispose() => Reset();
}
