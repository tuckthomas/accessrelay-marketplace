using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27Autopilot;

/// <summary>Live Street Kings Autopilot session implementing Studio contract 31.
/// Fuses HUD OCR, frame-level possession cues, pose tracking and court projection.
/// Uses pitch-invariant court geometry plus live 1-shot banner distance self-calibration.
/// Lockdown Defender supplies assignment tracking and defensive movement.</summary>
internal sealed partial class NbaLiveAutopilotSession : IVisionAutopilotSession, IVisionGuideSession
{
    internal NbaCourtOverlay? Overlay { get; init; }
    internal AutopilotHistory? Observations { get; init; }
    private readonly NbaLineTracker _lines = new(), _defensiveLines = new();
    private readonly NbaBasket _basket = new();
    private NbaCourtLines _releaseLines;
    private NbaRimHold _rimHold = new();
    private readonly NbaCourtMotion _motion = new();
    private volatile NbaCourtView? _view;
    public VisionGuideFrame? Guides => _view is { } view && Overlay is { } overlay
        ? view.Draw(overlay.Current, Stopwatch.GetTimestamp()) : null;
    private static readonly string? PluginVersion = typeof(NbaLiveAutopilotSession).Assembly.GetName().Version?.ToString(3);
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
    private readonly KingOfCourtRestart? _kingRestart;
    private readonly OpenRunRestart? _openRunRestart;
    private readonly NbaGoatSkill _goatSkill = new();
    private double _controllerUsed = double.NegativeInfinity;
    private readonly NbaBallHandDetector _ball = new();
    private readonly NbaRimFlight _rimFlight = new();
    private readonly NbaBallSense _sense = new();
    internal BallShadow Shadow { get; init; } = new();
    private readonly NbaOpenCourtClock _openCourt = new();
    private readonly Action<NbaAutopilotState> _persist;
    private readonly Queue<(double Seconds, double RawDistFt)> _recentRawDists = new();
    private NbaAutopilotState _state;
    private readonly ICoordinatedMovementTracker _defense;
    private readonly bool _sitPaint;
    private CourtPoint? _pressureRing;
    private bool _defending, _otherBadge, _holdNotice;
    private readonly NbaPlayerTrack _identity = new();
    private readonly NbaBallTrack _basketball = new();
    private PlayerTrack _subject;
    private BallRead _ballRead;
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
    private CourtPoint? _lastPosition;
    private readonly NbaReleaseCheck _releaseCheck = new();
    private int _courtPeople, _excluded;
    private VisionPoint? _assignment;
    private CourtPoint? _passer;
    private bool _clearLane;
    private bool _laneVisible;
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
        _sitPaint = preferences.TryGetValue("sitPaint", out var paint) && paint.ValueKind == JsonValueKind.True;
        _defense = movement.CreateMovementTracker(JsonSerializer.SerializeToElement(preferences))
            as ICoordinatedMovementTracker ?? throw new InvalidOperationException("Update Lockdown Defender to use Autopilot.");
        _state = initial;
        if (initial.AutoStartKingOfCourt) _kingRestart = new(t => Observations?.OnRecap(t, "kingOfCourtLoss"));
        if (initial.AutoStartOpenRun) _openRunRestart = new(t => Observations?.OnRecap(t, "openRunRecap"));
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
            initial.CallForPassIntervalSeconds, Enabled("smartLt"), Enabled("handsUp"), _sitPaint);
        if (performance != null) _planner.Creation.Performance = performance;
        _planner.Creation.VerifyCoverage = true;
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
        NbaAutopilotMake[] makes;
        int? confirmedPoints;
        int midDelta = 0, threeDelta = 0;
        CourtPoint? location;
        double request;
        NbaCourtLines shotLines;
        lock (_gate)
        {
            flushPerformance = _planner.Creation.Performance.Snapshot();
            if (read.OnlineModeDetected) _onlineDetected = true;
            _rematchVisible = read.RematchPromptVisible;
            if (!_invalidRelease && _release is { } tracked && seconds - _lastShot is >= .4 and <= 4 &&
                read.BannerFeet is > 0 and var feet && !string.IsNullOrEmpty(read.BannerKey))
                _invalidRelease = !_planner.CheckRelease(tracked, feet, read.PostShot, _releaseLines);
            TrySelfCalibrateDistanceLocked(seconds, read);
            makes = _tracker.Update(seconds, read);
            confirmedPoints = _tracker.Points;
            request = _lastShot;
            location = _invalidRelease ? null : _release;
            shotLines = _releaseLines;
            if (makes.Length > 0)
            {
                int prevMid = _planner.MidRangeDone;
                int prevThree = _planner.ThreePointDone;
                for (int i = 0; i < makes.Length; i++)
                {
                    var make = makes[i];
                    var release = make.Seconds - _lastShot is >= 0 and <= 4 ? _release : null;
                    if (release == null || !_invalidRelease)
                    {
                        makes[i] = make with { Release = release, Lines = _releaseLines };
                        _planner.RecordMake(makes[i]);
                    }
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
                    midDelta = _planner.MidRangeDone - prevMid;
                    threeDelta = _planner.ThreePointDone - prevThree;
                }
            }
        }
        flushPerformance?.Invoke();
        Observations?.Observe(hud.CaptureTicks, read, makes, request, location, shotLines, midDelta, threeDelta, confirmedPoints);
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
        bool screen = scene.Region is { Width: >= .99, Height: >= .99 };
        var streetClock = screen ? NbaFrameClock.Read(frame, scene.SourceWidth, scene.SourceHeight, stride) : null;
        var openClock = screen && !streetClock.HasValue
            ? _openCourt.Observe(scene.Sample.CaptureTicks / (double)Stopwatch.Frequency, frame, scene.SourceWidth, scene.SourceHeight, stride) : null;
        var frameClock = streetClock ?? openClock;
        var rebounds = frameClock.HasValue
            ? ReboundGlyph.Read(frame, scene.SourceWidth, scene.SourceHeight, stride) : null;
        bool violation = frameClock is { Ours: true, Seconds: > 0 and < 24 } &&
            (openClock.HasValue ? _openCourt.Stopped : NbaFrameClock.Violation(frame, scene.SourceWidth, scene.SourceHeight, stride));
        bool online, rematch, allDone;
        NbaAutopilotPhase phase;
        double seconds = scene.Sample.CaptureTicks / (double)Stopwatch.Frequency;
        bool inboundWindow;
        int? clock;
        int midDone, midTarget, threeDone, threeTarget;
        double scale;
        lock (_gate)
        {
            if (frameClock is { } sample) _tracker.ObserveClock(seconds, sample, violation, openClock.HasValue && _openCourt.OutOfBounds);
            _tracker.ObserveRebounds(seconds, rebounds);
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

        if (online || allDone) _view = null;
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
        double? ownHeight = null;
        Dictionary<CourtPoint, double>? heights = null;
        double ballHandSignal = 0;

        bool full = w >= 640 && h >= 360 && stride >= w * 4 && frame.Length >= (long)stride * h
            && scene.Region.Width >= .99 && scene.Region.Height >= .99;
        if (full && frameClock is { Seconds: > 0 and < 24 })
        {
            Observations?.OnLiveClock(scene.Sample.CaptureTicks, streetClock.HasValue);
            if (streetClock.HasValue && Observations is { } history)
                history.OnStreetScore(scene.Sample.CaptureTicks, new KingOfCourtScreens(frame, w, h, stride));
        }
        if (full && (_kingRestart?.Observe(seconds, frame, w, h, stride, streetClock)
            ?? _openRunRestart?.Observe(seconds, frame, w, h, stride, openClock, streetClock.HasValue)) is { } menu)
        {
            _view = null;
            _lines.Reset();
            _releaseCheck.Reset();
            return Record(menu.Status, menu.Active ? "AdvanceMenu" : "Wait", "", menu);
        }
        var people = scene.Sample.People;
        VisionPoint? marker = null;
        bool attacking = full && phase == NbaAutopilotPhase.OurBall && clock is > 0 and < 24;
        Span<NameplateStar> stars = stackalloc NameplateStar[6];
        int starCount = attacking ? NbaNameplate.FindStars(frame,w,h,stride,stars) : 0;
        bool defend = phase == NbaAutopilotPhase.TheirBall && !inboundWindow;
        if (defend != _defending)
        {
            _lines.Reset();
            _defensiveLines.Reset();
            _defending = defend;
            _defense.Reset();
            _bar = null;
            _hoop = null;
            _rimHold = new();
        }
        VisionMovementDecision? movement = null;
        // Only Auto lets the shared detector act. Any frame without a current result uses the color code below.
        var detected = full && scene.Objects.Drives ? scene.Objects.Detections : null;
        double aspect = w / (double)h;
        var cue = DefensiveCue.None;
        HandlerRead handler = default;
        bool watchShot = full && defend && !inboundWindow && _state.Rebound && clock is > 0 and <= 24;
        if (!watchShot) _rimFlight.Reset();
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
                cue = detected is null ? NbaDefensiveActions.Observe(courtView, foot, _ball, out handler)
                    : NbaDefensiveActions.Observe(scene.Objects, _sense, courtView.Sample.People, foot, aspect, out handler);
                Shadow.Defense(scene.Objects, courtView.Sample.People, foot, aspect, cue);
            }
            if (watchShot)
            {
                var flight = _rimFlight.Observe(seconds, frame, w, h, stride, clock == 24, detected);
                if (flight != DefensiveCue.None) cue = flight;
                Shadow.Rim(scene.Objects, seconds, frame, w, h, stride, clock == 24, flight, _rimFlight.Hoop);
            }
        }
        else if (full)
        {
            if (seconds - _barSeen > .3) _bar = null;
            if (seconds - _hoopSeen > .25) _hoop = null;
            marker = NbaNameplate.FindGauge(frame,w,h,stride,stars[..starCount])
                ?? NbaStaminaBar.Find(frame, w, h, stride, _bar)
                ?? NbaStaminaBar.Find(frame, w, h, stride, _bar, useNameplate: true);
            if (_basket.Find(seconds, frame, w, h, stride, _hoop) is { } rim && _rimHold.Accept(seconds, rim))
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
        CourtBoundary? boundary = null;
        var visible = CourtBoundary.SubjectOnly(scene, marker);
        var fit = !defend && full && _hoopSeen == seconds && _hoop is { Y: >= .17 and <= .33 } basket
            ? _lines.Locate(seconds, basket, frame, w, h, stride) : default;
        var lane = fit.Confirmed ? fit.Court : null;
        ProjectedCourt? offenseCourt = fit.Court ?? (!defend && full && _hoop is { } hoop
            ? ProjectedCourt.From(hoop, w / (double)h, scale) : null);
        if (offenseCourt is { } projection)
        {
            boundary = CourtBoundary.Measure(projection, frame, w, h, stride);
            visible = boundary.Value.Filter(scene, marker);
        }
        people = visible.Sample.People;
        var myPose = !defend && full ? _defense.ObserveSubject(visible, marker, clock == 24) : null;
        var subject = full && !defend
            ? _identity.Observe(seconds,frame,w,h,stride,marker,myPose,people,boundary) : default;
        if (attacking && myPose is not null)
        {
            if (detected is not null)
                ballHandSignal = NbaDetectedBall.Hand(NbaDetectedBall.Center(detected, _ballRead.Center, aspect), myPose, aspect, oneWrist: true);
            else
            {
                ballHandSignal = _ball.Detect(scene, myPose);
                if (ballHandSignal == 0) ballHandSignal = NbaCatchGuard.Wrist(frame,w,h,stride,myPose);
            }
            Shadow.Hand(scene.Objects, myPose, aspect, Math.Sign(ballHandSignal));
        }
        bool wrist = ballHandSignal != 0;
        var badges = NbaCatchGuard.Classify(stars[..starCount],w,h,marker);
        bool otherBadge = badges.Other;
        bool holdNotice = badges is { Own: true, Other: false } &&
            frameClock is { Ours: true, Seconds: > 0 and < 24 } && NbaCatchGuard.HoldNotice(frame,w,h,stride);
        if (!attacking) _basketball.Reset();
        var read = attacking ? _basketball.Observe(seconds,frame,w,h,stride,subject,people,badges,wrist,detected) : default;
        if (attacking) Shadow.Possession(scene.Objects, seconds, frame, w, h, stride, subject, people, badges, myPose, read);
        else Shadow.EndPossession();
        static bool AtBaseline(VisionPersonPose p) => p.Confidence >= .35 && p.Bounds.Top > .58 &&
            p.Bounds.Left + p.Bounds.Width / 2 is > .26 and < .74 &&
            p.Bounds.Top + p.Bounds.Height > .84 && p.Bounds.Height >= .13;
        // An inbounder stands outside the playable area. Inspect only this
        // narrow baseline strip for the pass, never add those poses to coverage.
        bool baseline = full && seconds - _barSeen > .55 && scene.Sample.People.Any(AtBaseline);
        bool inbound = inboundWindow && baseline;
        bool deepView = full && _hoopSeen == seconds && _hoop is { Y: < .17, X: > .4 and < .6 } &&
            frameClock is { Ours: true, Seconds: > 0 and < 24 };

        VisionPoint? feet = marker is { } current ? new(current.X, current.Y - .025)
            : subject.Valid && _hoopSeen == seconds ? subject.Foot : null;
        if (attacking && !fit.Court.HasValue && _hoop is { } obscured)
            offenseCourt = NbaLaneLines.Occluded(obscured, w / (double)h, scale, feet);
        var lines = _lines.Known;
        if (offenseCourt is { } fitted && _hoopSeen == seconds && _hoop is { Y: >= .17 and <= .33 })
        {
            lines = _lines.Observe(seconds, fitted, frame, w, h, stride, fit.Confirmed);
            _view = fit.Court.HasValue && (attacking || lane.HasValue || lines.Visible != 0)
                ? _motion.Observe(seconds, fit.Rim, lines, w, h,
                    scene.Sample.CaptureTicks, fitted.DistanceScale) : null;
        }
        else if (full && defend)
            _view = Overlay?.Measure(_defensiveLines, frame, w, h, stride, scene.Sample.CaptureTicks);
        else if (seconds - _hoopSeen is not (>= 0 and <= .25))
        {
            _lines.Reset();
            _view = null;
        }
        else if (_hoopSeen == seconds)
            _view = Overlay?.Measure(_defensiveLines, frame, w, h, stride, scene.Sample.CaptureTicks);
        if (offenseCourt is { } court)
        {
            if (marker is { } gauge) me = MarkerFeet(court, gauge);
            else if (feet is { } tracked) me = court.OnFloor(tracked.X, tracked.Y);
            if (me is { } estimate && (Math.Abs(estimate.Across) > 30 || estimate.Out is < -11 or > 94)) me = null;
            if (me is { } position)
            {
                double rawDist = position.Length / court.DistanceScale;
                if (!lane.HasValue && !NbaMidRangeGoal.InKey(position, 1) && marker.HasValue &&
                    phase == NbaAutopilotPhase.OurBall && rawDist is >= 4.0 and <= 45.0)
                {
                    lock (_gate)
                    {
                        _recentRawDists.Enqueue((seconds, rawDist));
                        while (_recentRawDists.Count > 0 && (_recentRawDists.Peek().Seconds < seconds - 5.0 || _recentRawDists.Count > 80))
                            _recentRawDists.Dequeue();
                    }
                }
            }

            if (attacking) ownHeight = NbaPoseHeight.Estimate(court, myPose, w / (double)h);
            foreach (var p in people)
            {
                if (p.Confidence < .35 || ReferenceEquals(p, myPose)) continue;
                var point = court.OnFloor(p.Bounds.Left + p.Bounds.Width * .5, p.Bounds.Top + p.Bounds.Height);
                if (me is { } own && (point - own).Length <= 1.5) continue;
                others.Add(point);
                if (attacking && NbaPoseHeight.Estimate(court, p, w / (double)h) is { } height)
                    (heights ??= [])[point] = height;
            }
        }

        var pressure = attacking && full && offenseCourt is { } picture && _hoopSeen == seconds &&
            me is { Out: >= -5 and <= 30 } here && _state.Creation.AvoidContestedShots
            ? NbaPressureRing.Find(frame, w, h, stride, picture, here) : null;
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
            _laneVisible = lane.HasValue;
            _planner.Creation.Lines = lines;
            _lastMarker = marker;
            double projectionError = !marker.HasValue ? 1.6 : _hoopSeen == seconds && lane.HasValue ? .6 : 1.2;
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
            _otherBadge = otherBadge;
            _subject = subject;
            _ballRead = read;
            bool possibleContact = read.NearPlayer || read.Incoming || read.Contested;
            _passer = phase == NbaAutopilotPhase.OurBall && _tracker.HandlerFoot(seconds) is { } label &&
                me is { } player && offenseCourt is { } floor && _hoopSeen == seconds
                ? NbaPassingLane.Locate(floor, label, player, others) : null;
            _clearLane = _passer is { } from && me is { } receiver && NbaPassingLane.Open(from, receiver, others);
            _holdNotice = holdNotice;
            bool mine = _tracker.ObserveControl(seconds, badges, read, holdNotice);
            bool rebounding = _tracker.RecentRebound(seconds);
            // A lost marker cannot turn our own name into another handler.
            // Require two separate, current badges on consecutive observations.
            bool safeCall = subject.Valid && _tracker.OtherConfirmedNow(seconds) &&
                !rebounding && !mine && frameClock is { Ours: true, Seconds: > 0 and < 24 };
            if (!mine)
            {
                possibleContact |= _tracker.PendingContact(seconds);
                _hand = 0;
                ballHandSignal = 0;
            }
            // Add pressure only to the shot planner, after identity, control and pass decisions.
            _pressureRing = mine ? pressure : null;
            var coverage = _pressureRing is { } threat && !others.Any(p => (p - threat).Length < 1.5)
                ? new List<CourtPoint>(others) { threat } : others;
            bool valid = !cameraCut && !_onlineDetected && !_planner.AllGoalsFinished && !inbound &&
                _tracker.Phase == NbaAutopilotPhase.OurBall && _tracker.Clock is > 0 and < 24 &&
                mine && me.HasValue && (marker.HasValue || subject.Source is "pixels" or "appearance") &&
                _hoopSeen == seconds;
            var cornerFeet = attacking && me is { } spot && lines.InCorner(spot) && lane is { } floorView
                ? NbaCornerFeet.Observe(floorView, lines, spot, marker, myPose)
                : new NbaCornerFeet(null, null, true);
            decision = _planner.Decide(seconds, phase, mine, ballHandSignal, clock, me, coverage, rematch, inbound && !rebounding, movement, cue,
                moves: mine ? _feedback : _feedback with { DribblesAvailable = false, QuickStopAvailable = false },
                projectionError: projectionError, inboundWindow: inboundWindow,
                teammateHasBall: safeCall && (_state.DontPass || (_passer.HasValue && _tracker.CanCall(seconds))),
                outOfBounds: _tracker.OutOfBounds, defensiveReset: _tracker.DefensiveReset,
                ballNearHands: possibleContact || _tracker.PossibleCatch(seconds), handler: handler, passer: _passer,
                deepView: deepView, frontView: _hoopSeen == seconds && _hoop is { Y: >= .23 },
                observation: new(ownHeight, heights, coverage == others ? null : _pressureRing,
                    BlockScreen: !valid || rebounding || seconds - _lastShot <= 3, Feet: cornerFeet));
            if (_state.DontPass)
            {
                // A repeat is only for the two edges of the inbound. A
                // catch on the next pose must cancel the second edge too.
                bool protectedBall = rebounding || mine || possibleContact || _planner.PassCallsBlockedByCatch;
                if (protectedBall || (!decision.PressInbound && !safeCall && !decision.RepeatTap))
                    decision = decision with { PressCallForPass = false, RepeatTap = false };
            }
            action = Dispatch(ref decision, valid && mine, me, seconds, coverage.Count > 0);
            if (decision.TriggerAutoGreen && me is { } at)
            {
                bool confirmed = valid && action == null && _planner.Creation.WithinRange(decision.GoalKind, at) &&
                    lines.Eligible(decision.GoalKind, at, projectionError);
                if (!confirmed) _releaseCheck.Reset();
                bool stable = confirmed && _releaseCheck.Confirm(seconds, decision.GoalKind, at, lines,
                    projectionError, _state.Creation.Limit(decision.GoalKind));
                if (!stable)
                    decision = new(NbaAutopilotAction.Wait, decision.GoalKind, "Settling at the shot location.");
                else if (seconds - _lastShot <= 3)
                    decision = new(NbaAutopilotAction.Wait, decision.GoalKind, "Waiting for the previous shot.");
                else
                {
                    _releaseGap = coverage.Count > 0 ? _planner.Creation.Gap(at) : null;
                    _invalidRelease = false;
                    _release = me;
                    _releaseLines = lines;
                    _lastShot = seconds;
                }
            }
            else _releaseCheck.Reset();
        }

        string goalPrefix = decision.GoalKind == NbaThreePointGoal.Kind
            ? $"3-Point ({threeDone}/{threeTarget})"
            : decision.GoalKind == NbaMidRangeGoal.Kind
                ? $"Mid-Range ({midDone}/{midTarget})"
                : phase == NbaAutopilotPhase.TheirBall ? "Defense" : "Autopilot";
        string status = $"v{PluginVersion} {goalPrefix} · {decision.Reason}";

        var output = ToOutput(status, decision) with { ActionRequest = action };
        // Activate an unlocked GOAT Skill only while nothing else needs the controller. A shot,
        // a move, a deflected right stick and every other button come first.
        if (action != null || output is { TriggerVisionAction: true } or { RepeatTap: true } or not { TapButton: 0, RightX: 0, RightY: 0 })
            _controllerUsed = seconds;
        bool unlocked = full && NbaGoatSkill.Unlocked(frame, w, h, stride);
        if (_goatSkill.Press(seconds, unlocked, frameClock is { Seconds: > 0 and < 24 } && seconds - _controllerUsed > .3 && seconds - _lastShot > 3))
            output = output with { TapButton = ControlId.RightStick, TapDurationMs = 110, Status = $"{status} Activating the GOAT Skill." };
        return Record(decision.Reason, decision.Action.ToString(), decision.GoalKind, output);
    }

    // The gauge is drawn on the floor in front of the player. Step back from it on
    // the floor, not up the picture, which moves outward along a receding sideline
    // and covers a different distance at every depth. Recorded shots put the shoes
    // 2.7 ft behind it.
    internal static CourtPoint MarkerFeet(ProjectedCourt court, VisionPoint gauge) =>
        court.OnFloor(gauge.X, gauge.Y) - new CourtPoint(0, 2.7);

    internal static VisionAutopilotDecision ToOutput(string status, NbaAutopilotDecision decision) => new(
            Status: status,
            X: decision.StickX,
            Y: decision.StickY,
            Active: decision.Action is not NbaAutopilotAction.Wait,
            TapButton: decision.Action switch
            {
                NbaAutopilotAction.Steal => ControlId.X,
                NbaAutopilotAction.Rebound when decision.Jump => ControlId.Y,
                NbaAutopilotAction.MoveToSpot when decision.HoldScreen => ControlId.LeftBumper,
                _ when decision.PressInbound || decision.PressCallForPass || decision.PressAdvanceMenu => ControlId.A,
                _ => 0
            },
            // Studio renews the same button on every fresh pose without an up edge.
            TapDurationMs: decision.HoldScreen ? 180 : decision.PressInbound ? NbaAutopilotPlanner.InboundTapMs : 70,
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
                    ? (p.Out > 41.75 ? "Backcourt" : _planner.Creation.Lines.Zone(p).ToString()) : null,
                across = _lastPosition?.Across,
                outFt = _lastPosition?.Out,
                laneVisible = _laneVisible,
                lineMask = _planner.Creation.Lines.Visible, heldMask = _planner.Creation.Lines.Held,
                paintLeft = _planner.Creation.Lines.Lane(-1), paintRight = _planner.Creation.Lines.Lane(1),
                freeThrow = _planner.Creation.Lines.Top, arcTop = _planner.Creation.Lines.Radius(0),
                activeGoal = _lastGoal,
                passer = _passer, clearLane = _clearLane,
                actionNotice = _actionNotice,
                ballHand = _hand, playerSource = _subject.Source, trackedFoot = _subject.Valid ? _subject.Foot : (VisionPoint?)null,
                ballCenter = _ballRead.Center, nearPlayer = _ballRead.NearPlayer,
                atHandler = _ballRead.AtHandler, incoming = _ballRead.Incoming, contested = _ballRead.Contested,
                contact = _ballRead.PlayerContact, handlerContact = _ballRead.HandlerContact,
                mine = _tracker.ConfirmedControl, holdNotice = _holdNotice,
                passCallsBlockedByCatch = _planner.PassCallsBlockedByCatch,
                returnCalls = _planner.ReturnCalls, otherHandlerVisible = _otherBadge,
                frameClock = _tracker.HasFrameClock(_lastPose),
                reboundDetected = _tracker.RecentRebound(_lastPose),
                autopilotVersion = PluginVersion,
                ballDetector = Shadow.Export(),
                defender = _planner.Creation.Defender,
                estimatedPlayerHeightFt = _planner.Creation.PlayerHeightFt,
                tallerDefender = _planner.Creation.TallerDefender,
                screenActive = _planner.Creation.ScreenActive,
                corner = _planner.Creation.Corner,
                pressureRing = _pressureRing,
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
                autoStartKingOfCourt = _state.AutoStartKingOfCourt,
                autoStartOpenRun = _state.AutoStartOpenRun,
                dontPass = _state.DontPass,
                callForPassIntervalSeconds = _state.CallForPassIntervalSeconds,
                rebound = _state.Rebound,
                sitPaint = _sitPaint,
                attemptSteals = _state.AttemptSteals,
                distanceScale = Math.Round(_distanceScale, 3),
                calibrationSamples = _calibrationSamples,
            }, JsonSerializerOptions.Web);
        }
    }
}
