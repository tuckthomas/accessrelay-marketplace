namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Weighted linear OLS in curved-meter time with single-frame outlier trimming.</summary>
internal static class NbaMeterForecast
{
    internal const double CurvedExponent = 0.65;
    internal const int RecentSamples = 8;
    internal const int HistoryCapacity = 2 * RecentSamples;
    internal const double EarlyLimitMs = 8.5;
    internal sealed record Estimate(double Tau, double Velocity, double Uncertainty, double ModelSpread, string Model, double NormalizedRate = 0);
    private readonly record struct Fit(double A, double B, double Span, double LastTime, double Rms, int Used, double CenterX, double CenterY);

    // Progress and target are physical. Keep the measured 1% onset in the
    // acceleration fit only, so the fitted time axis now ends at the rim.
    private const double Onset = .01;
    private static double Phase(double p) => Math.Max(1e-6, (p - Onset) / (1 - Onset));
    private static double Transform(double p, bool curved) => curved ? Math.Pow(Phase(p), CurvedExponent) : p;
    private static double Derivative(double p, bool curved) => curved
        ? CurvedExponent * Math.Pow(Phase(p), CurvedExponent - 1.0) / (1 - Onset) : 1.0;

    internal static double RemainingScale(double target, bool curved)
    {
        double first = Transform(.20 * target, curved), second = Transform(.40 * target, curved);
        return (Transform(target, curved) - second) / (second - first);
    }

    // With ample time left, wait for a precise fit. Near the last chance to
    // start the stroke, use the full configured limit. With 50 ms available
    // there is time for three more 60 Hz samples. At 25 ms only one is likely.
    internal static double UncertaintyLimit(double configured, double remainingMs)
    {
        double early = Math.Min(configured, EarlyLimitMs);
        return early + (configured - early) * Math.Clamp((50 - remainingMs) / 25, 0, 1);
    }

    // A short noisy window can amplify a few pixels of error over a long
    // projection. Give both ends of the longer baseline equal weight. Only
    // use it when its uncertainty interval also contains the recent estimate.
    internal static Estimate ExtendRise(ReadOnlySpan<(double Time, double Progress)> history, Estimate recent,
        double target, double height)
    {
        while (history.Length >= 12 && history[^1].Time - history[0].Time > 250) history = history[1..];
        if (history.Length < 12 || history[^1].Time - history[0].Time <
            1.5 * (history[^1].Time - history[^RecentSamples].Time)) return recent;
        var longer = Predict(history, history.Length, target, height, curved: true, decay: 1);
        if (longer is not { Tau: > 0 } || longer.Uncertainty >= recent.Uncertainty) return recent;
        double spread = Math.Abs(longer.Tau - recent.Tau);
        return spread <= longer.Uncertainty ? longer with { ModelSpread = spread } : recent;
    }

    internal static Estimate? Predict(ReadOnlySpan<(double Time, double Progress)> history, int count, double target,
        double height, bool curved, double decay = .88, NbaFillPace.Learned? pace = null)
    {
        if (count < 4 || count > history.Length || !double.IsFinite(target) || !double.IsFinite(height) || height <= 0) return null;
        for (int i = 0; i < count; i++)
            if (!double.IsFinite(history[i].Time) || !double.IsFinite(history[i].Progress)
                || i > 0 && history[i].Time <= history[i - 1].Time) return null;

        if (FitRise(history, count, curved, decay) is not { } fit) return null;

        double dyDt = fit.B / fit.Span;
        double velocity = dyDt / Derivative(history[count - 1].Progress, curved);
        if (!double.IsFinite(velocity) || velocity is <= .00015 or > .03) return null;

        double tau = (Transform(target, curved) - fit.A) / dyDt;
        if (!double.IsFinite(tau) || tau is < -100 or > 800) return null;

        double fitErrorMs = fit.Rms / dyDt;
        double horizon = Math.Max(0.0, tau) / fit.Span;
        double pixelTime = 1.25 / (Math.Max(1.0, height) * velocity);
        double pixelProjection = pixelTime * Math.Sqrt(1.0 + 0.08 * horizon * horizon);
        double fitProjection = fitErrorMs * Math.Sqrt(1.0 + 3.0 * horizon * horizon);
        double uncertainty = Math.Sqrt(pixelProjection * pixelProjection + fitProjection * fitProjection) * 1.15 + fitErrorMs * 1.2;
        var own = new Estimate(tau, velocity, uncertainty, 0, curved ? "power-0.65" : "linear", dyDt);
        if (!curved || pace is not { } usual) return own;

        // Weigh this rise's own speed against the usual one by how well each is known.
        // A clearly different rise keeps its own.
        double slopeError = SlopeError(fit, fitErrorMs, pixelTime);
        double ownVariance = slopeError * slopeError, usualVariance = usual.Spread * usual.Spread;
        if (Math.Abs(dyDt / usual.Rate - 1) > 2 * Math.Sqrt(ownVariance + usualVariance)) return own;
        double weight = ownVariance / (ownVariance + usualVariance);
        double rate = dyDt + weight * (usual.Rate - dyDt);
        // The line still passes through the middle of the measured rise.
        double center = fit.CenterX * fit.Span;
        double steadyTau = center + (Transform(target, curved) - fit.CenterY) / rate;
        double projection = Math.Sqrt(weight) * usual.Spread * (Math.Max(0, steadyTau) - center);
        double steadyUncertainty = Math.Sqrt(pixelTime * pixelTime + fitErrorMs * fitErrorMs + projection * projection) * 1.15 + fitErrorMs * 1.2;
        return steadyUncertainty < uncertainty
            ? new Estimate(steadyTau, rate / Derivative(history[count - 1].Progress, curved), steadyUncertainty, 0, own.Model, rate)
            : own;
    }

    // Relative error of the fitted speed, using the same allowances as the projection above.
    private static double SlopeError(Fit fit, double fitErrorMs, double pixelTime) =>
        Math.Sqrt(3 * fitErrorMs * fitErrorMs + .08 * pixelTime * pixelTime) / fit.Span;

    // The fill speed of one rise on its own, or null when it was too short or uneven to teach.
    internal static double? MeasureRate(ReadOnlySpan<(double Time, double Progress)> rise, double height)
    {
        if (rise.Length < 10 || rise[^1].Time - rise[0].Time < 150 || height <= 0 ||
            FitRise(rise, rise.Length, curved: true, decay: 1) is not { } fit) return null;
        double rate = fit.B / fit.Span;
        double pixelTime = 1.25 * Derivative(rise[^1].Progress, curved: true) / (height * rate);
        return SlopeError(fit, fit.Rms / rate, pixelTime) <= .08 ? rate : null;
    }

    // One bad frame must not bend the rise.
    private static Fit? FitRise(ReadOnlySpan<(double Time, double Progress)> history, int count, bool curved, double decay)
    {
        if (FitLine(history, count, curved, decay, skipIndex: -1) is not { } fit) return null;

        if (count >= 5)
        {
            Span<double> absRes = stackalloc double[count];
            Span<double> sorted = stackalloc double[count];
            int worst = 0;
            for (int i = 0; i < count; i++)
            {
                double x = (history[i].Time - fit.LastTime) / fit.Span;
                double r = Math.Abs(Transform(history[i].Progress, curved) - (fit.A + fit.B * x));
                absRes[i] = r;
                sorted[i] = r;
                if (r > absRes[worst]) worst = i;
            }
            sorted.Sort();
            double med = sorted[count / 2];
            if (absRes[worst] > Math.Max(0.015, 3.0 * med) &&
                FitLine(history, count, curved, decay, skipIndex: worst) is { } trimmed)
                fit = trimmed;
        }
        return fit;
    }

    private static Fit? FitLine(ReadOnlySpan<(double Time, double Progress)> history, int count, bool curved, double decay, int skipIndex)
    {
        double lastTime = history[count - 1].Time;
        double span = lastTime - history[0].Time;
        if (span <= 0) return null;

        double sw = 0, sx = 0, sxx = 0, sy = 0, sxy = 0;
        for (int i = 0; i < count; i++)
        {
            if (i == skipIndex) continue;
            double x = (history[i].Time - lastTime) / span;
            double y = Transform(history[i].Progress, curved);
            double w = Math.Pow(decay, count - 1 - i);
            sw += w;
            sx += w * x;
            sxx += w * x * x;
            sy += w * y;
            sxy += w * x * y;
        }
        double det = sw * sxx - sx * sx;
        if (!double.IsFinite(det) || det < 1e-12) return null;
        double a = (sxx * sy - sx * sxy) / det;
        double b = (sw * sxy - sx * sy) / det;
        if (!double.IsFinite(a) || !double.IsFinite(b) || b <= 0) return null;

        double errSq = 0;
        int used = 0;
        for (int i = 0; i < count; i++)
        {
            if (i == skipIndex) continue;
            double x = (history[i].Time - lastTime) / span;
            double e = Transform(history[i].Progress, curved) - (a + b * x);
            errSq += Math.Pow(decay, count - 1 - i) * e * e;
            used++;
        }
        double rms = Math.Sqrt(errSq / Math.Max(1.0, sw - 2.0));
        return new Fit(a, b, span, lastTime, rms, used, sx / sw, sy / sw);
    }
}
