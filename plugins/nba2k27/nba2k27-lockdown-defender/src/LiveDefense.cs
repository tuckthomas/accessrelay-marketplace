using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record DefenseOptions(double Distance = 5, double Aggression = 85, double Prediction = 200, double Smoothing = 30,
    bool SmartLt = true, bool HandsUp = true, bool Rebound = true, bool AttemptSteals = false, string DefenseMode = "sagZone",
    bool SitPaint = false)
{
    internal static DefenseOptions Read(JsonElement value)
    {
        var options = value.Deserialize<DefenseOptions>(JsonSerializerOptions.Web) ?? throw new InvalidDataException("Missing defense settings.");
        if (!(options.Distance is >= 2 and <= 10 && options.Aggression is >= 10 and <= 100 &&
            options.Prediction is >= 0 and <= 350 && options.Smoothing is >= 0 and <= 85 && options.DefenseMode is "sagZone" or "ballHandler"))
            throw new InvalidDataException("Check the defensive movement settings.");
        return options;
    }
}

internal sealed class LiveDefense : IVisionMovementTracker
{
    private readonly DefenseOptions _options;
    private readonly CoordinatedDefense? _paint;
    private readonly NbaLockdownDefender _defender = new();
    private readonly DefensiveTracking _tracking = new();
    private readonly DefensiveStance _stance = new();
    private long _last, _lastGuard;
    private double _x, _y;
    private bool _tracked, _lost;

    internal LiveDefense(DefenseOptions options, BallComparison? comparison = null)
    {
        _options = options;
        if (options.SitPaint) _paint = new(false, options, comparison);
        _defender.Toggle();
    }

    public VisionMovementDecision Analyze(in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride)
    {
        if (_lost) return new("Lock lost. Release and hold again.");
        var now = scene.Sample.CaptureTicks;
        int w = scene.SourceWidth, h = scene.SourceHeight;
        if (_last != 0 && (now <= _last || Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds > 200))
            return Lose("Video interrupted.");
        _last = now;
        if (w < 640 || h < 360 || stride < w * 4 || frame.Length < (long)stride * h || scene.Region.Width < .99 || scene.Region.Height < .99)
            return Lose("Waiting for a full court view.");
        if (_paint != null)
        {
            var move = _paint.Analyze(scene, frame, stride);
            if (!move.Tracked || _paint.WorldPosition is not { } at) return Lose(move.Status);
            _tracked = true;
            double speed = Math.Sqrt(move.X * move.X + move.Y * move.Y);
            double distance = new CourtPoint(at.X, at.Y).Length;
            bool plant = _options.SmartLt && _stance.Update(now / (double)Stopwatch.Frequency, distance, speed, move.Sprint);
            return move with
            {
                Assist = new(plant ? .8 : 0, 0, 0, _options.HandsUp && distance <= 8 && !move.Sprint
                    ? short.MaxValue : (short)0, .12, true)
            };
        }
        var (hoop, marker, _) = _tracking.Observe(now / (double)Stopwatch.Frequency, frame, w, h, stride);
        var floor = hoop is { } rim && ProjectedCourt.From(rim, w / (double)h) is { } court
            ? CourtBoundary.Measure(court, frame, w, h, stride).Filter(scene, marker) : CourtBoundary.SubjectOnly(scene, marker);
        var view = _defender.Analyze(floor, hoop, marker);
        if (hoop is null || marker is null || view.MyPose is null || view.MatchupPose is null ||
            view.Me is not { } me || view.Matchup is not { } other || view.State != "guarding")
        {
            // Keep a held matchup through brief occlusion, but never replay a stale stick.
            if (_tracked && view.MatchupPose is not null && Stopwatch.GetElapsedTime(_lastGuard, now).TotalSeconds <= .4)
            {
                _x = _y = 0;
                return new("Reacquiring matchup.");
            }
            return Lose(view.State switch
            {
                "noHoop" => "Looking for the basket.",
                "nobodyClose" => "Nobody in range. Release and hold again.",
                "choosing" => "Looking for the closest matchup.",
                _ => "Waiting for both players and your stamina bar."
            });
        }
        _lastGuard = now;
        var wish = NbaDefensePlan.Decide(me, other, view.Others, _options.Prediction / 1000, _options.Distance);
        double previous = _tracked && wish.Reason != "set" ? _options.Smoothing / 100 : 0;
        double gain = (1 - previous) * _options.Aggression / 100;
        _x = previous * _x + gain * wish.StickX;
        _y = previous * _y + gain * wish.StickY;
        _tracked = true;
        bool hold = _options.SmartLt && _stance.Update(now / (double)Stopwatch.Frequency,
            (me.At - other.At).Length, Math.Sqrt(_x * _x + _y * _y), false);
        return new VisionMovementDecision("Guarding. Release to stop. Moving the stick overrides steering.", _x, _y, true)
        {
            Assist = new(hold ? .8 : 0, 0, 0, _options.HandsUp ? short.MaxValue : (short)0, .12, true)
        };
    }

    private VisionMovementDecision Lose(string message)
    {
        _lost = _tracked;
        return new(_lost ? "Lock lost. Release and hold again." : message, ReleaseRequired: _lost);
    }
}
