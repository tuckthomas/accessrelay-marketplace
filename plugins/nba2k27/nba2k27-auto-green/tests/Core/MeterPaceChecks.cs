using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

/// <summary>The meter's fill speed is learned from finished rises and steadies the next shot's early forecast.</summary>
internal static class MeterPaceChecks
{
    private const double FillMs = 512;
    private const double Lead = 193; // A -62 ms correction with the default delays and stroke.
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    internal static void Run()
    {
        LearnsFromSeveralRises();
        TrustFollowsTheSpread();
        EarlyForecastUsesLearnedSpeed();
        ClearlyDifferentShotKeepsItsOwnSpeed();
        RecordedFillsForecastSooner();
        PredictorLearnsEachRiseOnce();
        Console.WriteLine("SUCCESS learned fill speed: spread-weighted, ignored for a different rise, saved per jump shot.");
    }

    private static double Fill(double elapsed, double fillMs) =>
        .01 + .99 * Math.Pow(elapsed / fillMs, 1 / NbaMeterForecast.CurvedExponent);

    private static void LearnsFromSeveralRises()
    {
        var pace = new NbaFillPace();
        for (int i = 0; i < NbaFillPace.Required; i++)
        {
            Check(pace.Current is null, $"Trusted a fill speed after {i} rises.");
            pace.Observe(1 / FillMs);
        }
        Check(pace.Current is { } learned && Math.Abs(learned.Rate * FillMs - 1) < 1e-9 && learned.Spread is >= .01 and <= .02,
            $"Did not learn a steady fill speed: {pace.Current}.");
        foreach (double bad in new[] { 0, -1, double.NaN, double.PositiveInfinity, .1 }) pace.Observe(bad);
        Check(Math.Abs(pace.Current!.Value.Rate * FillMs - 1) < 1e-9, "An impossible fill speed was learned.");
    }

    private static void TrustFollowsTheSpread()
    {
        var mixed = new NbaFillPace();
        for (int i = 0; i < 12; i++) mixed.Observe(1 / (i % 2 == 0 ? 480 : 560d));
        Check(mixed.Current is { Spread: > .06 }, $"Mixed fill speeds were treated as steady: {mixed.Current}.");

        // One different rise lowers trust at once. Old rises then age out.
        var changed = new NbaFillPace();
        for (int i = 0; i < 12; i++) changed.Observe(1 / FillMs);
        changed.Observe(1 / 560d);
        Check(changed.Current is { Spread: > .07 }, $"A changed fill speed kept full trust: {changed.Current}.");
        for (int i = 0; i < 12; i++) changed.Observe(1 / 560d);
        Check(changed.Current is { Spread: < .02 } now && Math.Abs(now.Rate * 560 - 1) < 1e-9, $"Old fill speeds were never replaced: {changed.Current}.");
    }

    // The latest forecast that still leaves time for the stroke, as the predictor accepts it.
    private static double? LastForecastError(Random random, NbaFillPace.Learned? pace, double fillMs)
    {
        double Noise() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()) / 171;
        var rise = new List<(double Time, double Progress)>();
        double? error = null;
        for (double t = 60 + random.NextDouble() * 16.7; t < fillMs; t += 16.683)
        {
            double p = Math.Min(.999, Fill(t, fillMs) + Noise());
            if (rise.Count > 0 && p <= rise[^1].Progress) p = rise[^1].Progress + 1e-4;
            rise.Add((t, p));
            if (rise.Count < 4) continue;
            var recent = rise.TakeLast(NbaMeterForecast.RecentSamples).ToArray();
            if (NbaMeterForecast.Predict(recent, recent.Length, 1, 171, curved: true, pace: pace) is not { } forecast) continue;
            if (forecast.Uncertainty > 12)
                forecast = NbaMeterForecast.ExtendRise(rise.TakeLast(NbaMeterForecast.HistoryCapacity).ToArray(), forecast, 1, 171);
            if (forecast.Tau >= Lead && forecast.Uncertainty <= NbaMeterForecast.UncertaintyLimit(12, forecast.Tau - Lead))
                error = t + forecast.Tau - fillMs;
        }
        return error;
    }

    private static void EarlyForecastUsesLearnedSpeed()
    {
        (double Rms, double Missing) Measure(NbaFillPace.Learned? pace)
        {
            var random = new Random(11);
            var errors = new List<double>();
            const int shots = 600;
            for (int i = 0; i < shots; i++)
            {
                double fillMs = FillMs * (1 + .012 * Math.Sin(i * 2.399));
                if (LastForecastError(random, pace, fillMs) is { } error) errors.Add(error);
            }
            return (Math.Sqrt(errors.Average(e => e * e)), 1 - errors.Count / (double)shots);
        }
        var pace = new NbaFillPace();
        for (int i = 0; i < 12; i++) pace.Observe(1 / (FillMs * (1 + .012 * Math.Sin(i * 2.399))));
        var today = Measure(null);
        var learned = Measure(pace.Current);
        Check(learned.Rms < .7 * today.Rms && learned.Missing < .5 * today.Missing,
            $"An early release did not benefit from the learned speed: {today.Rms:F1} ms and {today.Missing:P0} without a forecast before, {learned.Rms:F1} ms and {learned.Missing:P0} after.");
        Console.WriteLine($"PASS Early release forecast: error {today.Rms:F1} -> {learned.Rms:F1} ms, shots without a forecast {today.Missing:P0} -> {learned.Missing:P0}.");
    }

    private static void ClearlyDifferentShotKeepsItsOwnSpeed()
    {
        var rise = Enumerable.Range(0, 8).Select(i => 180 + i * 16.7).Select(t => (Time: t, Progress: Fill(t, 640))).ToArray();
        var own = NbaMeterForecast.Predict(rise, rise.Length, 1, 171, curved: true);
        var steady = new NbaFillPace.Learned(1 / FillMs, .015);
        Check(own is not null && NbaMeterForecast.Predict(rise, rise.Length, 1, 171, curved: true, pace: steady) == own,
            "The usual fill speed replaced a clearly slower rise.");
    }

    private static void RecordedFillsForecastSooner()
    {
        var shots = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meter-upstroke-timings.json")))
            .RootElement.GetProperty("shots").EnumerateArray()
            .Select(s => s.GetProperty("frames").EnumerateArray().Select(f => (Time: f[0].GetDouble(), Progress: f[1].GetDouble(), Height: f[4].GetDouble())).ToArray())
            .Where(f => f.Length >= 12).ToArray();
        double Rate((double Time, double Progress, double Height)[] shot) =>
            NbaMeterForecast.MeasureRate(shot.TakeLast(NbaMeterForecast.HistoryCapacity).Select(f => (f.Time, f.Progress)).ToArray(), shot[^1].Height)
            ?? throw new Exception("A complete recorded rise did not give a fill speed.");
        Check(shots.Length >= 6, "The recorded rises are missing.");

        int before = 0, after = 0;
        double squared = 0;
        for (int s = 0; s < shots.Length; s++)
        {
            var pace = new NbaFillPace();
            for (int other = 0; other < shots.Length; other++) if (other != s) pace.Observe(Rate(shots[other]));
            var shot = shots[s];
            for (int i = 3; i < shot.Length; i++)
            {
                var recent = shot[Math.Max(0, i - 7)..(i + 1)].Select(f => (f.Time, f.Progress)).ToArray();
                // Score each qualified forecast against a level the recording really reached 90 ms or more later.
                foreach (var later in shot[i..].Where(f => f.Time - shot[i].Time >= 90))
                {
                    double target = later.Progress, ahead = later.Time - shot[i].Time;
                    if (NbaMeterForecast.Predict(recent, recent.Length, 1, shot[i].Height, curved: true) is { Uncertainty: <= 12 }) before++;
                    if (NbaMeterForecast.Predict(recent, recent.Length, 1, shot[i].Height, curved: true, pace: pace.Current) is not { Uncertainty: <= 12 } ||
                        NbaMeterForecast.Predict(recent, recent.Length, target, shot[i].Height, curved: true, pace: pace.Current) is not { } forecast) continue;
                    after++;
                    squared += Math.Pow(forecast.Tau - ahead, 2);
                }
            }
        }
        double error = Math.Sqrt(squared / Math.Max(1, after));
        Check(after >= before + 40 && error < 5, $"Recorded rises: {before} early forecasts qualified before, {after} after, error {error:F1} ms.");
        Console.WriteLine($"PASS Recorded rises, 90 ms or more ahead: {before} -> {after} qualified forecasts, error {error:F1} ms.");
    }

    private sealed class Detector : INbaMeterDetector
    {
        internal double Progress;
        public bool Ambiguous => false;
        public void Reset() { }
        public NbaMeterDetector.Measurement? Detect(MeterPixels pixels, int width, int height, int stride) =>
            new(new(.4, .3, .1, .3), Progress, .96, 171, 32, 40, Bow: 32) { MeasuredFill = true };
    }

    private static void PredictorLearnsEachRiseOnce()
    {
        string directory = Directory.CreateTempSubdirectory("nba-fill-pace-").FullName;
        try
        {
            var profile = Nba2K27ShotProfile.Create() with { Name = "Pace", UsesShotMeter = true, MeterTimingDirectory = directory };
            var config = new NbaMeterSettings { Activation = "tap", Trigger = "largeRight", TargetProgress = 1 };
            var settings = VisionSettings.Default with { MaximumUncertaintyMs = 12, MaximumFrameAgeMs = 80 };
            var pixels = new byte[64 * 64 * 4];
            long clock = Stopwatch.Frequency, token = 0;

            double? projected = null;
            // Returns when the first forecast arrived, in ms after the rise began.
            double? Shot(NbaMeterPredictor predictor, Detector detector, double fillMs, ref int sequence, byte leftTrigger = 0, bool stroke = true)
            {
                long press = clock += 4 * Stopwatch.Frequency;
                token++;
                projected = null;
                long Ticks(double ms) => press + (long)Math.Round(ms * Stopwatch.Frequency / 1000);
                double? first = null;
                long anchor = 0;
                for (int i = 0; i < 30; i++)
                {
                    double rise = 45 + i * 16.7;
                    detector.Progress = Math.Min(1, Fill(rise, fillMs));
                    long ticks = Ticks(500 + rise);
                    if (stroke && anchor == 0 && fillMs - rise <= 180) anchor = Ticks(500 + rise + 40);
                    var seen = predictor.Observe(pixels, 64, 64, 256, ++sequence, 1, ticks,
                        new(new ControllerState { LeftTrigger = leftTrigger }, ticks, 1, token, press, true)
                        { HeldPaddles = PaddleButtons.LargeRight, MinimumStrokeLeadMs = 160, StrokeAnchorTimestamp = anchor,
                          TriggerSample = new(press, 0, 0, 0, 0) { MovementHistory = [new(press, 0, 0, leftTrigger, 0)] } });
                    if (seen.TimeToTargetMs is { } remaining)
                    {
                        first ??= rise;
                        projected = rise + remaining;
                    }
                    if (anchor > 0 && ticks > anchor) break;
                }
                // Physical release between shots.
                long idle = Ticks(1500);
                predictor.Observe(pixels, 64, 64, 256, ++sequence, 1, idle, new(default(ControllerState), idle, 1, 0, 0, true));
                return first;
            }

            var evidence = profile.MeterEvidence;
            int frame = 0;
            double? cold = null;
            var rises = new Detector();
            using (var predictor = new NbaMeterPredictor(profile, config, settings, rises))
            {
                for (int i = 0; i < NbaFillPace.Required; i++)
                {
                    Check(evidence.Pace.Count == i, $"{i} rises left {evidence.Pace.Count} learned speeds.");
                    double? seen = Shot(predictor, rises, FillMs, ref frame);
                    cold ??= seen;
                }
                Check(evidence.Pace.Current is { } learned && Math.Abs(learned.Rate * FillMs - 1) < .01, $"Wrong learned speed: {evidence.Pace.Current}.");
                // A rise that never got a stroke is still a measured rise. Slow modes must be able to start learning.
                Shot(predictor, rises, FillMs, ref frame, stroke: false);
                Check(evidence.Pace.Count == NbaFillPace.Required + 1, "A rise without a stroke was not learned.");
            }

            // Reopening Studio restores it for this jump shot only.
            var reopened = JsonSerializer.Deserialize<Nba2K27ShotProfile>(JsonSerializer.Serialize(profile, NbaMeterSettings.Json), NbaMeterSettings.Json)!
                with { MeterTimingDirectory = directory };
            var next = new Detector();
            using (var predictor = new NbaMeterPredictor(reopened, config, settings, next))
            {
                double? warm = Shot(predictor, next, FillMs, ref frame);
                Check(!ReferenceEquals(reopened.MeterEvidence, evidence) && reopened.MeterEvidence.Pace.Count > NbaFillPace.Required,
                    $"The saved fill speed was not restored: {reopened.MeterEvidence.Pace.Count}.");
                Check(warm < cold, $"The learned speed did not bring the first forecast forward: {cold} then {warm}.");
                int count = reopened.MeterEvidence.Pace.Count;
                Shot(predictor, next, 600, ref frame, leftTrigger: byte.MaxValue);
                Check(projected is { } slow && Math.Abs(slow - 600) < 5 &&
                    reopened.MeterEvidence.Pace.Count == count + 1,
                    $"A slower LT-held rise used the earlier shot's speed: {projected}.");
                Shot(predictor, next, 460, ref frame);
                Check(projected is { } fast && Math.Abs(fast - 460) < 5,
                    $"A faster rise reused the slow shot's timing: {projected}.");
            }
            var other = reopened with { ShotSpeed = reopened.ShotSpeed - 1 };
            using (var predictor = new NbaMeterPredictor(other, config, settings, next))
            {
                Shot(predictor, next, 440, ref frame);
                Check(other.MeterEvidence.Pace.Count == 1, "A different jump-shot speed reused the old fill speed.");
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
