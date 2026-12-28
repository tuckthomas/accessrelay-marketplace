using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27Autopilot;

/// <summary>Live Street Kings Autopilot session implementing Studio contract 28.
/// Fuses ~2 Hz HUD OCR, ~12–15 Hz pose/stamina-bar court projection, and orange-ball wrist detection.
/// Uses pitch-invariant court geometry plus live 1-shot banner distance self-calibration.
/// Lockdown Defender supplies assignment tracking and defensive movement.</summary>
internal sealed partial class NbaLiveAutopilotSession : IVisionAutopilotSession
{
    private static readonly VisionAutopilotHudCrop[] Crops =
    [
        new("stats", NbaAutopilotHudRead.Stats),
        new("clocks", NbaAutopilotHudRead.Clocks),
        new("banners", NbaAutopilotHudRead.Banners),
        new("floor", NbaAutopilotHudRead.Floor),
        new("menus", NbaAutopilotHudRead.Menus),
    ];

    private readonly object _gate = new();
    private readonly NbaAutopilotGameTracker _tracker = new();
    private readonly NbaAutopilotPlanner _planner;
    private readonly NbaBallHandDetector _ball = new();
    private readonly Action<NbaAutopilotState> _persist;
    private readonly Queue<(double Seconds, double RawDistFt)> _recentRawDists = new();
    private NbaAutopilotState _state;
    private readonly ICoordinatedMovementTracker _defense;
    private bool _defending;
    private double _wristFirst = double.NegativeInfinity, _wristLast = double.NegativeInfinity;
    private NbaHoop? _hoop;
    private VisionPoint? _bar, _lastMarker;
    private bool _rematchVisible;
    private bool _onlineDetected;
    private double _distanceScale = 1.0;
    private int _calibrationSamples;
    private double _lastCalibration = double.NegativeInfinity;
    private double _barSeen = double.NegativeInfinity, _hoopSeen = double.NegativeInfinity;
    private double _lastShot = double.NegativeInfinity;
    private CourtPoint? _release;
    private bool _invalidRelease;
    private CourtPoint? _lastPosition, _shotCandidate;
    private double _candidateTime;
    private int _courtPeople, _excluded;
    private VisionPoint? _assignment;
    private CourtPoint? _passer;
    private bool _clearLane;
    private string _lastAction = "Wait";
    private string _lastGoal = "";
    private string _lastReason = "Waiting for gameplay frames.";

    internal NbaLiveAutopilotSession(NbaAutopilotState initial, Action<NbaAutopilotState> persist,
        IVisionMovementPlugin movement, MovePerformance? performance = null)
    {
        var strategy = initial.DefenseMode == NbaAutopilotDefenseMode.BallHandler ? "ballHandler" : "sagZone";
        var preferences = initial.MovementSettings.ValueKind == JsonValueKind.Object
            ? initial.MovementSettings.Deserialize<Dictionary<string, JsonElement>>() ?? [] : new Dictionary<string, JsonElement>();
        bool Enabled(string name) => !preferences.TryGetValue(name, out var flag) || flag.GetBoolean();
        preferences["strategy"] = JsonSerializer.SerializeToElement(strategy);
        _defense = movement.CreateMovementTracker(JsonSerializer.SerializeToElement(preferences))
            as ICoordinatedMovementTracker ?? throw new InvalidOperationException("Update Lockdown Defender to use Autopilot.");
        _state = initial;
        _persist = persist;
        _planner = new NbaAutopilotPlanner(
            initial.MidRangeTarget,
            initial.ThreePointTarget,
            initial.MidRangeDone,
            initial.ThreePointDone,
            initial.AutoRematch,
            initial.DontPass,
            initial.Rebound,
            initial.AttemptSteals,
            initial.ShotSelection,
            initial.Creation,
            initial.CallForPassIntervalSeconds, Enabled("smartLt"), Enabled("handsUp"));
        if (performance != null) _planner.Creation.Performance = performance;
    }

    public IReadOnlyList<VisionAutopilotHudCrop> HudCrops => Crops;

    public void ObserveHud(in VisionAutopilotHudSample hud)
    {
        var regions = hud.Regions;
        var read = NbaAutopilotHudRead.Parse(crop =>
        {
            if (crop == NbaAutopilotHudRead.Stats && regions.TryGetValue("stats", out var stats)) return stats;
            if (crop == NbaAutopilotHudRead.Clocks && regions.TryGetValue("clocks", out var clocks)) return clocks;
            if (crop == NbaAutopilotHudRead.Banners && regions.TryGetValue("banners", out var banners)) return banners;
            if (crop == NbaAutopilotHudRead.Floor && regions.TryGetValue("floor", out var floor)) return floor;
            if (crop == NbaAutopilotHudRead.Menus && regions.TryGetValue("menus", out var menus)) return menus;
            return [];
        });

        double seconds = hud.CaptureTicks / (double)Stopwatch.Frequency;
        Action? flushPerformance;
        NbaAutopilotState? updatedToPersist = null;
        lock (_gate)
        {
            flushPerformance = _planner.Creation.Performance.Snapshot();
            if (read.OnlineModeDetected) _onlineDetected = true;
            _rematchVisible = read.RematchPromptVisible;
            if (!_invalidRelease && _release is { } tracked && seconds - _lastShot is >= .4 and <= 4 &&
                read.BannerFeet is > 0 and var feet && !string.IsNullOrEmpty(read.BannerKey))
                _invalidRelease = !_planner.CheckRelease(tracked, feet, read.PostShot);
            TrySelfCalibrateDistanceLocked(seconds, read);
            var makes = _tracker.Update(seconds, read);
            if (makes.Length > 0)
            {
                int prevMid = _planner.MidRangeDone;
                int prevThree = _planner.ThreePointDone;
                foreach (var make in makes)
                {
                    var release = make.Seconds - _lastShot is >= 0 and <= 4 ? _release : null;
                    if (release == null || !_invalidRelease)
                        _planner.RecordMake(make with { Release = release });
                    _release = null;
                }
                if (_planner.MidRangeDone != prevMid || _planner.ThreePointDone != prevThree)
                {
                    _state = _state with
                    {
                        MidRangeDone = _planner.MidRangeDone,
                        ThreePointDone = _planner.ThreePointDone,
                    };
                    updatedToPersist = _state;
                }
            }
        }
        flushPerformance?.Invoke();
        if (updatedToPersist is { } toSave)
        {
            try { _persist(toSave); }
            catch (Exception) { /* Next make retries persistence without disrupting live play. */ }
        }
    }

    private void TrySelfCalibrateDistanceLocked(double seconds, NbaAutopilotHudRead read)
    {
        if (string.IsNullOrEmpty(read.BannerKey) || read.PostShot || seconds - _lastCalibration < 4 ||
            seconds - _lastShot is < .4 or > 4 || _tracker.Phase != NbaAutopilotPhase.OurBall) return;
        if (read.BannerFeet is not { } reportedFt || reportedFt is < 8.0 or > 35.0) return;

        var window = _recentRawDists
            .Where(s => s.Seconds >= _lastShot - .35 && s.Seconds <= _lastShot + .1 && double.IsFinite(s.RawDistFt))
            .Select(s => s.RawDistFt)
            .Order()
            .ToArray();
        if (window.Length == 0) return;
        double rawDist = window[window.Length / 2];
        if (rawDist < 6.0) return;
        double ratio = reportedFt / rawDist;
        if (ratio is < 0.70 or > 1.45) return;

        double blended = _calibrationSamples == 0
            ? 0.35 * _distanceScale + 0.65 * ratio
            : 0.70 * _distanceScale + 0.30 * ratio;
        _distanceScale = Math.Clamp(blended, ProjectedCourt.MinScale, ProjectedCourt.MaxScale);
        _lastCalibration = seconds;
        _calibrationSamples++;
    }

    public VisionAutopilotDecision Analyze(in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride)
    {
        bool online, rematch, allDone;
        NbaAutopilotPhase phase;
        double seconds = scene.Sample.CaptureTicks / (double)Stopwatch.Frequency;
        bool inboundWindow;
        int? clock;
        int midDone, midTarget, threeDone, threeTarget;
        double scale;
        lock (_gate)
        {
            online = _onlineDetected;
            rematch = _rematchVisible;
            allDone = _planner.AllGoalsFinished;
            phase = _tracker.DefensiveReset ? NbaAutopilotPhase.TheirBall : _tracker.Phase;
            inboundWindow = _tracker.InboundWindow(seconds);
            clock = _tracker.Clock;
            midDone = _planner.MidRangeDone;
            midTarget = _state.MidRangeTarget;
            threeDone = _planner.ThreePointDone;
            threeTarget = _state.ThreePointTarget;
            scale = _distanceScale;
        }

        if (online)
            return Record("Online mode detected. Autopilot is restricted to offline modes only.", "Wait", "",
                new("Online mode detected. Autopilot is restricted to offline modes only.", StopRequired: true, OfflineEligible: false));

        if (allDone)
        {
            string completed = _state.ShotSelection switch
            {
                ShotSelection.MidRange => "Mid-range goal completed.",
                ShotSelection.ThreePoint => "Three-point goal completed.",
                _ => "All shooting goals completed!"
            };
            return Record(completed, "Wait", "", new(completed, StopRequired: true));
        }

        int w = scene.SourceWidth, h = scene.SourceHeight;
        CourtPoint? me = null;
        var others = new List<CourtPoint>();
        double ballHandSignal = 0;

        bool full = w >= 640 && h >= 360 && stride >= w * 4 && frame.Length >= (long)stride * h
            && scene.Region.Width >= .99 && scene.Region.Height >= .99;
        var people = scene.Sample.People;
        VisionPoint? marker = null;
        bool defend = phase == NbaAutopilotPhase.TheirBall && !inboundWindow;
        if (defend != _defending)
        {
            _defending = defend;
            _defense.Reset();
            _bar = null;
            _hoop = null;
        }
        VisionMovementDecision? movement = null;
        var cue = DefensiveCue.None;
        HandlerRead handler = default;
        if (defend)
        {
            _defense.DistanceScale = scale;
            movement = _defense.Analyze(scene, frame, stride);
            marker = _defense.ScreenMarker;
            if (marker.HasValue) _barSeen = seconds;
            if (_defense.WorldPosition is { } world) me = new(world.X, world.Y);
            if (full && clock is > 0 and < 24 && me.HasValue && marker is { } foot)
            {
                // Preserve the ball and the wrist separation at the far basket.
                var courtView = new VisionSceneInput(scene.Sample with { People = movement.Value.Subjects ?? [] }, new(0, 0, 1, 1), w, h)
                    { Pixels = frame, Width = w, Height = h, Stride = stride };
                cue = NbaDefensiveActions.Observe(courtView, foot, _ball, out handler);
            }
        }
        else if (full)
        {
            if (seconds - _barSeen > .3) _bar = null;
            if (seconds - _hoopSeen > .25) _hoop = null;
            marker = NbaStaminaBar.Find(frame, w, h, stride, _bar)
                ?? NbaStaminaBar.Find(frame, w, h, stride, _bar, useNameplate: true);
            if (ProjectedCourt.FindHoop(frame, w, h, stride, _hoop) is { } rim)
            {
                // Compressing a thin rim by one pixel can move the projected baseline several feet.
                // Bound the apparent width against the camera zoom before smoothing consecutive views.
                double expected = rim.Y * .155 * h / w;
                rim = rim with { Width = Math.Clamp(rim.Width, expected * .85, expected * 1.1) };
                if (_hoop is { } prior && Math.Abs(prior.X - rim.X) < .04 && Math.Abs(prior.Y - rim.Y) < .04)
                    rim = rim with { Width = .6 * prior.Width + .4 * rim.Width };
                _hoop = rim;
                _hoopSeen = seconds;
            }
            if (marker is { } found)
            {
                // Without a basket the next frame may be on the other side of a camera cut.
                _bar = _hoop.HasValue ? found : null;
                _barSeen = seconds;
            }
        }

        // The player at the baseline is behind the scoreboard. On a made opponent basket
        // the right-hand clock holds 24 until the inbound, then the left clock starts.
        var visible = scene;
        if (!defend && full && _hoop is { } basket && ProjectedCourt.From(basket, w / (double)h, scale) is { } projection)
        {
            visible = CourtBoundary.Measure(projection, frame, w, h, stride).Filter(scene, marker);
            people = visible.Sample.People;
        }
        var myPose = !defend && full ? _defense.ObserveSubject(visible, marker, clock == 24) : null;
        // A catch can be visible before the camera brings the rim back into view.
        if (myPose is not null) ballHandSignal = _ball.Detect(scene, myPose);
        // A possible dark-ball catch pauses A without granting shot ownership.
        bool ballNearHands = full && myPose != null && phase == NbaAutopilotPhase.OurBall &&
            NbaCatchGuard.Wrist(frame, w, h, stride, myPose) != 0;
        static bool AtBaseline(VisionPersonPose p) => p.Confidence >= .35 && p.Bounds.Top > .58 &&
            p.Bounds.Left + p.Bounds.Width / 2 is > .26 and < .74 &&
            p.Bounds.Top + p.Bounds.Height > .84 && p.Bounds.Height >= .13;
        bool inbound = full && inboundWindow && seconds - _barSeen > .55 &&
            (myPose != null ? AtBaseline(myPose) : people.Any(AtBaseline));

        ProjectedCourt? offenseCourt = !defend && full && _hoop is { } hoop
            ? ProjectedCourt.From(hoop, w / (double)h, scale) : null;
        if (offenseCourt is { } court)
        {
            if (marker is { } current)
                me = court.OnFloor(current.X, current.Y - .025);
            else if (myPose is not null && _hoopSeen == seconds)
                me = court.OnFloor(myPose.Bounds.Left + myPose.Bounds.Width * .5, myPose.Bounds.Top + myPose.Bounds.Height);
            if (me is { } estimate && (Math.Abs(estimate.Across) > 30 || estimate.Out is < -11 or > 94)) me = null;
            if (me is { } position)
            {
                double rawDist = position.Length / scale;
                if (marker.HasValue && phase == NbaAutopilotPhase.OurBall && rawDist is >= 4.0 and <= 45.0)
                {
                    lock (_gate)
                    {
                        _recentRawDists.Enqueue((seconds, rawDist));
                        while (_recentRawDists.Count > 0 && (_recentRawDists.Peek().Seconds < seconds - 5.0 || _recentRawDists.Count > 80))
                            _recentRawDists.Dequeue();
                    }
                }
            }

            foreach (var p in people)
            {
                if (p.Confidence < .35 || ReferenceEquals(p, myPose)) continue;
                var point = court.OnFloor(p.Bounds.Left + p.Bounds.Width * .5, p.Bounds.Top + p.Bounds.Height);
                if (me is not { } own || (point - own).Length > 1.5) others.Add(point);
            }
        }

        NbaAutopilotDecision decision;
        AutopilotActionRequest? action;
        lock (_gate)
        {
            double elapsed = seconds - _lastPose;
            bool cameraCut = elapsed is <= 0 or > .3 ||
                (me is { } currentAt && _lastPosition is { } previousAt && (currentAt - previousAt).Length > 28 * elapsed + .35);
            _lastPose = seconds;
            _hand = Math.Sign(ballHandSignal);
            _assignment = movement?.Target;
            _courtPeople = movement?.Subjects?.Length ?? people.Length;
            _excluded = scene.Sample.People.Length - _courtPeople;
            ObservedPlayers = others;
            _lastPosition = me;
            _lastMarker = marker;
            double projectionError = !marker.HasValue ? 1.6 : _hoopSeen == seconds ? .6 : 1.2;
            // A HUD update can arrive while the pose was being processed.
            if (_tracker.DefensiveReset || _tracker.Phase != phase || _tracker.Clock != clock)
            {
                phase = _tracker.DefensiveReset ? NbaAutopilotPhase.TheirBall : _tracker.Phase;
                clock = _tracker.Clock;
                inboundWindow = _tracker.InboundWindow(seconds);
                inbound &= inboundWindow;
            }
            // A pose can arrive while OCR has stalled. Do not spend a call
            // deadline against a scoreboard from a previous possession.
            if (phase == NbaAutopilotPhase.OurBall && !_tracker.LiveScoreboard(seconds))
                phase = NbaAutopilotPhase.Unknown;
            if ((_hand != 0 || ballNearHands) && _tracker.ConflictingWrist(seconds))
            {
                _hand = 0;
                ballHandSignal = 0;
                ballNearHands = false;
            }
            if (_hand != 0 && phase == NbaAutopilotPhase.OurBall)
            {
                // Orange shoes and clothing can pass under a wrist during a
                // cut. Suppress A immediately, confirm only sustained contact.
                if (seconds - _wristLast is <= 0 or > .3) _wristFirst = seconds;
                _wristLast = seconds;
                if (_tracker.Mine || seconds - _wristFirst >= .06)
                    _tracker.ObserveBallInHand();
                else
                {
                    ballNearHands = true;
                    _hand = 0;
                    ballHandSignal = 0;
                }
            }
            else _wristLast = double.NegativeInfinity;
            _passer = phase == NbaAutopilotPhase.OurBall && _tracker.HandlerFoot(seconds) is { } label &&
                me is { } player && offenseCourt is { } floor && _hoopSeen == seconds
                ? NbaPassingLane.Locate(floor, label, player, others) : null;
            _clearLane = _passer is { } from && me is { } receiver && NbaPassingLane.Open(from, receiver, others);
            decision = _planner.Decide(seconds, phase, _tracker.Mine, ballHandSignal, clock, me, others, rematch, inbound, movement, cue,
                moves: _tracker.Mine ? _feedback : _feedback with { DribblesAvailable = false, QuickStopAvailable = false },
                projectionError: projectionError, inboundWindow: inboundWindow,
                teammateHasBall: _passer.HasValue && _tracker.CanCall(seconds), outOfBounds: _tracker.OutOfBounds,
                defensiveReset: _tracker.DefensiveReset, ballNearHands: ballNearHands || _tracker.PossibleCatch(seconds), handler: handler, passer: _passer);
            bool valid = !cameraCut && !_onlineDetected && !_planner.AllGoalsFinished && !inbound &&
                _tracker.Phase == NbaAutopilotPhase.OurBall && _tracker.Clock is > 0 and < 24 &&
                (_tracker.Mine || _hand != 0) && me.HasValue && marker.HasValue && _hoopSeen == seconds;
            action = Dispatch(ref decision, valid && _tracker.Mine, me, seconds, others.Count > 0);
            if (decision.TriggerAutoGreen && me is { } at)
            {
                bool confirmed = valid && action == null && OffensiveCourt.Eligible(decision.GoalKind, at, projectionError);
                bool stable = confirmed && _shotCandidate is { } prior && seconds - _candidateTime is > 0 and <= .3 &&
                    (prior - at).Length <= .8 && OffensiveCourt.Eligible(decision.GoalKind, prior, projectionError);
                _shotCandidate = confirmed ? at : null;
                _candidateTime = seconds;
                if (!stable)
                    decision = new(NbaAutopilotAction.Wait, decision.GoalKind, "Settling at the shot location.");
                else if (seconds - _lastShot <= 3)
                    decision = new(NbaAutopilotAction.Wait, decision.GoalKind, "Waiting for the previous shot.");
                else
                {
                    _releaseGap = others.Count > 0 ? _planner.Creation.Gap(at) : null;
                    _invalidRelease = false;
                    _release = me;
                    _lastShot = seconds;
                }
            }
            else _shotCandidate = null;
        }

        string goalPrefix = decision.GoalKind == NbaThreePointGoal.Kind
            ? $"3-Point ({threeDone}/{threeTarget})"
            : decision.GoalKind == NbaMidRangeGoal.Kind
                ? $"Mid-Range ({midDone}/{midTarget})"
                : phase == NbaAutopilotPhase.TheirBall ? "Defense" : "Autopilot";
        string status = $"{goalPrefix} · {decision.Reason}";

        return Record(decision.Reason, decision.Action.ToString(), decision.GoalKind, ToOutput(status, decision) with { ActionRequest = action });
    }

    internal static VisionAutopilotDecision ToOutput(string status, NbaAutopilotDecision decision) => new(
            Status: status,
            X: decision.StickX,
            Y: decision.StickY,
            Active: decision.Action is not NbaAutopilotAction.Wait,
            TapButton: decision.Action switch
            {
                NbaAutopilotAction.Steal => ControlId.X,
                NbaAutopilotAction.Rebound when decision.Jump => ControlId.Y,
                _ when decision.PressInbound || decision.PressCallForPass || decision.PressAdvanceMenu => ControlId.A,
                _ => 0
            },
            TapDurationMs: decision.PressInbound ? NbaAutopilotPlanner.InboundTapMs : 70,
            TriggerVisionAction: decision.TriggerAutoGreen,
            StopRequired: false,
            OfflineEligible: true)
        {
            Sprint = decision.Sprint,
            RepeatTap = decision.RepeatTap,
            LeftTrigger = decision.Clamp ? byte.MaxValue : (byte)0,
            RightY = decision.HandsUp ? short.MaxValue : (short)0,
            RightX = (short)(decision.Shade * 12000)
        };

    private VisionAutopilotDecision Record(string reason, string action, string goal, VisionAutopilotDecision decision)
    {
        lock (_gate)
        {
            _lastReason = reason;
            _lastAction = action;
            _lastGoal = goal;
        }
        return decision;
    }

    public JsonElement ExportStatus()
    {
        lock (_gate)
        {
            return JsonSerializer.SerializeToElement(new
            {
                phase = (_tracker.DefensiveReset ? NbaAutopilotPhase.TheirBall : _tracker.Phase).ToString(),
                action = _lastAction,
                courtPeople = _courtPeople, excludedPoses = _excluded, assignment = _assignment,
                markerX = _lastMarker?.X,
                markerY = _lastMarker?.Y,
                zone = _tracker.Phase == NbaAutopilotPhase.OurBall && _lastPosition is { } p
                    ? (p.Out > 41.75 ? "Backcourt" : OffensiveCourt.Zone(p).ToString()) : null,
                across = _lastPosition?.Across,
                outFt = _lastPosition?.Out,
                activeGoal = _lastGoal,
                passer = _passer, clearLane = _clearLane,
                actionNotice = _actionNotice,
                ballHand = _hand,
                mine = _tracker.Mine,
                passCallsBlockedByCatch = _planner.PassCallsBlockedByCatch,
                returnCalls = _planner.ReturnCalls,
                defender = _planner.Creation.Defender,
                releaseGap = _releaseGap,
                separationGain = _gain,
                move = _lastMove?.File,
                moveSequence = _lastMove?.Sequence,
                moveOutcome = _lastOutcome,
                predictedLanding = _lastMove?.Landing,
                actualLanding = _actualLanding,
                shotSelection = _state.ShotSelection,
                planningErrors = _planner.PlanningErrors,
                lastPlanningError = _planner.LastPlanningError,
                midRangeDone = _planner.MidRangeDone,
                midRangeTarget = _state.MidRangeTarget,
                threePointDone = _planner.ThreePointDone,
                threePointTarget = _state.ThreePointTarget,
                points = _tracker.Points,
                clock = _tracker.Clock,
                reason = _lastReason,
                allGoalsFinished = _planner.AllGoalsFinished,
                defenseMode = _state.DefenseMode == NbaAutopilotDefenseMode.BallHandler ? "ballHandler" : "sagZone",
                autoRematch = _state.AutoRematch,
                dontPass = _state.DontPass,
                callForPassIntervalSeconds = _state.CallForPassIntervalSeconds,
                rebound = _state.Rebound,
                attemptSteals = _state.AttemptSteals,
                distanceScale = Math.Round(_distanceScale, 3),
                calibrationSamples = _calibrationSamples,
            }, JsonSerializerOptions.Web);
        }
    }
}
