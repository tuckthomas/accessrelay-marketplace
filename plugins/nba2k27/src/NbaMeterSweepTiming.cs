using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed record NbaMeterSweep(double[] Levels, double[] Times)
{
    internal static ReadOnlySpan<double> StandardLevels => [.20, .32, .46, .64, .80, 1];
    internal static NbaMeterSweep FromLegacy(double[] times) => new(StandardLevels.ToArray(), times);
    internal static bool IsValid(NbaMeterSweep? sweep)
    {
        if (sweep?.Levels is not { Length: >= 4 and <= 6 } levels || sweep.Times is not { } times
            || times.Length != levels.Length || levels[0] < StandardLevels[0] || levels[^1] != 1
            || times[0] != 0 || times[^1] > 3000) return false;
        for (int i = 0; i < levels.Length; i++)
            if (!double.IsFinite(levels[i]) || !double.IsFinite(times[i])
                || i > 0 && (levels[i] <= levels[i - 1] || times[i] - times[i - 1] < 2)) return false;
        return true;
    }
}

// Landmarks are times relative to the first observed fill level, independent of the paddle press.
internal sealed class NbaMeterSweepTiming(double target)
{
    internal const int Capacity = 5;
    private readonly Queue<NbaMeterSweep> _completed = new();
    private readonly Queue<NbaMeterSweep> _graySweeps = new();
    private readonly double[] _levels = new double[NbaMeterSweep.StandardLevels.Length];
    private readonly double[] _crossings = new double[NbaMeterSweep.StandardLevels.Length];
    private readonly (double Time, double Progress)[] _samples = new (double, double)[12];
    private int _crossingCount, _nextLevel, _sampleCount, _readingCount;
    private bool _finished, _canLearn = true, _useOpeningCrossing, _gray;
    private double _highTime, _highProgress, _lastTime, _openingHeight;
    private NbaMeterDetector.Measurement? _previous;
    // Gray meters can bootstrap from verified sweeps. Their own observations
    // stay local to this session and never replace a measured-cap reference.
    private readonly Queue<NbaMeterSweep> _baseline = new();
    private bool _baselineSeeded;
    // Four independent measured rises at the default 75% prediction target.
    // These are elapsed times at the standard fill landmarks, never press
    // deadlines, success labels or saved calibration for a particular player.
    private static readonly Queue<NbaMeterSweep> PostFadeReferences = new(new[]
    {
        NbaMeterSweep.FromLegacy([0, 83.2, 157.4, 234.3, 299.0, 367.7]),
        NbaMeterSweep.FromLegacy([0, 81.1, 156.4, 237.1, 292.7, 367.1]),
        NbaMeterSweep.FromLegacy([0, 83.3, 155.4, 232.8, 296.9, 367.6]),
        NbaMeterSweep.FromLegacy([0, 81.6, 155.4, 235.2, 296.5, 368.4])
    });
    internal const double PostFadeTarget = .75;
    private bool _postFade;
    private const double MinPace = .92, MaxPace = 1.08;
    // Measure well past that range, so a shot outside it is recognized
    // instead of being fitted to the nearest permitted pace.
    private const double MinForecastPace = .7, MaxForecastPace = 1.4;
    // Ordinary difference in pace between two shots of the same type.
    private const double PaceVariation = .02;

    // Null means we are still measuring the opening. A fast first interval
    // releases a normal LT-held jumper before its first forecast. The second
    // interval also covers late acquisition between 15% and 24% fill.
    internal bool? IsPostFadeOpening(double progress)
    {
        if (_finished || target != PostFadeTarget) return false;
        if (progress < .32 * target) return null;
        int lower = Array.IndexOf(_levels, .32, 0, _crossingCount);
        if (lower < 0) return false;
        if (lower > 0 && _levels[lower - 1] == .20 &&
            !Fits(_crossings[lower] - _crossings[lower - 1], 1)) return false;
        if (progress < .46 * target) return null;
        int upper = lower + 1;
        return _sampleCount >= 5 && upper < _crossingCount && _levels[upper] == .46 &&
            Fits(_crossings[upper] - _crossings[lower], 2);

        static bool Fits(double elapsed, int end)
        {
            foreach (var curve in PostFadeReferences)
            {
                double interval = curve.Times[end] - curve.Times[end - 1];
                if (elapsed >= interval * MinPace && elapsed <= interval * MaxPace) return true;
            }
            return false;
        }
    }
    internal void SeedFrom(NbaMeterSweepTiming source)
    {
        var seed = source._completed.Count >= 2 ? source._completed : source._baseline;
        if (_baseline.Count > 0 || seed.Count < 2) return;
        foreach (var curve in seed) _baseline.Enqueue(curve);
        _baselineSeeded = true;
    }
    internal void SeedBaseline(IEnumerable<NbaMeterSweep> sweeps)
    {
        if (_baseline.Count > 0 || _completed.Count >= 2) return;
        foreach (var curve in sweeps.Where(NbaMeterSweep.IsValid).Take(Capacity)) _baseline.Enqueue(curve);
        _baselineSeeded = _baseline.Count > 0;
    }
    private Queue<NbaMeterSweep> References =>
        _gray && _graySweeps.Count >= 2 ? _graySweeps :
        _completed.Count < 2 && _baseline.Count >= 2 ? _baseline :
        _postFade && _completed.Count < 2 ? PostFadeReferences :
        _gray && _completed.Count < 2 ? _graySweeps : _completed;
    private (long Generation, long Token)? _awaitGrade;
    private readonly record struct UngradedSweep(long Generation, long Token, NbaMeterSweep Sweep, bool Gray);
    // A grade often arrives after the next press. Keep a few sweeps until then.
    private const int UngradedCapacity = 4;
    private readonly List<UngradedSweep> _ungraded = [];

    // Only keep a pending sweep once the host accepts its own feedback.
    internal void StartShot(NbaShotTiming timing, VisionSignalContext context, bool awaitGrade)
    {
        Resolve(timing);
        _awaitGrade = awaitGrade ? (context.SessionGeneration, context.ShotToken) : null;
        BeginHold();
    }

    internal void Resolve(NbaShotTiming timing)
    {
        for (int i = 0; i < _ungraded.Count; i++)
        {
            var shot = _ungraded[i];
            if (!timing.Confirmed(shot.Generation, shot.Token)) continue;
            Add(shot.Sweep, shot.Gray);
            _ungraded.RemoveAt(i--);
        }
    }

    // When a profile stalls without firing a stroke (or borrowed sibling curves
    // fail to schedule), replace seeded curves and rotate in own observed rises.
    internal void ResolveUnstroked()
    {
        // Earlier sweeps in the list did fire a stroke and still await a grade.
        int latest = _ungraded.FindIndex(shot => _awaitGrade == (shot.Generation, shot.Token) && !shot.Gray);
        if (latest < 0) return;
        var pending = _ungraded[latest];
        _ungraded.RemoveAt(latest);
        if (_completed.Count >= 2) return;
        if (_baselineSeeded)
        {
            _baseline.Clear();
            _baselineSeeded = false;
        }
        else if (_baseline.Count >= 2)
        {
            _baseline.Dequeue();
        }
        _baseline.Enqueue(pending.Sweep);
    }

    // Selection can happen after a confirmed gray opening or the first
    // landmark. Retain all of this rise without sharing either group's cache.
    internal void AdoptOpening(NbaMeterSweepTiming source)
    {
        _awaitGrade = source._awaitGrade;
        _previous = source._previous;
        _crossingCount = source._crossingCount;
        _nextLevel = source._nextLevel;
        _sampleCount = source._sampleCount;
        _readingCount = source._readingCount;
        _finished = source._finished;
        _canLearn = source._canLearn;
        _useOpeningCrossing = source._useOpeningCrossing;
        _gray = source._gray;
        _highTime = source._highTime;
        _highProgress = source._highProgress;
        _lastTime = source._lastTime;
        _openingHeight = source._openingHeight;
        source._levels.CopyTo(_levels, 0);
        source._crossings.CopyTo(_crossings, 0);
        source._samples.CopyTo(_samples, 0);
    }

    internal NbaMeterForecast.Estimate? AdoptPostFade(NbaMeterSweepTiming opening,
        NbaMeterDetector.Measurement meter, double time)
    {
        // The current reading is already included. Re-evaluate that sample
        // with the new references without advancing the detector twice.
        AdoptOpening(opening);
        _postFade = true;
        return Estimate(meter, time);
    }

    private void Add(NbaMeterSweep sweep, bool gray)
    {
        var completed = gray ? _graySweeps : _completed;
        completed.Enqueue(sweep);
        if (completed.Count > Capacity) completed.Dequeue();
        if (!gray) HasNewSweeps = true;
    }
    internal int CompletedSweeps => References.Count;
    internal bool HasNewSweeps { get; private set; }
    internal bool Finished => _finished;

    internal void BeginHold(bool learn = true, bool useOpeningCrossing = false)
    {
        _crossingCount = _nextLevel = _sampleCount = _readingCount = 0;
        _finished = false;
        _gray = false;
        _canLearn = learn;
        _useOpeningCrossing = useOpeningCrossing;
        _previous = null;
    }

    internal void Reset()
    {
        BeginHold();
        _awaitGrade = null;
        _ungraded.Clear();
        _completed.Clear();
        _baseline.Clear();
        _baselineSeeded = false;
        _postFade = false;
        _graySweeps.Clear();
        HasNewSweeps = false;
    }

    internal void Restore(IEnumerable<NbaMeterSweep> sweeps)
    {
        Reset();
        foreach (var sweep in sweeps.Where(NbaMeterSweep.IsValid).TakeLast(Capacity)) _completed.Enqueue(sweep);
    }

    internal NbaMeterSweep[] Snapshot() => _completed.ToArray();

    internal NbaMeterForecast.Estimate? Observe(NbaMeterDetector.Measurement? reading, bool ambiguous, double time, bool trackingAcquired, bool canRestartRise = false)
    {
        if (ambiguous)
        {
            if (trackingAcquired) _finished = true;
            else if (!_finished) BeginHold();
            return null;
        }
        if (_finished || reading is not { MeasuredFill: true } meter) return null;
        // A settling rail can briefly report a second, lower fill edge at the bottom.
        // Refit from the new edge only while identity is continuous and no stroke is scheduled.
        if (canRestartRise && _previous is { } prior && _highProgress < target * .5 && _highProgress - meter.Progress > .07
            && time > _lastTime && time - _lastTime <= 70 && meter.Height / prior.Height is >= .8 and <= 1.25
            && Math.Abs(meter.Bounds.Left - prior.Bounds.Left) <= .08 && Math.Abs(meter.Bounds.Top - prior.Bounds.Top) <= .08)
            BeginHold(learn: false);
        var standard = NbaMeterSweep.StandardLevels;
        // Require continued contraction. A single step to a stable height
        // already gives a usable edge and must not erase the opening samples.
        if (canRestartRise && _canLearn && CompletedSweeps >= 2 && _sampleCount >= 2 && _previous is { } opening &&
            meter.Progress < standard[1] * target && meter.Progress >= _highProgress &&
            opening.Height < .98 * _openingHeight && meter.Height < .97 * _openingHeight &&
            meter.Height <= opening.Height - .5 &&
            time > _lastTime && time - _lastTime <= 70 && meter.Height / opening.Height is >= .8 and <= 1.25 &&
            Math.Abs(meter.Bounds.Left - opening.Bounds.Left) <= .08 && Math.Abs(meter.Bounds.Top - opening.Bounds.Top) <= .08)
            BeginHold(learn: false);
        // A physical sweep uses the same units with or without a colored cap.
        // Only legacy readings depend on the inferred tip.
        bool gray = meter.InferredCap && !meter.Geometry.HasValue;
        if (_readingCount == 0) _gray = gray;
        else if (gray != _gray) _canLearn = false;
        _readingCount++;
        if (_previous is not { } previous)
        {
            // Record where the fill actually appeared. Earlier crossings cannot be recovered.
            double firstLevel = meter.Progress / target;
            if (firstLevel >= standard[0]) _useOpeningCrossing = false;
            if (firstLevel >= standard[0] && firstLevel < 1)
            {
                _levels[0] = firstLevel;
                _crossings[0] = time;
                _crossingCount = 1;
            }
            while (_nextLevel < standard.Length && standard[_nextLevel] <= firstLevel) _nextLevel++;
            _highTime = time;
            _highProgress = meter.Progress;
        }
        else
        {
            if (time <= _lastTime || time - _lastTime > 70 || meter.Progress < _highProgress - .07
                || meter.Height / previous.Height is < .8 or > 1.25
                || !meter.ConfirmedRelocation && (Math.Abs(meter.Bounds.Left - previous.Bounds.Left) > .08
                    || Math.Abs(meter.Bounds.Top - previous.Bounds.Top) > .08))
            {
                _finished = true;
                return null;
            }
            if (meter.Progress > _highProgress)
            {
                while (_nextLevel < standard.Length && standard[_nextLevel] * target <= meter.Progress)
                {
                    double level = standard[_nextLevel++];
                    double fraction = (level * target - _highProgress) / (meter.Progress - _highProgress);
                    double crossing = _highTime + fraction * (time - _highTime);
                    if (_useOpeningCrossing && _crossingCount == 0)
                    {
                        double pixel = 1 / (meter.Height * .9);
                        _useOpeningCrossing = previous.Score >= .65 && meter.Score >= .65 &&
                            level == standard[0] && level * target - _highProgress >= pixel
                            && meter.Progress - level * target >= pixel;
                    }
                    if (_crossingCount > 0 && crossing - _crossings[_crossingCount - 1] < 2) continue;
                    _levels[_crossingCount] = level;
                    _crossings[_crossingCount++] = crossing;
                }
                _highTime = time;
                _highProgress = meter.Progress;
            }
        }
        _previous = meter;
        _lastTime = time;
        if (meter.Progress >= target)
        {
            if (_canLearn && _readingCount >= 5 && _crossingCount >= 4 && _crossings[_crossingCount - 1] - _crossings[0] >= 75)
            {
                var times = _crossings[.._crossingCount];
                for (int i = 0; i < times.Length; i++) times[i] -= _crossings[0];
                var sweep = new NbaMeterSweep(_levels[.._crossingCount], times);
                if (NbaMeterSweep.IsValid(sweep))
                {
                    if (_awaitGrade is { } shot)
                    {
                        _ungraded.Add(new(shot.Generation, shot.Token, sweep, _gray));
                        if (_ungraded.Count > UngradedCapacity) _ungraded.RemoveAt(0);
                    }
                    else Add(sweep, _gray);
                }
            }
            _finished = true;
            return null;
        }
        if (meter.Progress < standard[0] * target || meter.Score < .65) return null;
        if (_sampleCount == _samples.Length)
        {
            Array.Copy(_samples, 1, _samples, 0, _samples.Length - 1);
            _sampleCount--;
        }
        if (_sampleCount == 0) _openingHeight = meter.Height;
        _samples[_sampleCount++] = (time, meter.Progress);
        return Estimate(meter, time);
    }

    private NbaMeterForecast.Estimate? Estimate(NbaMeterDetector.Measurement meter, double time)
    {
        if (CompletedSweeps < 2) return null;
        // The confirmed opening can straddle the first saved landmark.
        // Its crossing requires observations on both sides of that mark.
        if (_gray && _useOpeningCrossing && _sampleCount == 3 && _crossingCount > 0 &&
            time - _crossings[0] >= 90)
            return Match(meter, time);
        if (_sampleCount < 4 || time - _samples[0].Time < 48 ||
            meter.Progress - _samples[0].Progress < .12 * target) return null;
        var paced = MatchPace(meter, time);
        var aligned = Match(meter, time);
        // Noise can shrink the interval shared by every edge to almost nothing.
        // The fit to the same samples shows how much doubt they really leave.
        return paced is null || aligned is null ? paced ?? aligned
            : paced with { Uncertainty = Math.Max(paced.Uncertainty, aligned.Uncertainty) };
    }

    // For each plausible pace every measured edge must support the SAME target time.
    // Keep the whole surviving interval, including disagreement between reference sweeps.
    private NbaMeterForecast.Estimate? MatchPace(NbaMeterDetector.Measurement meter, double time)
    {
        const double minScale = MinForecastPace, maxScale = MaxForecastPace;
        double earliest = double.PositiveInfinity, latest = double.NegativeInfinity;
        double velocitySum = 0;
        int references = 0;
        Span<double> remaining = stackalloc double[_sampleCount];
        Span<double> tolerance = stackalloc double[_sampleCount];
        foreach (var sweep in References)
        {
            int first = 0;
            while (first < _sampleCount && _samples[first].Progress < sweep.Levels[0] * target) first++;
            if (_sampleCount - first < 4 || time - _samples[first].Time < 48 ||
                meter.Progress - _samples[first].Progress < .12 * target) continue;
            double velocity = 0;
            bool inRange = true;
            for (int i = first; i < _sampleCount; i++)
            {
                double level = _samples[i].Progress / target;
                if (level < sweep.Levels[0] || level >= 1) { inRange = false; break; }
                int end = 1;
                while (end < sweep.Levels.Length - 1 && level > sweep.Levels[end]) end++;
                velocity = target * (sweep.Levels[end] - sweep.Levels[end - 1]) / (sweep.Times[end] - sweep.Times[end - 1]);
                double phase = sweep.Times[end - 1] + (_samples[i].Progress - target * sweep.Levels[end - 1]) / velocity;
                remaining[i] = sweep.Times[^1] - phase;
                // One pixel in either direction, expressed in milliseconds at the slowest permitted pace.
                tolerance[i] = Math.Max(1.5, MaxPace / (meter.Height * .9 * velocity));
            }
            if (!inRange || velocity is < .00015 or > .03) continue;

            // Deadline(t) = sample.Time + scale * remaining(t), +/- the edge tolerance.
            // Pairwise intersection bounds the continuous scale interval without a discretization error.
            double low = minScale, high = maxScale;
            for (int i = first; i < _sampleCount; i++)
            for (int j = first; j < i; j++)
            {
                double delta = remaining[j] - remaining[i];
                double elapsed = _samples[i].Time - _samples[j].Time;
                double noise = tolerance[i] + tolerance[j];
                if (Math.Abs(delta) < 1e-8)
                {
                    if (elapsed > noise) low = double.PositiveInfinity;
                    continue;
                }
                double a = (elapsed - noise) / delta, b = (elapsed + noise) / delta;
                low = Math.Max(low, Math.Min(a, b));
                high = Math.Min(high, Math.Max(a, b));
            }
            // A pace beyond the ordinary range still overlaps its edge while the
            // samples are few. Clipping there would hide most of the real doubt.
            if (low > high || (low + high) / 2 is < MinPace or > MaxPace) continue;
            low = Math.Max(low, MinPace - PaceVariation * 2);
            high = Math.Min(high, MaxPace + PaceVariation * 2);
            double start = double.NegativeInfinity, endTime = double.PositiveInfinity;
            for (int i = first; i < _sampleCount; i++)
            {
                start = Math.Max(start, _samples[i].Time + low * remaining[i] - tolerance[i]);
                endTime = Math.Min(endTime, _samples[i].Time + high * remaining[i] + tolerance[i]);
            }
            earliest = Math.Min(earliest, start);
            latest = Math.Max(latest, endTime);
            velocitySum += velocity / ((low + high) / 2);
            references++;
        }
        if (references < 2 || references * 2 <= CompletedSweeps) return null;
        double radius = (latest - earliest) / 2;
        if (radius > 8.5) return null;
        return new((earliest + latest) / 2 - time, velocitySum / references, radius, radius, "pace-aligned meter sweeps");
    }

    private NbaMeterForecast.Estimate? Match(NbaMeterDetector.Measurement meter, double time)
    {
        var references = References;
        var local = Match(meter, time, references);
        // Recent gray sweeps can all start later than the current opening.
        // In that case the verified cap sweeps may still cover the rise. Fit
        // them independently and never replace a precise or conflicting fit.
        if (!_gray || _sampleCount > 4 || references == _completed || _completed.Count < 2 ||
            local is { Uncertainty: <= 8.5 }) return local;
        var verified = Match(meter, time, _completed);
        if (local is null) return verified;
        return verified is not null && verified.Uncertainty < local.Uncertainty &&
            Math.Abs(verified.Tau - local.Tau) <= 12 ? verified : local;
    }

    private NbaMeterForecast.Estimate? Match(NbaMeterDetector.Measurement meter, double time,
        Queue<NbaMeterSweep> references)
    {
        Span<(double Deadline, double Error, double Velocity, double PaceError)> candidates =
            stackalloc (double, double, double, double)[Capacity];
        Span<double> offsets = stackalloc double[_sampleCount + 1];
        Span<double> phases = stackalloc double[_sampleCount + 1];
        Span<double> scratch = stackalloc double[_sampleCount + 1];
        int count = 0;
        foreach (var sweep in references)
        {
            // Align every visible sample with this reference. A noisy threshold crossing is
            // one measurement, so it cannot by itself delay the decision by several frames.
            if (meter.Progress < sweep.Levels[0] * target) continue;
            double velocity = 0, firstTime = 0, firstProgress = 0;
            int usable = 0;
            // After an outline handoff the first measured edge can be below the reference.
            // Its crossing with the next edge supplies the start time of the reference curve.
            if (_useOpeningCrossing && (_sampleCount == 4 || _gray && _sampleCount == 3) && _crossingCount > 0 &&
                _levels[0] == sweep.Levels[0] && _crossings[0] < _samples[0].Time)
            {
                firstTime = _crossings[0];
                firstProgress = _levels[0] * target;
                offsets[usable] = firstTime;
                phases[usable++] = 0;
            }
            for (int i = 0; i < _sampleCount; i++)
            {
                var sample = _samples[i];
                if (sample.Progress < sweep.Levels[0] * target) continue;
                if (usable == 0) { firstTime = sample.Time; firstProgress = sample.Progress; }
                int end = 1;
                while (end < sweep.Levels.Length - 1 && sample.Progress > sweep.Levels[end] * target) end++;
                double startLevel = sweep.Levels[end - 1] * target;
                velocity = (sweep.Levels[end] * target - startLevel) / (sweep.Times[end] - sweep.Times[end - 1]);
                double phaseTime = sweep.Times[end - 1] + (sample.Progress - startLevel) / velocity;
                offsets[usable] = sample.Time;
                phases[usable++] = phaseTime;
            }
            // A sparse gray rise can span more of the sweep in four readings
            // than five at full frame rate. Require extra travel and time,
            // then compare non-overlapping halves for drift.
            bool grayPrefix = _gray && meter.InferredCap && _sampleCount <= 4 && usable == 4 &&
                time - firstTime >= 90 && meter.Progress - firstProgress >= .20 * target && meter.Score >= .85;
            if ((usable < 5 && !grayPrefix) || time - firstTime < 75 || meter.Progress - firstProgress < .15 * target
                || velocity is < .00015 or > .03) continue;
            var observed = offsets[..usable];
            double edge = .5 / (meter.Height * .9 * velocity);
            if (FitPace(observed, phases[..usable], sweep.Times[^1], edge) is not { } fit) continue;
            for (int i = 0; i < usable; i++) observed[i] -= fit.Pace * phases[i];
            double shift = Median(observed, scratch);
            int flank = grayPrefix ? 2 : 3;
            double drift = Math.Abs(Median(observed[..flank], scratch) - Median(observed[^flank..], scratch));
            double currentError = Math.Abs(observed[^1] - shift);
            for (int i = 0; i < usable; i++) observed[i] = Math.Abs(observed[i] - shift);
            double deviation = Median(observed, scratch);
            if (deviation > 8 || drift > 12 || currentError > 16) continue;
            double error = Math.Max(1.4826 * deviation, Math.Max(drift, currentError) / 2);
            candidates[count++] = (fit.Pace * sweep.Times[^1] + shift, error, velocity / fit.Pace, fit.TargetError);
        }
        if (count < 2) return null;
        Span<double> values = stackalloc double[Capacity];
        Span<double> work = stackalloc double[Capacity];
        for (int i = 0; i < count; i++) values[i] = candidates[i].Deadline;
        double center = Median(values[..count], work);
        int agreeing = 0;
        double spread = 0;
        Span<double> velocities = stackalloc double[Capacity];
        Span<double> paceErrors = stackalloc double[Capacity];
        for (int i = 0; i < count; i++)
        {
            var candidate = candidates[i];
            double difference = Math.Abs(candidate.Deadline - center);
            if (difference > 12) continue;
            spread = Math.Max(spread, difference);
            values[agreeing] = candidate.Error;
            paceErrors[agreeing] = candidate.PaceError;
            velocities[agreeing++] = candidate.Velocity;
        }
        if (agreeing < 2 || agreeing * 2 <= count) return null;
        double speed = Median(velocities[..agreeing], work);
        double residual = Median(values[..agreeing], work);
        double resolution = 1 / (meter.Height * .9 * speed);
        double pace = Median(paceErrors[..agreeing], work);
        double uncertainty = Math.Sqrt(resolution * resolution + spread * spread + residual * residual + pace * pace);
        return new(center - time, speed, uncertainty, spread, "aligned meter sweeps");
    }

    // Fit this shot's pace against a saved sweep. A short prefix says little
    // about pace, so stay near the saved one until the samples outweigh its
    // ordinary variation. Any remaining doubt grows with the time to the target.
    private static (double Pace, double TargetError)? FitPace(ReadOnlySpan<double> times, ReadOnlySpan<double> phases,
        double target, double edgeMs)
    {
        int count = times.Length;
        double meanTime = 0, meanPhase = 0;
        for (int i = 0; i < count; i++) { meanTime += times[i] / count; meanPhase += phases[i] / count; }
        double xx = 0, xy = 0;
        for (int i = 0; i < count; i++)
        {
            double x = phases[i] - meanPhase;
            xx += x * x;
            xy += x * (times[i] - meanTime);
        }
        if (xx <= 0) return null;
        double measured = xy / xx, squared = 0;
        if (measured is < MinForecastPace or > MaxForecastPace) return null;
        for (int i = 0; i < count; i++)
        {
            double e = times[i] - meanTime - measured * (phases[i] - meanPhase);
            squared += e * e;
        }
        // Dividing by count - 4 widens the estimate for a handful of samples,
        // whose own scatter can understate the edge noise by chance.
        double noise = Math.Max(edgeMs * edgeMs * (count - 2), squared) / Math.Max(1, count - 4);
        double variance = noise / xx, change = (measured - 1) * (measured - 1);
        // Trust a large difference once the edge noise cannot explain it.
        double ordinary = Math.Max(PaceVariation * PaceVariation, change - 9 * variance);
        double pace = 1 + (measured - 1) * ordinary / (ordinary + variance);
        double disagreement = measured - pace;
        double unexplained = Math.Max(0, disagreement * disagreement - 4 * variance);
        double doubt = Math.Sqrt(ordinary * variance / (ordinary + variance) + unexplained);
        return (pace, doubt * Math.Max(0, target - meanPhase));
    }

    private static double Median(ReadOnlySpan<double> values, Span<double> scratch)
    {
        var ordered = scratch[..values.Length];
        values.CopyTo(ordered);
        ordered.Sort();
        return (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2;
    }
}
