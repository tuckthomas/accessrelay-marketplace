using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class MeterForecastChecks
{
    internal static void Run()
    {
        CheckRecordedMovement();
        CheckObservedSweeps();
        CheckEarlyPace();
        CheckMinimalGreenStart();
        CheckOpeningCrossing();
        MeterLearningChecks.Run();
        MeterUpstrokeChecks.Run();
        int qualified = 0, conservative = 0;
        // Causal rolling windows across different smooth meter curves and horizons.
        foreach (double exponent in new[] { 1d, 1.2, 1.45, 1.7, 2d })
        foreach (int cadence in new[] { 16, 20, 33 })
        foreach (int end in new[] { 160, 200, 240, 280, 312 })
        {
            var history = Enumerable.Range(0, 8).Select(i => (Time: (double)(end - (7 - i) * cadence), Progress: 0d))
                .Where(p => p.Time >= 20).Select(p => (p.Time, Progress: .08 + .67 * Math.Pow(p.Time / 340, exponent))).ToArray();
            if (history.Length < 4) continue;
            var forecast = NbaMeterForecast.Predict(history, history.Length, .75, 160, curved: true);
            if (forecast is null) { conservative++; continue; }
            double error = Math.Abs(end + forecast.Tau - 340);
            if (!double.IsFinite(forecast.Uncertainty) || forecast.Uncertainty < 0) throw new Exception("Non-finite model uncertainty.");
            if (forecast.Uncertainty <= 12)
            {
                qualified++;
                if (error > Math.Max(12, forecast.Uncertainty))
                    throw new Exception($"Confident wrong-curve forecast: exponent={exponent}, cadence={cadence}, at={end}, error={error:F2}, uncertainty={forecast.Uncertainty:F2}, model={forecast.Model}.");
            }
            else conservative++;
        }
        if (qualified == 0 || conservative == 0) throw new Exception("Forecast fixtures did not exercise both qualification and abstention.");
        var linear = Enumerable.Range(0, 8).Select(i => (Time: 100d + i * 20, Progress: .1 + i * .04)).ToArray();
        var near = NbaMeterForecast.Predict(linear, 8, .5, 160, true)!;
        var far = NbaMeterForecast.Predict(linear, 8, .9, 160, true)!;
        if (Math.Abs(near.Tau - 60) > .1 || far.Uncertainty <= near.Uncertainty)
            throw new Exception("Long-horizon model disagreement did not raise uncertainty.");
        Console.WriteLine($"SUCCESS Competing meter curves/horizons: {qualified} qualified forecasts, {conservative} conservative forecasts; long-horizon uncertainty.");
    }

    private static void CheckRecordedMovement()
    {
        long press = Stopwatch.Frequency;
        var polls = Enumerable.Range(0, 9).Select(i => new VisionMovementSample(press - (8 - i) * press / 100,
            i < 6 ? short.MaxValue : (short)0, 0, 0, i < 6 ? byte.MaxValue : (byte)0)).ToArray();
        var movement = new RecordedMovement("", JsonSerializer.SerializeToElement(new { }));
        var trigger = new VisionTriggerSample(press, 0, 0, 0, 0);
        var report = JsonSerializer.SerializeToElement(new { trigger = new { timestamp = press, movementHistory = polls } }, NbaMeterSettings.Json);
        movement.Load(press, report);
        movement.Load(press + 1, report);
        if (NbaMovement.Read(movement.Restore(trigger)) is not { QuickStop: true, SprintReleaseMs: > 25 and < 35 } ||
            movement.Restore(trigger with { Timestamp = press + 1 })?.MovementHistory is not null ||
            movement.Restore(trigger with { Timestamp = press + 2, MovementHistory = polls })?.MovementHistory is not null)
            throw new Exception("Replay lost the quick stop or mixed recorded and synthesized movement.");
    }

    private static void CheckOpeningCrossing()
    {
        // Saved frames can straddle the first calibration mark when the outline yields to the fill.
        var history = new NbaMeterSweepTiming(.75);
        history.Restore([
            NbaMeterSweep.FromLegacy([0, 54.64, 102.79, 167.34, 219.98, 277.76]),
            NbaMeterSweep.FromLegacy([0, 45.78, 104.15, 168.20, 215.81, 274.85]),
            NbaMeterSweep.FromLegacy([0, 44.12, 97.08, 158.76, 210.73, 267.00]),
            NbaMeterSweep.FromLegacy([0, 52.46, 109.58, 169.90, 218.52, 280.76]),
            NbaMeterSweep.FromLegacy([0, 54.27, 104.04, 166.27, 219.44, 279.24])
        ]);

        NbaMeterForecast.Estimate? Replay(double firstFill)
        {
            history.BeginHold(useOpeningCrossing: true);
            var samples = new (int Time, double Fill)[] { (421, firstFill), (440, .168), (472, .237), (519, .335), (554, .408) };
            NbaMeterForecast.Estimate? forecast = null;
            foreach (var sample in samples)
            {
                var meter = new NbaMeterDetector.Measurement(new(.4, .4, .04, .15), sample.Fill, .94, 172, 800, 600) { MeasuredFill = true };
                forecast = history.Observe(meter, false, sample.Time, true);
            }
            return forecast;
        }

        var qualified = Replay(.119);
        if (qualified is not { Tau: > 139 and < 155, Uncertainty: <= 12 })
            throw new Exception($"Two edges bracketing the calibration mark did not leave time for a complete stroke: {qualified}.");
        if (Replay(.149) is not null)
            throw new Exception("A subpixel difference counted as independent evidence for the crossing.");

        // A gray meter is only confirmed on its second frame. With sparse
        // video, waiting for a fifth frame leaves too little lead for a stroke.
        NbaMeterForecast.Estimate? GrayRise(double first, double lastScore = .96)
        {
            history.BeginHold(useOpeningCrossing: true);
            var samples = new (int Time, double Fill)[] { (449, first), (480, .188), (533, .261), (567, .324) };
            NbaMeterForecast.Estimate? forecast = null;
            foreach (var (time, fill) in samples)
            {
                if (forecast is not null) throw new Exception("A gray rise qualified with fewer than four observations.");
                var meter = new NbaMeterDetector.Measurement(new(.4, .4, .04, .15), fill,
                    time == 567 ? lastScore : .96, 177, 800, 600) { MeasuredFill = true, InferredCap = true };
                forecast = history.Observe(meter, false, time, true);
            }
            return forecast;
        }
        if (GrayRise(.126) is not { Tau: > 150 and < 195, Uncertainty: <= 12 })
            throw new Exception("A confirmed gray rise did not qualify in time for a full stroke.");
        if (GrayRise(.149) is not null || GrayRise(.126, .81) is not null)
            throw new Exception("A weak gray edge or an unconfirmed opening qualified for early timing.");

        // Later openings learned during a session must not hide a usable
        // early rise from the original verified references.
        foreach (double first in new[] { .21, .22 })
        {
            history.BeginHold();
            int time = 0;
            foreach (double fill in new[] { first, .28, .37, .48, .58, .69, .76 })
            {
                var meter = new NbaMeterDetector.Measurement(new(.4, .4, .04, .15), fill, .97, 177, 800, 600)
                    { MeasuredFill = true, InferredCap = true };
                history.Observe(meter, false, time, true);
                time += 40;
            }
        }
        if (history.CompletedSweeps != 2 || GrayRise(.126) is not { Tau: > 150 and < 195, Uncertainty: <= 12 })
            throw new Exception("Late gray openings displaced verified timing for an earlier rise.");
        if (GrayRise(.149) is not null || GrayRise(.126, .81) is not null)
            throw new Exception("The verified timing bypassed weak opening evidence.");
    }

    private static void CheckMinimalGreenStart()
    {
        var normal = new NbaMeterSweepTiming(.75);
        var minimal = new NbaMeterSweepTiming(.75);
        var reference = NbaMeterSweep.FromLegacy(NbaMeterSweep.StandardLevels.ToArray().Select(p => (p - .2) * 250).ToArray());
        normal.Restore([reference, reference]);
        var ordinary = new NbaMeterSweepTiming(.75);
        ordinary.Restore(normal.Snapshot());
        for (int ms = 0; ms <= 128; ms += 16)
        {
            var meter = new NbaMeterDetector.Measurement(default, .75 * (.24 + ms / 250d), .95, 175, 50, 50)
                { MeasuredFill = true, InferredCap = true, Geometry = new(50, 50, 221, 21, .85, 180, 70) };
            if (ms == 32)
            {
                minimal.SeedFrom(normal);
                minimal.AdoptOpening(normal);
            }
            var expected = ordinary.Observe(meter, false, ms, true);
            var actual = (ms < 32 ? normal : minimal).Observe(meter, false, ms, true);
            if (expected != actual || minimal.Snapshot().Length != 0 || normal.Snapshot().Length != 2)
                throw new Exception("The first minimal-green forecast differed from its seed or saved borrowed curves.");
            if (actual is { Uncertainty: <= 8.5 } && Math.Abs(ms + actual.Tau - 190) <= actual.Uncertainty) return;
        }
        throw new Exception("The first minimal-green shot did not forecast the known target.");
    }

    private static void CheckEarlyPace()
    {
        const double target = .75;
        double[] levels = NbaMeterSweep.StandardLevels.ToArray();
        var reference = NbaMeterSweep.FromLegacy(levels.Select(p => (p - .2) * 250).ToArray());
        var matcher = new NbaMeterSweepTiming(target);
        foreach (double scale in new[] { .94, 1.0, 1.06 })
        {
            matcher.Restore([reference, reference with { Times = reference.Times.Select(t => t * 1.004).ToArray() }]);
            double? first = null;
            // A distinct shot with known target crossing. The matcher only sees the current prefix.
            for (int ms = 0; ms <= 128; ms += 16)
            {
                double fill = target * (.24 + ms / (250 * scale));
                var meter = new NbaMeterDetector.Measurement(new(.4,.4,.04,.12), fill, .95, 320, 800, 600) { MeasuredFill = true };
                var estimate = matcher.Observe(meter, false, ms, true);
                if (estimate is null) continue;
                first ??= ms;
                double error = Math.Abs(ms + estimate.Tau - .76 * 250 * scale);
                if (error > estimate.Uncertainty + .01) throw new Exception($"Uncovered pace error {error:F1} ms.");
            }
            if (first is not (48 or 64)) throw new Exception($"Expected a precise match before 75 ms at scale {scale}, got {first} ms.");
        }
        // Both references fit the prefix exactly but have different final segments.
        var later = reference.Times.ToArray();
        later[^1] += 35;
        matcher.Restore([reference, reference with { Times = later }]);
        for (int ms = 0; ms <= 64; ms += 16)
        {
            var meter = new NbaMeterDetector.Measurement(new(.4,.4,.04,.12), target * (.24 + ms / 250d), .95, 320, 800, 600)
                { MeasuredFill = true };
            if (matcher.Observe(meter, false, ms, true) is not null) throw new Exception("Divergent target times qualified early.");
        }
    }

    private static void CheckObservedSweeps()
    {
        var history = new NbaMeterSweepTiming(.75);
        bool RunHold(double velocity, bool ambiguous = false)
        {
            history.BeginHold();
            bool scheduled = false;
            for (int ms = 0; ms <= 520; ms += 15)
            {
                double fill = Math.Min(1, .08 + velocity * ms);
                var meter = new NbaMeterDetector.Measurement(new(.4,.4,.04,.12), fill, .96, 128, 800, 600)
                    { MeasuredFill = true };
                var estimate = history.Observe(meter, ambiguous && ms == 60, ms, trackingAcquired: ms > 0);
                if (estimate is { Tau: > 120, Uncertainty: <= 12 })
                {
                    if (Math.Abs(ms + estimate.Tau - (.75 - .08) / velocity) > 12)
                        throw new Exception("A prior sweep predicted the wrong target.");
                    scheduled = true;
                }
            }
            return scheduled;
        }
        if (RunHold(.002) || RunHold(.002) || !RunHold(.002))
            throw new Exception("Two completed full sweeps are required to forecast a matching third shot.");
        if (RunHold(.001) || RunHold(.002, ambiguous: true))
            throw new Exception("An incompatible pace or ambiguous meter reused a previous shot.");
        history.Reset();
        if (history.CompletedSweeps != 0 || RunHold(.002))
            throw new Exception("A new source inherited previous meter timing.");
    }
}
