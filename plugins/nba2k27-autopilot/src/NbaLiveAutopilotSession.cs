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
    private VisionPoint? _bar;
    private bool _rematchVisible;
    private bool _onlineDetected;
    private double _distanceScale = 1.0;
    private int _calibrationSamples;
    private string? _lastCalibratedBannerKey;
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
                foreach (var make in makes) _planner.RecordMake(make);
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
        if (string.IsNullOrEmpty(read.BannerKey) || read.BannerKey == _lastCalibratedBannerKey) return;
        if (read.BannerFeet is not { } reportedFt || reportedFt is < 8.0 or > 35.0) return;
        _lastCalibratedBannerKey = read.BannerKey;

        var window = _recentRawDists
            .Where(s => s.Seconds >= seconds - 3.5 && s.Seconds <= seconds - 0.6 && double.IsFinite(s.RawDistFt))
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
        _calibrationSamples++;
    }

    public VisionAutopilotDecision Analyze(in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride)
    {
        bool online, rematch, allDone;
        NbaAutopilotPhase phase;
        bool hudMine;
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

        double seconds = scene.Sample.CaptureTicks / (double)Stopwatch.Frequency;
        int w = scene.SourceWidth, h = scene.SourceHeight;
        CourtPoint? me = null;
        var others = new List<CourtPoint>();
        CourtPoint? ballHandler = null;
        double ballHandSignal = 0;

        if (w >= 640 && h >= 360 && stride >= w * 4 && frame.Length >= (long)stride * h && scene.Region.Width >= .99 && scene.Region.Height >= .99)
        {
            _hoop = NbaCourtView.FindHoop(frame, w, h, stride, _hoop);
            _bar = NbaStaminaBar.Find(frame, w, h, stride, _bar);
        }

        var people = scene.Sample.People;
        if (_hoop is { } hoop && h > 0 && people.Length > 0
            && NbaCourtView.From(hoop, w / (double)h, scale) is { } court)
        {
            VisionPersonPose? myPose = null;
            if (_bar is { } bar)
            {
                myPose = people
                    .Where(p => p.Confidence >= .35)
                    .Select(p => (Pose: p, Dist: Math.Abs(p.Bounds.Left + p.Bounds.Width * .5 - bar.X) + Math.Abs(p.Bounds.Top + p.Bounds.Height - bar.Y)))
                    .Where(x => x.Dist < .18)
                    .OrderBy(x => x.Dist)
                    .Select(x => x.Pose)
                    .FirstOrDefault();
            }

            if (myPose is not null)
            {
                me = court.OnFloor(myPose.Bounds.Left + myPose.Bounds.Width * .5, myPose.Bounds.Top + myPose.Bounds.Height);
                double rawDist = scale > 0 ? me.Value.Length / scale : me.Value.Length;
                if (double.IsFinite(rawDist) && rawDist is >= 4.0 and <= 45.0)
                {
                    lock (_gate)
                    {
                        _recentRawDists.Enqueue((seconds, rawDist));
                        while (_recentRawDists.Count > 0 && (_recentRawDists.Peek().Seconds < seconds - 5.0 || _recentRawDists.Count > 80))
                            _recentRawDists.Dequeue();
                    }
                }
                ballHandSignal = _ball.Detect(scene, myPose);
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
            decision = _planner.Decide(seconds, phase, hudMine, ballHandSignal, clock, me, others, ballHandler, rematch);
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
            TapButton: decision.PressCallForPass || decision.PressAdvanceMenu ? ControlId.A : 0,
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
