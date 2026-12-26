using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27Autopilot;

/// <summary>Live Street Kings Autopilot session implementing Studio contract 26.
/// Fuses ~2 Hz HUD OCR, ~12–15 Hz pose/stamina-bar court projection, and orange-ball wrist detection.
/// Uses pitch-invariant court geometry plus live 1-shot banner distance self-calibration.
/// Uses no jersey colors and no defensive matchup arrow.</summary>
internal sealed class NbaLiveAutopilotSession : IVisionAutopilotSession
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
    private CourtPoint? _lastPosition, _shotCandidate;
    private double _candidateTime;
    private string _lastAction = "Wait";
    private string _lastGoal = "";
    private string _lastReason = "Waiting for gameplay frames.";

    internal NbaLiveAutopilotSession(NbaAutopilotState initial, Action<NbaAutopilotState> persist)
    {
        _state = initial;
        _persist = persist;
        _planner = new NbaAutopilotPlanner(
            initial.MidRangeTarget,
            initial.ThreePointTarget,
            initial.MidRangeDone,
            initial.ThreePointDone,
            initial.DefenseMode,
            initial.AutoRematch);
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
        NbaAutopilotState? updatedToPersist = null;
        lock (_gate)
        {
            if (read.OnlineModeDetected) _onlineDetected = true;
            _rematchVisible = read.RematchPromptVisible;
            TrySelfCalibrateDistanceLocked(seconds, read);
            var makes = _tracker.Update(seconds, read);
            if (makes.Length > 0)
            {
                int prevMid = _planner.MidRangeDone;
                int prevThree = _planner.ThreePointDone;
                foreach (var make in makes)
                {
                    var release = make.Seconds - _lastShot is >= 0 and <= 4 ? _release : null;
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
        _distanceScale = Math.Clamp(blended, NbaCourtView.MinScale, NbaCourtView.MaxScale);
        _lastCalibration = seconds;
        _calibrationSamples++;
    }

    public VisionAutopilotDecision Analyze(in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride)
    {
        bool online, rematch, allDone;
        NbaAutopilotPhase phase;
        double seconds = scene.Sample.CaptureTicks / (double)Stopwatch.Frequency;
        bool hudMine, inboundWindow;
        int? clock;
        int midDone, midTarget, threeDone, threeTarget;
        double scale;
        NbaAutopilotDefenseMode defenseMode;
        lock (_gate)
        {
            online = _onlineDetected;
            rematch = _rematchVisible;
            allDone = _planner.AllGoalsFinished;
            phase = _tracker.Phase;
            hudMine = _tracker.Mine;
            inboundWindow = _tracker.InboundWindow(seconds);
            clock = _tracker.Clock;
            midDone = _planner.MidRangeDone;
            midTarget = _state.MidRangeTarget;
            threeDone = _planner.ThreePointDone;
            threeTarget = _state.ThreePointTarget;
            scale = _distanceScale;
            defenseMode = _planner.DefenseMode;
        }

        if (online)
            return Record("Online mode detected. Autopilot is restricted to offline modes only.", "Wait", "",
                new("Online mode detected. Autopilot is restricted to offline modes only.", StopRequired: true, OfflineEligible: false));

        if (allDone)
            return Record("All shooting goals completed!", "Wait", "",
                new("All shooting goals completed!", StopRequired: true));

        int w = scene.SourceWidth, h = scene.SourceHeight;
        CourtPoint? me = null;
        var others = new List<CourtPoint>();
        CourtPoint? ballHandler = null;
        double ballHandSignal = 0;

        bool full = w >= 640 && h >= 360 && stride >= w * 4 && frame.Length >= (long)stride * h
            && scene.Region.Width >= .99 && scene.Region.Height >= .99;
        var people = scene.Sample.People;
        VisionPoint? marker = null;
        if (full)
        {
            if (seconds - _barSeen > .3) _bar = null;
            if (seconds - _hoopSeen > .25) _hoop = null;
            marker = NbaStaminaBar.Find(frame, w, h, stride, _bar);
            if (phase == NbaAutopilotPhase.TheirBall && clock != 24)
            {
                marker ??= NbaStaminaBar.Find(frame, w, h, stride, _bar, useNameplate: true);
                // A new lock during the camera flip cannot use the previous basket.
                if (marker.HasValue && _bar is null) _hoop = null;
            }
            if (NbaCourtView.FindHoop(frame, w, h, stride, _hoop) is { } rim)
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
        bool inbound = full && inboundWindow && seconds - _barSeen > .55 &&
            people.Any(p => p.Confidence >= .35 && p.Bounds.Top > .58 &&
                p.Bounds.Left + p.Bounds.Width / 2 is > .26 and < .74 &&
                p.Bounds.Top + p.Bounds.Height > .84 && p.Bounds.Height >= .13);

        if (full && _hoop is { } hoop && _bar is { } bar &&
            NbaCourtView.From(hoop, w / (double)h, scale) is { } court)
        {
            // Track the floor marker independently of the pose. A jump, overlap or missing
            // ankle must not switch control to the player standing next to the marker.
            var myPose = people.Where(p => p.Confidence >= .35)
                .Select(p => (Pose: p, Dist: Math.Abs(p.Bounds.Left + p.Bounds.Width * .5 - bar.X) +
                    Math.Abs(p.Bounds.Top + p.Bounds.Height - (bar.Y - .025))))
                .Where(x => x.Dist < (marker == null ? .065 : .14))
                .OrderBy(x => x.Dist).Select(x => x.Pose).FirstOrDefault();
            if (marker is { } current)
                me = court.OnFloor(current.X, current.Y - .025);
            else if (myPose is not null && phase == NbaAutopilotPhase.TheirBall)
                me = court.OnFloor(myPose.Bounds.Left + myPose.Bounds.Width * .5, myPose.Bounds.Top + myPose.Bounds.Height);
            // A partial rim during a camera turn can project the correct marker far
            // outside the court. Allow about five feet of error beyond each boundary.
            if (phase == NbaAutopilotPhase.TheirBall && me is { } projected &&
                (Math.Abs(projected.Across) > 30 || projected.Out is < -11 or > 94))
            {
                me = null;
                _bar = null;
                _hoop = null;
            }
            if (me is { } position)
            {
                double rawDist = position.Length / scale;
                if (phase == NbaAutopilotPhase.OurBall && rawDist is >= 4.0 and <= 45.0)
                {
                    lock (_gate)
                    {
                        _recentRawDists.Enqueue((seconds, rawDist));
                        while (_recentRawDists.Count > 0 && (_recentRawDists.Peek().Seconds < seconds - 5.0 || _recentRawDists.Count > 80))
                            _recentRawDists.Dequeue();
                    }
                }
                if (myPose is not null) ballHandSignal = _ball.Detect(scene, myPose);
            }

            foreach (var p in people)
            {
                if (p.Confidence < .35 || ReferenceEquals(p, myPose)) continue;
                var point = court.OnFloor(p.Bounds.Left + p.Bounds.Width * .5, p.Bounds.Top + p.Bounds.Height);
                others.Add(point);
                if (defenseMode == NbaAutopilotDefenseMode.BallHandler && ballHandler is null && _ball.Detect(scene, p) != 0)
                    ballHandler = point;
            }
        }

        NbaAutopilotDecision decision;
        lock (_gate)
        {
            _lastPosition = me;
            _lastMarker = marker;
            decision = _planner.Decide(seconds, phase, hudMine, ballHandSignal, clock, me, others, ballHandler, rematch, inbound,
                awaitingBasket: marker.HasValue && _hoop is null);
            if (decision.TriggerAutoGreen && me is { } at)
            {
                bool stable = _shotCandidate is { } prior && seconds - _candidateTime <= .3 &&
                    (prior - at).Length <= 2 && _hoopSeen == seconds;
                _shotCandidate = at;
                _candidateTime = seconds;
                if (!stable)
                    decision = new(NbaAutopilotAction.Wait, decision.GoalKind, "Settling at the shot location.");
                else if (seconds - _lastShot > 3)
                {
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

        var hostDecision = new VisionAutopilotDecision(
            Status: status,
            X: decision.StickX,
            Y: decision.StickY,
            Active: decision.Action is not NbaAutopilotAction.Wait,
            TapButton: decision.PressInbound || decision.PressCallForPass || decision.PressAdvanceMenu ? ControlId.A : 0,
            TapDurationMs: 70,
            TriggerVisionAction: decision.TriggerAutoGreen,
            StopRequired: false,
            OfflineEligible: true);

        return Record(decision.Reason, decision.Action.ToString(), decision.GoalKind, hostDecision);
    }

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
                phase = _tracker.Phase.ToString(),
                action = _lastAction,
                markerX = _lastMarker?.X,
                markerY = _lastMarker?.Y,
                across = _lastPosition?.Across,
                outFt = _lastPosition?.Out,
                activeGoal = _lastGoal,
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
                distanceScale = Math.Round(_distanceScale, 3),
                calibrationSamples = _calibrationSamples,
            }, JsonSerializerOptions.Web);
        }
    }
}
