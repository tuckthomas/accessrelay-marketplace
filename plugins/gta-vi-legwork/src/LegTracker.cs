using System.Diagnostics;
using AccessRelayStudio.Core;

namespace AccessRelay.GtaViLegwork;

internal sealed class LegTracker(LegSettings settings) : IVisionMovementTracker
{
    private sealed class Person(int id, LegPose pose, long ticks)
    {
        internal readonly int Id = id;
        internal LegPose Pose = pose;
        internal long Seen = ticks;
        internal int Shots;
    }

    private readonly List<Person> _people = new();
    private readonly List<LegPose> _visible = new();
    private readonly List<Person> _available = new();
    private Person? _target;
    private int _request, _acknowledged, _completed;
    private long _aligned, _lastShot, _lastHud;
    private int? _lastMagazine, _before;
    private int _stable, _misses;
    private bool _waiting;

    public VisionMovementDecision Analyze(in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride)
    {
        int? magazine = new Magazine(frame, scene.SourceWidth, scene.SourceHeight, stride).Read();
        return Track(scene.Sample.People, scene.Sample.CaptureTicks, (double)scene.SourceWidth / scene.SourceHeight,
            magazine, scene.LastRightTriggerPulse, scene.HorizontalFlicks);
    }

    private static double Ms(long now, long then) => (now - then) * 1000.0 / Stopwatch.Frequency;
    private void Associate(VisionPersonPose[] poses, long now, double aspect)
    {
        _visible.Clear();
        foreach (var pose in poses)
        {
            if (LegPose.Locate(pose) is not { } leg) continue;
            int duplicate = -1;
            for (int i = 0; i < _visible.Count; i++)
            {
                var old = _visible[i];
                if (LegPose.Distance(old.X - leg.X, old.Y - leg.Y, aspect) < .012)
                { duplicate = i; break; }
            }
            if (duplicate < 0) _visible.Add(leg);
            else if (_visible[duplicate].Quality < leg.Quality) _visible[duplicate] = leg;
        }

        // Match the closest pair first, independent of model output order.
        // Keep missing and completed identities for the rest of this LT hold.
        while (_visible.Count > 0)
        {
            int index = -1;
            Person? match = null;
            double best = double.MaxValue;
            foreach (var person in _people)
            {
                if (person.Seen == now) continue;
                var old = person.Pose;
                for (int i = 0; i < _visible.Count; i++)
                {
                    var leg = _visible[i];
                    double ratio = leg.Height / old.Height;
                    if (ratio is < .55 or > 1.8) continue;
                    double distance = LegPose.Distance(leg.X - old.X, leg.Y - old.Y, aspect);
                    if (distance > .022 + Math.Min(.045, Ms(now, person.Seen) * .00055)) continue;
                    double cost = distance + Math.Abs(Math.Log(ratio)) * .035;
                    if (cost >= best) continue;
                    index = i;
                    match = person;
                    best = cost;
                }
            }
            if (match == null) break;
            match.Pose = _visible[index];
            match.Seen = now;
            _visible.RemoveAt(index);
        }
        foreach (var leg in _visible)
            if (_people.Count < 64) _people.Add(new(_people.Count + 1, leg, now));
        _available.Clear();
        foreach (var person in _people)
            if (person.Seen == now && person.Shots < settings.ShotsPerTarget) _available.Add(person);
        _available.Sort(static (a, b) => a.Pose.X.CompareTo(b.Pose.X));
    }

    private VisionMovementDecision Pause(string message, bool release = false)
    {
        _aligned = 0;
        return new(message, ReleaseRequired: release);
    }

    internal VisionMovementDecision Track(VisionPersonPose[] poses, long now, double aspect, int? magazine,
        int lastPulse, int flicks = 0)
    {
        if (lastPulse > _acknowledged)
        {
            _acknowledged = lastPulse;
            _lastShot = now;
            _waiting = true;
            _aligned = 0;
        }
        _stable = magazine.HasValue && magazine == _lastMagazine ? _stable + 1 : 1;
        _lastMagazine = magazine;
        if (!magazine.HasValue)
        {
            if (_lastHud != 0 && Ms(now, _lastHud) > 750)
                return Pause("Ammunition display lost. Release LT to reset.", true);
            return Pause("Waiting for the ammunition display.");
        }
        _lastHud = now;
        Associate(poses, now, aspect);

        // Credit only rounds spent after an acknowledged automatic press.
        // Require two matching readings so the transition animation cannot
        // complete a target. Never transfer unconfirmed shots to a new person.
        if (_waiting)
        {
            if (_stable >= 2 && magazine < _before && _target != null)
            {
                int spent = _before!.Value - magazine.Value;
                _target.Shots += spent;
                _waiting = false;
                _misses = 0;
                if (_target.Shots >= settings.ShotsPerTarget)
                {
                    _completed++;
                    _available.Remove(_target);
                    _target = null;
                    _aligned = 0;
                    flicks = 0;
                }
            }
            else if (_stable >= 2 && magazine > _before)
                return Pause("Magazine changed. Release LT to reset.", true);
            else if (Ms(now, _lastShot) >= 800 && _stable >= 2)
            {
                _waiting = false;
                if (++_misses >= 2) return Pause("No round detected. Check the weapon and release LT.", true);
            }
        }
        if (magazine == 0) return Pause("Magazine empty. Reload and release LT.", true);
        if (_target != null && _target.Seen != now)
        {
            if (_waiting || Ms(now, _target.Seen) <= 900) return Pause("Leg hidden. Waiting for a clear view.");
            return Pause("Target lost before the last round. Release LT to reset.", true);
        }
        if (_target == null)
        {
            double best = _completed == 0 ? settings.Radius / 100.0 : double.MaxValue;
            foreach (var candidate in _available)
            {
                var p = candidate.Pose.Aim;
                double d = LegPose.Distance(p.X - .5, p.Y - .5, aspect);
                if (d > best) continue;
                best = d;
                _target = candidate;
            }
            _aligned = 0;
            if (_target == null)
                return _completed > 0 ? Pause("No more visible targets. Release LT to start again.", true)
                    : Pause("Looking for a visible leg near the crosshair.");
        }
        if (flicks != 0 && !_waiting && _available.Count > 1)
        {
            int n = _available.Count;
            _target = _available[(_available.IndexOf(_target) + flicks % n + n) % n];
            _aligned = 0;
        }

        var leg = _target.Pose;
        double dx = leg.Aim.X - .5, dy = (.5 - leg.Aim.Y) / aspect;
        double error = Math.Sqrt(dx * dx + dy * dy);
        double tolerance = Math.Clamp(leg.Height / aspect * .045, .0025, .009);
        bool centered = error <= tolerance;
        double speed = centered ? 0 : Math.Min(.85, .125 + settings.Strength / 100d * Math.Min(1, error * 6));
        double scale = speed / Math.Max(.0001, error);
        if (!centered || _waiting || _stable < 2) _aligned = 0;
        else if (_aligned == 0) _aligned = now;
        int request = 0;
        if (_aligned != 0 && Ms(now, _aligned) >= 65 && (_lastShot == 0 || Ms(now, _lastShot) >= 320))
        {
            if (_request == _acknowledged) _request++;
            _before = magazine;
            request = _request;
        }
        string status = _waiting ? "Checking ammunition" : centered ? "On target" : "Aiming";
        return new($"{status} · Target {_target.Id} · {_target.Shots}/{settings.ShotsPerTarget} rounds · {_completed} complete",
            dx * scale, dy * scale, Tracked: true) { Target = leg.Aim, RightTriggerPulse = request };
    }
}
