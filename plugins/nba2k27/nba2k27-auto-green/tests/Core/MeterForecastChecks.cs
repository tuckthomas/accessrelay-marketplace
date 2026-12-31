using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class MeterForecastChecks
{
    internal static void Run()
    {
        CheckRecordedMovement();
        CheckInterruptedRises();
        CheckObservedSweeps();
        CheckEarlyPace();
        CheckMeterSpeedMismatch();
        CheckMinimalGreenStart();
        CheckOpeningCrossing();
        MeterLearningChecks.Run();
        MeterUpstrokeChecks.Run();
        MeterPaceChecks.Run();
        int qualified = 0, conservative = 0;
        // Causal rolling windows across realistic curved meters (p = (t/T)^(1/0.65) and nearby exponents).
        foreach (double exponent in new[] { 1.45, 1.0 / NbaMeterForecast.CurvedExponent, 1.65 })
        foreach (int cadence in new[] { 16, 20 })
        foreach (int end in new[] { 160, 200, 240, 280, 312 })
        {
            var history = Enumerable.Range(0, 8).Select(i => (Time: (double)(end - (7 - i) * cadence), Progress: 0d))
                .Where(p => p.Time >= 40).Select(p => (p.Time, Progress: .01 + .99 * Math.Pow(p.Time / 380d, exponent))).ToArray();
            if (history.Length < 4 || history[^1].Progress >= .92) continue;
            var forecast = NbaMeterForecast.Predict(history, history.Length, 1.0, 160, curved: true);
            if (forecast is null) { conservative++; continue; }
            if (forecast.Model != "power-0.65" || forecast.ModelSpread != 0)
                throw new Exception($"Unexpected curved model metadata: {forecast}.");
            double error = Math.Abs(end + forecast.Tau - 380);
            if (!double.IsFinite(forecast.Uncertainty) || forecast.Uncertainty < 0) throw new Exception("Non-finite model uncertainty.");
            if (forecast.Uncertainty <= (forecast.Tau > 175 ? 8.5 : 12))
            {
                qualified++;
                double allowed = Math.Abs(exponent - 1.0 / NbaMeterForecast.CurvedExponent) < 0.01 ? 4.0 : end <= 160 ? 18.0 : 12.0;
                if (error > Math.Max(allowed, forecast.Uncertainty))
                    throw new Exception($"Confident wrong-curve forecast: exponent={exponent:F3}, cadence={cadence}, at={end}, error={error:F2}, uncertainty={forecast.Uncertainty:F2}, model={forecast.Model}.");
            }
            else conservative++;
        }
        if (qualified == 0) throw new Exception("Curved forecast fixtures did not qualify any shot.");
        // Single-frame outlier spike must be trimmed without pulling the target off by more than ~3 ms.
        var spiked = Enumerable.Range(0, 6)
            .Select(i => (Time: 100d + i * 17, Progress: .01 + .99 * Math.Pow((100d + i * 17) / 380d, 1.0 / NbaMeterForecast.CurvedExponent)))
            .ToArray();
        spiked[3] = (spiked[3].Time, spiked[3].Progress + 0.06);
        var trimmed = NbaMeterForecast.Predict(spiked, spiked.Length, 1.0, 160, curved: true)
            ?? throw new Exception("Outlier-trimmed forecast returned null.");
        double spikeErr = Math.Abs(spiked[^1].Time + trimmed.Tau - 380);
        if (spikeErr > 3.5)
            throw new Exception($"Single-frame outlier was not trimmed accurately: error={spikeErr:F2} ms.");
        CheckDynamicTempoScaling();
        CheckPhysicalRim();
        CheckOrganicMotionSettings();
        CheckSourcePtsAndEarlyLeadThreshold();
        CheckScheduledRise();
        CheckBackupDeadlines();
        var linear = Enumerable.Range(0, 8).Select(i => (Time: 100d + i * 20, Progress: .1 + i * .04)).ToArray();
        var near = NbaMeterForecast.Predict(linear, 8, .5, 160, curved: false)!;
        var far = NbaMeterForecast.Predict(linear, 8, .9, 160, curved: false)!;
        if (near.Model != "linear" || Math.Abs(near.Tau - 60) > .1 || far.Uncertainty <= near.Uncertainty)
            throw new Exception("Long-horizon linear forecast did not raise uncertainty.");
        Console.WriteLine($"SUCCESS Power-0.65 curved meter forecast: {qualified} qualified, {conservative} conservative; outlier trim error {spikeErr:F2} ms; linear long-horizon uncertainty.");
    }

    private sealed class DynamicScalingDetector : INbaMeterDetector
    {
        internal NbaMeterDetector.Measurement? Next;
        public bool Ambiguous => false;
        public void Reset() { }
        public NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int width, int height, int stride) => Next;
    }

    private static void CheckDynamicTempoScaling()
    {
        double? RunRate(double rateScale, out NbaMeterEvidence evidence, double startP = 0.18)
        {
            var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "TempoScale", 78, 84, "Base", "A", "B", true, "Push");
            evidence = profile.MeterEvidence;
            var detector = new DynamicScalingDetector();
            var cfg = new NbaMeterSettings { Trigger = "physicalStick", HoldMs = 0, StrokeDurationMs = 56, TargetProgress = 1.0, DynamicTempoScaling = true };
            var settings = VisionSettings.Default with { MinimumConfidence = .65, MaximumUncertaintyMs = 12 };
            using var predictor = new NbaMeterPredictor(profile, cfg, settings, detector);
            byte[] pixels = new byte[100 * 100 * 4];
            double rate = NbaMeterEvidence.DefaultReferenceRate * rateScale;
            // At half speed the projected uncertainty on the physical
            // span is still 8.61 ms at frame 12, above the 8.5 ms gate.
            for (int i = 0; i < 16; i++)
            {
                double t = i * 17;
                double y = Math.Pow(startP, NbaMeterForecast.CurvedExponent) + rate * t;
                double p = .01 + .99 * Math.Pow(Math.Min(0.95, y), 1.0 / NbaMeterForecast.CurvedExponent);
                detector.Next = new(new(.1, .1, .2, .6), p, .96, 160, 40, 40, Bow: 32) { MeasuredFill = true };
                long ts = Stopwatch.Frequency * 2 + (long)Math.Round(t * Stopwatch.Frequency / 1000d);
                var obs = predictor.Observe(pixels, 100, 100, 400, i + 1, 1, ts,
                    new(new ControllerState { RightY = short.MinValue }, ts, 1, 1, Stopwatch.Frequency * 2, true)
                    { HoldStartedTimestamp = Stopwatch.Frequency * 2 });
                if (obs.TimeToTargetMs.HasValue) return obs.StrokeDurationMs;
            }
            return null;
        }
        double slowMs = RunRate(0.75, out _) ?? throw new Exception("Slow meter did not produce a scaled stroke.");
        double fastMs = RunRate(1.25, out var ev) ?? throw new Exception("Fast meter did not produce a scaled stroke.");
        double extremeSlow = RunRate(0.50, out _, startP: 0.45) ?? throw new Exception("Extreme slow meter did not produce a clamped stroke.");
        double extremeFast = RunRate(2.50, out _) ?? throw new Exception("Extreme fast meter did not produce a clamped stroke.");
        if (Math.Abs(slowMs - 56 / 0.75) > 0.5 || Math.Abs(fastMs - 56 / 1.25) > 0.5)
            throw new Exception($"Dynamic stroke scaling mismatch: slow={slowMs:F2} (exp {56 / 0.75:F2}), fast={fastMs:F2} (exp {56 / 1.25:F2}).");
        if (Math.Abs(extremeSlow - 56 * 1.75) > 0.01 || Math.Abs(extremeFast - 56 * 0.65) > 0.01)
            throw new Exception($"Dynamic stroke clamp mismatch: slow={extremeSlow:F2}, fast={extremeFast:F2}.");
        double before = ev.ReferenceRate;
        ev.ObserveReferenceRate(before);
        ev.ObserveReferenceRate(before * 1.2);
        if (Math.Abs(ev.ReferenceRate - before * 1.05) > 1e-6)
            throw new Exception($"Reference rate EMA mismatch: got {ev.ReferenceRate}, expected {before * 1.05}.");
        Console.WriteLine($"SUCCESS Dynamic tempo scaling: 0.75x={slowMs:F1} ms, 1.25x={fastMs:F1} ms, clamps=[{extremeFast:F1}, {extremeSlow:F1}] ms, EMA ok.");
    }

    private static void CheckPhysicalRim()
    {
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "RimComp", 78, 84, "Base", "A", "B", true, "Push");
        var cfg = new NbaMeterSettings { Trigger = "physicalStick", HoldMs = 0, StrokeDurationMs = 56, TargetProgress = 1.0 };
        var settings = VisionSettings.Default with { MinimumConfidence = .65, MaximumUncertaintyMs = 12 };
        double refRate = NbaMeterEvidence.DefaultReferenceRate;
        var shell = new NbaMeterDetector.Shell(40, 100, 300, 24, 1, 114, null);
        if (Math.Abs(shell.Progress - .93) > 1e-9 ||
            (shell with { LeadingEdge = 100 }).Progress != 1 ||
            (shell with { LeadingEdge = 300 }).Progress != 0)
            throw new Exception("Curve progress must cover the entire foot-to-rim span.");

        double? RunTau(double rateScale)
        {
            var det = new DynamicScalingDetector();
            using var p = new NbaMeterPredictor(profile, cfg, settings, det);
            byte[] pixels = new byte[64 * 64 * 4];
            double rate = refRate * rateScale;
            for (int i = 0; i < 12; i++)
            {
                double t = i * 17;
                double y = Math.Pow(0.20, NbaMeterForecast.CurvedExponent) + rate * t;
                double prog = .01 + .99 * Math.Pow(Math.Min(0.95, y), 1.0 / NbaMeterForecast.CurvedExponent);
                det.Next = new(new(.1, .1, .2, .6), prog, .96, 160, 40, 40, Bow: 32) { MeasuredFill = true };
                long ts = Stopwatch.Frequency * 2 + (long)Math.Round(t * Stopwatch.Frequency / 1000d);
                var obs = p.Observe(pixels, 64, 64, 64 * 4, i + 1, 1, ts,
                    new(new ControllerState { RightY = short.MinValue }, ts, 1, 1, Stopwatch.Frequency * 2, true)
                    { HoldStartedTimestamp = Stopwatch.Frequency * 2 });
                if (obs.TimeToTargetMs is { } tau)
                {
                    double rawTau = (1.0 - y) / rate;
                    return tau - rawTau;
                }
            }
            return null;
        }
        double refDiff = RunTau(1.0) ?? throw new Exception("Reference shot did not forecast.");
        double slowDiff = RunTau(0.80) ?? throw new Exception("Slow shot did not forecast.");
        double fastDiff = RunTau(1.20) ?? throw new Exception("Fast shot did not forecast.");
        if (Math.Abs(refDiff) > .1 || Math.Abs(slowDiff) > .1 || Math.Abs(fastDiff) > .1)
            throw new Exception($"Unexpected second rim adjustment: {refDiff}, {slowDiff}, {fastDiff}.");
    }

    private static void CheckOrganicMotionSettings()
    {
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Organic", 78, 84, "Base", "A", "B", true, "Push");
        var host = VisionSettings.Default;
        var flick = new VisionStrokeTemplate("tpl1", 58, 44, [new(0, 0.01, 0), new(0.35, 0.04, 0.28), new(0.75, 0.03, 0.80), new(1, 0.02, 1)]);
        var baseCfg = new NbaMeterSettings { HumanizationEnabled = true, ControlPointJitter = 0, EndHoldMinMs = 0, EndHoldMaxMs = 0 };
        var organicCfg = baseCfg with
        {
            ControlPointJitter = 0.18,
            EndHoldMinMs = 30,
            EndHoldMaxMs = 90,
            UseRecordedFlicks = true,
            RecordedFlicks = [flick],
        };
        organicCfg.Validate();
        if (baseCfg.Key(profile, host) == organicCfg.Key(profile, host)
            || organicCfg.Key(profile, host) == (organicCfg with { HumanizationEnabled = false }).Key(profile, host))
            throw new Exception("Organic motion settings or recorded flicks must isolate the varied shot Key.");
        var variation = organicCfg.Action(profile, host).Variation ?? throw new Exception("Organic settings did not emit Variation.");
        if (variation.ControlPointJitter != 0.18 || variation.EndHoldMinMs != 30 || variation.EndHoldMaxMs != 90
            || !variation.PreferRecordedTemplates || variation.RecordedTemplates?.Count != 1)
            throw new Exception($"Organic variation fields did not map cleanly: {variation}.");
        foreach (var bad in new[]
        {
            organicCfg with { ControlPointJitter = 0.5 },
            organicCfg with { EndHoldMinMs = 95, EndHoldMaxMs = 50 },
            organicCfg with { EndHoldMaxMs = 350 },
            organicCfg with { RecordedFlicks = [flick with { Samples = [new(0, 0, 0.5), new(0.5, 0, 0.7), new(0.8, 0, 0.9), new(1, 0, 1)] }] },
        })
        {
            bool threw = false;
            try { bad.Validate(); } catch (InvalidDataException) { threw = true; }
            if (!threw) throw new Exception($"Invalid organic NbaMeterSettings was accepted: {bad}.");
        }
        Console.WriteLine("SUCCESS Organic motion settings validate, preserve shot Key, and forward control-point jitter, hold spread, and recorded flicks.");
        // Verify EvaluateCapturedStroke accepts Excellent Tempo (regardless of Timing) and rejects all other grades.
        var session = new NbaFeedbackSession(host);
        var excel = session.EvaluateCapturedStroke(new ShotFeedbackAnalysis.ParsedBanner("rhythm", "slightlyEarly", "excellent", "SLIGHTLY EARLY EXCELLENT", null));
        if (excel is not { Accepted: true }) throw new Exception($"Expected Excellent Tempo to be accepted, got {excel}.");
        foreach (var (type, tempo) in new[] { ("rhythm", "fast"), ("rhythm", "slightlyFast"), ("rhythm", "slow"), ("rhythm", "slightlySlow"), ("rhythm", "none"), ("timing", "excellent") })
        {
            var verdict = session.EvaluateCapturedStroke(new ShotFeedbackAnalysis.ParsedBanner(type, "excellent", tempo, "TEST", null));
            if (verdict is not { Accepted: false }) throw new Exception($"Expected ({type}, {tempo}) to be rejected, got {verdict}.");
        }
        Console.WriteLine("SUCCESS EvaluateCapturedStroke keeps only Excellent Tempo stick flicks.");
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
        var reference = NbaMeterSweep.FromLegacy(NbaMeterSweep.StandardLevels.ToArray().Select(p => (p - .2) * 250).ToArray());
        normal.Restore([reference, reference]);
        var ordinary = new NbaMeterSweepTiming(.75);
        ordinary.Restore(normal.Snapshot());
        for (int ms = 0; ms <= 128; ms += 16)
        {
            var meter = new NbaMeterDetector.Measurement(default, .75 * (.24 + ms / 250d), .95, 175, 50, 50)
                { MeasuredFill = true, InferredCap = true, Geometry = new(50, 50, 221, 21, .85, 180, 70) };
            var expected = ordinary.Observe(meter, false, ms, true);
            var actual = normal.Observe(meter, false, ms, true);
            if (expected != actual || normal.Snapshot().Length != 2)
                throw new Exception("An inferred cap replaced the shared forecast references.");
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

    // A shot can fill faster or slower than every saved sweep. Forecasts must
    // follow its speed or report enough uncertainty for the host to wait.
    private static void CheckMeterSpeedMismatch()
    {
        const double target = .75, cadence = 1000d / 60, minimumLead = 110;
        const int shots = 200;
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "Fixtures", "meter-upstroke-timings.json")));
        var references = fixture.RootElement.GetProperty("references").EnumerateArray()
            .Select(sweep => NbaMeterSweep.FromLegacy(sweep.EnumerateArray().Select(t => t.GetDouble()).ToArray())).ToArray();
        double[] levels = NbaMeterSweep.StandardLevels.ToArray();
        double[] curve = levels.Select((_, i) => references.Average(sweep => sweep.Times[i])).ToArray();
        var matcher = new NbaMeterSweepTiming(target);
        // Sweep duration relative to the saved references.
        foreach (double duration in new[] { .80, .85, .90, .92, .96, 1, 1.04, 1.08, 1.10, 1.15, 1.20 })
        {
            var random = new Random(27);
            double end = curve[^1] * duration, sum = 0;
            int accepted = 0, outside = 0;
            for (int shot = 0; shot < shots; shot++)
            {
                matcher.Restore(references);
                (double Error, double Uncertainty)? last = null;
                for (double ms = -40 + random.NextDouble() * cadence; ms < end; ms += cadence)
                {
                    // Half a pixel of Gaussian edge noise on a 157 px meter.
                    double noise = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                    double fill = target * Level(ms / duration) + noise * .5 / (157 * .9);
                    var meter = new NbaMeterDetector.Measurement(new(.4, .4, .04, .15), fill, .96, 157, 800, 600) { MeasuredFill = true };
                    if (matcher.Observe(meter, false, 1000 + ms, true) is { } estimate && estimate.Tau >= minimumLead &&
                        estimate.Uncertainty <= (estimate.Tau > 175 ? 8.5 : 12))
                        last = (ms + estimate.Tau - end, estimate.Uncertainty);
                }
                if (last is not { } final) continue;
                accepted++;
                sum += final.Error;
                if (Math.Abs(final.Error) > final.Uncertainty) outside++;
            }
            double bias = accepted == 0 ? 0 : sum / accepted;
            string result = $"duration {duration:F2}: {accepted}/{shots} forecast, {bias:F1} ms average error, {outside} outside the reported uncertainty";
            // Waiting forever would also avoid a wrong forecast. Ordinary shots
            // and moderate differences still need a usable one.
            int needed = duration is >= .96 and <= 1.04 ? shots * 95 / 100 : duration is >= .90 and <= 1.10 ? shots / 2 : 0;
            if (accepted < needed || Math.Abs(bias) > 4 || outside * 10 > accepted)
                throw new Exception($"The forecast did not follow the meter speed. {result}.");
            Console.WriteLine($"SUCCESS Meter speed {result}.");
        }

        double Level(double ms)
        {
            int i = 1;
            while (i < curve.Length - 1 && ms > curve[i]) i++;
            return levels[i - 1] + (ms - curve[i - 1]) / (curve[i] - curve[i - 1]) * (levels[i] - levels[i - 1]);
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

    private static void CheckScheduledRise()
    {
        // Theater moving shot. The eight-frame fit stopped qualifying after 200 ms.
        // With the stroke due at about 310 ms, the last forecast would be over 80 ms old.
        (int Ms, double Fill)[] samples = [
            (0,.037001), (17,.053480), (33,.069733), (50,.092427), (67,.115242), (83,.137055),
            (100,.161763), (117,.187718), (133,.214900), (150,.240782), (167,.270358), (183,.301833),
            (200,.337254), (217,.361935), (233,.392890), (250,.432322), (267,.472424), (284,.505167)];
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Scheduled rise", 76, 99, "Base", "A", "B", true, "Push");
        var config = new NbaMeterSettings { Activation = "tap", Trigger = "largeRight", TargetProgress = 1 };
        var settings = VisionSettings.Default with { MaximumUncertaintyMs = 12, MaximumFrameAgeMs = 80 };
        var detector = new SequenceDetector { Height = new NbaMeterGeometry(171, 21).RibbonHeight };
        using var predictor = new NbaMeterPredictor(profile, config, settings, detector);
        var pixels = new byte[64 * 64 * 4];
        long press = Stopwatch.Frequency;
        bool scheduled = false, refreshed = false;
        for (int i = 0; i < samples.Length; i++)
        {
            var (ms, fill) = samples[i];
            detector.Progress = fill;
            long ticks = press + (596 + ms) * Stopwatch.Frequency / 1000;
            var observation = predictor.Observe(pixels, 64, 64, 256, i + 1, 1, ticks,
                new(default(ControllerState), ticks, 1, 1, press, true)
                { HeldPaddles = PaddleButtons.LargeRight, MinimumStrokeLeadMs = 160, SourcePtsNs = ms * 1_000_000L });
            if (observation.InvalidateAttempt || observation.ContinueCommittedAction)
                throw new Exception("Continuous fill cancelled or tried to finish an unstarted stroke.");
            if (observation.TimeToTargetMs is not { } tau) continue;
            if (ms <= 200) scheduled = true;
            if (ms >= 250 && observation.UncertaintyMs <= 8.5 && tau >= 160 && Math.Abs(ms + tau - 478) <= 10)
                refreshed = true;
        }
        if (!scheduled || !refreshed)
            throw new Exception("A scheduled stroke lost fresh timing despite a consistent measured rise.");
    }

    private static void CheckInterruptedRises()
    {
        // Recorded Curve prefixes through the last useful frame, in source milliseconds.
        // Feed the measured lead including processing time. No grade or future frame is available.
        (int Time, double Fill, double Lead)[] missing =
        [
            (0,.180161,155),(34,.236533,123),(51,.273133,133),(67,.295425,134),
            (84,.318721,128),(100,.360084,128),(117,.396201,122),(134,.428732,139),
            (150,.457096,129),(167,.493826,122),(184,.531831,135)
        ];
        (int Time, double Fill, double Lead)[] empty =
        [
            (0,.175439,147),(17,.175068,136),(34,.244422,125),(50,.254261,128),
            (67,.299034,124),(84,.320895,139),(101,.357133,129),(117,.399332,122),
            (134,.427718,121),(150,.471744,130),(167,.502665,122),(184,.026316,130),(201,.571833,131)
        ];
        (int Time, double Fill, double Lead)[] step =
        [
            (0,.146199,146),(16,.108201,134),(33,.175883,125),(49,.180912,131),
            (67,.192982,122),(83,.214981,141),(99,.292398,132),(116,.315789,123),
            (133,.343767,129),(149,.381887,123),(166,.395613,131),(183,.433190,124),
            (200,.511756,135),(216,.542986,133),(233,.580709,124),(250,.622358,123)
        ];
        // Decoding the same shot from the saved clip yields a low edge in
        // place of the step. It must not erase the in-progress rise either.
        (int Time, double Fill, double Lead)[] decoded =
        [
            ..step[..7],(116,.3268,123),(133,.3567,129),(149,.327485,123),(166,.395604,131),
            (183,.450479,124),(200,.067251,135),(216,.541546,133),(233,.582768,124),(250,.622396,123)
        ];
        foreach (var (frames, target) in new[] { (missing, 368), (empty, 365), (step, 395), (decoded, 395) })
        {
            var result = Replay(frames);
            if (result.TimeToTargetMs is not { } tau || tau < frames[^1].Lead || result.UncertaintyMs > 12 ||
                Math.Abs(frames[^1].Time + tau - target) > 10)
                throw new Exception($"No timely forecast after an interrupted rise: {result}");
        }
        if (Replay(empty[..^1]) is not { Samples: 11, HasDecision: false } ||
            Replay([..empty[..^1], (201,.02,130)]) is not { Samples: 0, HasDecision: false })
            throw new Exception("A false empty edge either reset the rise immediately or survived repeated readings.");
        if (Replay(step[..^1]).HasDecision || Replay(step, limit: 4).HasDecision ||
            Replay([..step[..^1], (250,.59,123)]).HasDecision || Replay(step, leadOffset: 40).HasDecision)
            throw new Exception("An unconfirmed, noisy or too-late rise produced a stroke.");

        static VisionSignalObservation Replay((int Time, double Fill, double Lead)[] frames,
            double limit = 12, double leadOffset = 0)
        {
            var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Curve", 76, 99, "Base", "A", "B", true, "Push");
            var detector = new SequenceDetector { Height = 174.8 };
            var config = new NbaMeterSettings { Activation = "tap", StrokeDurationMs = 56,
                AnchorFraction = .85, DynamicTempoScaling = true, TargetProgress = 1 };
            var settings = VisionSettings.Default with { MaximumUncertaintyMs = limit, MinimumConfidence = .65 };
            using var predictor = new NbaMeterPredictor(profile, config, settings, detector);
            byte[] pixels = new byte[100 * 100 * 4];
            long start = Stopwatch.Frequency, seq = 0;
            VisionSignalObservation result = default!;
            foreach (var (time, fill, lead) in frames)
            {
                long ticks = start + time * Stopwatch.Frequency / 1000;
                detector.Progress = fill;
                result = predictor.Observe(pixels, 100, 100, 400, ++seq, 1, ticks,
                    new(default(ControllerState), ticks, 1, 1, start, true)
                    {
                        HoldStartedTimestamp = start, MinimumStrokeLeadMs = lead + leadOffset,
                        AssignedTriggerMask = (uint)ControlId.LargeRight, SourcePtsNs = time * 1_000_000L
                    });
                if (seq == 1)
                    for (int i = 0; i < NbaFillPace.Required; i++) profile.MeterEvidence.Pace.Observe(.00185);
                if (result.HasDecision) break;
            }
            return result;
        }
    }

    private static void CheckBackupDeadlines()
    {
        if (NbaMeterForecast.UncertaintyLimit(12, 90) != 8.5 ||
            NbaMeterForecast.UncertaintyLimit(12, 40) is <= 8.5 or >= 12 ||
            NbaMeterForecast.UncertaintyLimit(12, 20) != 12 || NbaMeterForecast.UncertaintyLimit(7, 0) != 7)
            throw new Exception("The deadline ramp ignored the configured or early uncertainty limit.");

        // Recorded moving-shot prefixes, ending before the backup stroke. The
        // second includes a bad edge and a missing sample between 84 and 117 ms.
        (int Ms, double Fill)[] slow = [(0,.146099),(17,.160525),(33,.176675),(50,.194197),
            (67,.212703),(84,.23186),(100,.251533),(118,.273315),(134,.293101),(150,.31513),
            (167,.341393),(184,.364884),(200,.3903),(217,.417537)];
        (int Ms, double Fill)[] fast = [(0,.055569),(17,.074024),(34,.09677),(50,.110404),
            (67,.032164),(84,.164392),(117,.2163),(134,.236734),(150,.26657),(167,.295201),
            (184,.337864),(201,.374335),(217,.408114)];
        var aligned = Run(slow, 67, 12, 210);
        if (aligned.Live is not { UncertaintyMs: > 8.5 and <= 12 } || Run(slow, 0, 12, 210).Live is not null)
            throw new Exception("The near backup deadline did not control the slow moving shot.");
        var noisy = Run(fast, 109, 12, 219);
        if (noisy.Live?.TimeToTargetMs is not { } tau || noisy.Live.UncertaintyMs > 12 ||
            Math.Abs(noisy.TargetMs - 465) > 12 || tau < 219)
            throw new Exception($"No accurate early forecast for the noisy moving shot: {noisy}.");
        var strict = Run(fast, 109, 7, 219);
        if (strict.Live is not null || strict.Reason is not { UncertaintyMs: > 7, LimitMs: 7 } ||
            !strict.Reason.Description.Contains("7 ms limit"))
            throw new Exception($"Strict backup lost its uncertainty or limit: {strict}.");
        var shortLead = Run(slow, 67, 12, 350);
        if (shortLead.Live is not null || shortLead.Reason is not { LimitMs: 12 } ||
            !shortLead.Reason.Description.Contains("missed the full-stroke deadline by"))
            throw new Exception("A qualified but infeasible forecast was treated as an uncertainty failure.");

        static (VisionSignalObservation? Live, double TargetMs, NbaBackupReason? Reason) Run(
            (int Ms, double Fill)[] samples, int fromLandmark, double limit, double lead)
        {
            var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "Deadline", 83, 91, "Base", "A", "B", true, "Push");
            var config = new NbaMeterSettings { Activation = "tap", Trigger = "largeRight", TargetProgress = 1,
                StrokeDurationMs = 48, AnchorFraction = .85, DynamicTempoScaling = false };
            var settings = VisionSettings.Default with { MaximumUncertaintyMs = limit, TempoCorrectionMs = 6 };
            var detector = new SequenceDetector { Height = 170 };
            using var predictor = new NbaMeterPredictor(profile, config, settings, detector);
            long At(int ms) => Stopwatch.Frequency * 2 + ms * Stopwatch.Frequency / 1000;
            var prior = new VisionActionReceipt(1, 1, 1, At(-538), At(-500), At(-484), 54, .85, predictor.Action.ConfigurationKey)
                { EligibleForFeedback = true, TriggerSample = new(At(-1200), 0, 0, 0, 0) };
            if (fromLandmark > 0) profile.MeterEvidence.Remember(prior,
                new(1, 1, prior.AnchorTimestamp, At(-500 - fromLandmark), "top", 0, 0, 18, 12));
            byte[] pixels = new byte[64 * 64 * 4];
            long anchor = 0;
            foreach (var (ms, fill) in samples)
            {
                detector.Progress = fill;
                var obs = predictor.Observe(pixels, 64, 64, 256, ms + 1, 1, At(ms),
                    new(default(ControllerState), At(ms), 1, 2, At(-400), true)
                    { HeldPaddles = PaddleButtons.LargeRight, MinimumStrokeLeadMs = lead, SourcePtsNs = ms * 1_000_000L });
                if (obs.TimeToTargetMs is { } tau) return (obs, ms + tau, null);
                anchor = obs.BackupAnchorTimestamp ?? anchor;
            }
            var receipt = prior with { ShotToken = 2, AnchorTimestamp = anchor, UsedTimingBackup = true };
            return (null, 0, profile.MeterEvidence.BackupReason(receipt));
        }
    }

    private sealed class SequenceDetector : INbaMeterDetector
    {
        public double Progress;
        public double Height = 200;
        public bool Ambiguous { get; set; }
        public void Reset() { }
        public NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int w, int h, int stride) =>
            Ambiguous ? null : new(new(.4, .4, .04, .15), Progress, .95, Height, 50, 50, Bow: 18, Thickness: 18) { MeasuredFill = true };
    }

    private static void CheckSourcePtsAndEarlyLeadThreshold()
    {
        var profile = new Nba2K27ShotProfile(Guid.NewGuid(), "PTS Check", 78, 90, "Base", "A", "B", true, "Push");
        var config = new NbaMeterSettings { Enabled = true, TargetProgress = 1.0, InputMode = "rhythm",
            Trigger = "largeRight", Activation = "tap", DynamicTempoScaling = false };
        var settings = VisionSettings.Default with { MaximumUncertaintyMs = 12, MinimumConfidence = .65,
            EstimatedVideoDelayMs = 60, EstimatedInputDelayMs = 15, MaximumLatenessMs = 5 };
        byte[] frame = new byte[64 * 64 * 4];
        long tickPerMs = Stopwatch.Frequency / 1000;

        VisionSignalObservation? RunTrial(bool useSourcePts, double jitterMs, double minLeadMs, out double? firstTau, out double? firstUnc)
        {
            var detector = new SequenceDetector();
            using var predictor = new NbaMeterPredictor(profile, config, settings, detector);
            long startTicks = 1_000_000 * tickPerMs;
            firstTau = firstUnc = null;
            VisionSignalObservation? firstQualified = null;
            for (int i = 0; i < 22; i++)
            {
                double idealMs = 40 + i * (1000d / 60);
                double jitter = i % 2 == 0 ? jitterMs : -jitterMs;
                long captureTicks = startTicks + (long)Math.Round((idealMs + (i == 0 ? 0 : jitter)) * tickPerMs);
                detector.Progress = Math.Clamp(Math.Pow(idealMs / 460d, 1.0 / NbaMeterForecast.CurvedExponent), 0.04, 0.95);
                var ctx = new VisionSignalContext(default(ControllerState), captureTicks, 1, 1, startTicks, true)
                {
                    HeldPaddles = PaddleButtons.LargeRight,
                    MinimumStrokeLeadMs = minLeadMs,
                    SourcePtsNs = useSourcePts ? (long)Math.Round(idealMs * 1_000_000d) : null
                };
                var obs = predictor.Observe(frame, 64, 64, 64 * 4, i + 1, 1, captureTicks, ctx);
                if (obs.TimeToTargetMs is { } tau)
                {
                    firstTau = tau;
                    firstUnc = obs.UncertaintyMs;
                    firstQualified = obs;
                    break;
                }
            }
            return firstQualified;
        }

        // Smooth 60 Hz SourcePtsNs removes ±7 ms decoder receipt jitter so the forecast qualifies early with tight uncertainty.
        var withPts = RunTrial(useSourcePts: true, jitterMs: 7.0, minLeadMs: 195, out var ptsTau, out var ptsUnc);
        if (withPts is null || ptsTau < 195 || ptsUnc > 8.5)
            throw new Exception($"SourcePtsNs forecast failed under receipt jitter: tau={ptsTau}, unc={ptsUnc}, msg={withPts?.Message}.");

        // Without SourcePtsNs, mild jitter pushes uncertainty into (8.5, 12.0] while tau is in [195, 240];
        // the relaxed early threshold must admit it instead of deadlocking at tau > 175 -> 8.5.
        var detectorNoPts = new SequenceDetector();
        using var predictorNoPts = new NbaMeterPredictor(profile, config, settings, detectorNoPts);
        long baseTicks = 2_000_000 * tickPerMs;
        VisionSignalObservation? unlocked = null;
        long lastNoPtsTicks = baseTicks;
        for (int i = 0; i < 24; i++)
        {
            double idealMs = 40 + i * (1000d / 60);
            double jitter = i == 0 ? 0 : (i % 2 == 0 ? 1.5 : -1.5);
            long captureTicks = baseTicks + (long)Math.Round((idealMs + jitter) * tickPerMs);
            lastNoPtsTicks = captureTicks;
            detectorNoPts.Progress = Math.Clamp(Math.Pow(idealMs / 460d, 1.0 / NbaMeterForecast.CurvedExponent), 0.04, 0.95);
            var ctx = new VisionSignalContext(default(ControllerState), captureTicks, 1, 2, baseTicks, true)
            {
                HeldPaddles = PaddleButtons.LargeRight,
                MinimumStrokeLeadMs = 195,
                SourcePtsNs = null
            };
            var obs = predictorNoPts.Observe(frame, 64, 64, 64 * 4, i + 1, 1, captureTicks, ctx);
            if (obs.TimeToTargetMs is { } tau)
            {
                unlocked = obs;
                if (tau < 195 || obs.UncertaintyMs is <= 8.5 or > 12)
                    throw new Exception($"Relaxed early threshold returned unexpected forecast: tau={tau}, unc={obs.UncertaintyMs}.");
                break;
            }
        }
        if (unlocked is null)
            throw new Exception("Forecast deadlocked without SourcePtsNs at MinimumStrokeLeadMs=195.");

        // After StrokeAnchorTimestamp > 0, an ambiguous detector frame must continue the committed stroke
        // instead of failing and cancelling the shot mid-upstroke.
        detectorNoPts.Ambiguous = true;
        long postAnchorTicks = lastNoPtsTicks + 17 * tickPerMs;
        var postAnchorCtx = new VisionSignalContext(default(ControllerState), postAnchorTicks, 1, 2, baseTicks, true)
        {
            HeldPaddles = PaddleButtons.LargeRight,
            MinimumStrokeLeadMs = 195,
            StrokeAnchorTimestamp = lastNoPtsTicks + 8 * tickPerMs,
        };
        var afterAnchor = predictorNoPts.Observe(frame, 64, 64, 64 * 4, 30, 1, postAnchorTicks, postAnchorCtx);
        if (!afterAnchor.ContinueCommittedAction || afterAnchor.InvalidateAttempt)
            throw new Exception($"Post-anchor ambiguous frame cancelled stroke instead of continuing: continue={afterAnchor.ContinueCommittedAction}, invalidate={afterAnchor.InvalidateAttempt}, msg={afterAnchor.Message}.");
        Console.WriteLine($"SUCCESS SourcePtsNs jitter immunity (tau={ptsTau:F1} ms, unc={ptsUnc:F1} ms), early lead threshold unlock (tau={unlocked.TimeToTargetMs:F1} ms, unc={unlocked.UncertaintyMs:F1} ms), and post-anchor ambiguous continuation.");
    }
}
