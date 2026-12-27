namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Weighted linear OLS in curved-meter time with single-frame outlier trimming.</summary>
internal static class NbaMeterForecast
{
    internal const double CurvedExponent = 0.65;
    internal sealed record Estimate(double Tau, double Velocity, double Uncertainty, double ModelSpread, string Model, double NormalizedRate = 0);
    private readonly record struct Fit(double A, double B, double Span, double LastTime, double Rms, int Used);

    // Progress and target are physical. Keep the measured 1% onset in the
    // acceleration fit only, so the fitted time axis now ends at the rim.
    private const double Onset = .01;
    private static double Phase(double p) => Math.Max(1e-6, (p - Onset) / (1 - Onset));
    private static double Transform(double p, bool curved) => curved ? Math.Pow(Phase(p), CurvedExponent) : p;
    private static double Derivative(double p, bool curved) => curved
        ? CurvedExponent * Math.Pow(Phase(p), CurvedExponent - 1.0) / (1 - Onset) : 1.0;

    internal static Estimate? Predict((double Time, double Progress)[] history, int count, double target, double height, bool curved)
    {
        if (count < 4 || count > history.Length || !double.IsFinite(target) || !double.IsFinite(height) || height <= 0) return null;
        for (int i = 0; i < count; i++)
            if (!double.IsFinite(history[i].Time) || !double.IsFinite(history[i].Progress)
                || i > 0 && history[i].Time <= history[i - 1].Time) return null;

        if (FitLine(history, count, curved, skipIndex: -1) is not { } fit) return null;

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
                FitLine(history, count, curved, skipIndex: worst) is { } trimmed)
                fit = trimmed;
        }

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
        return new Estimate(tau, velocity, uncertainty, 0, curved ? "power-0.65" : "linear", dyDt);
    }

    private static Fit? FitLine((double Time, double Progress)[] history, int count, bool curved, int skipIndex)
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
            double w = Math.Pow(0.88, count - 1 - i);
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
            errSq += Math.Pow(0.88, count - 1 - i) * e * e;
            used++;
        }
        double rms = Math.Sqrt(errSq / Math.Max(1.0, sw - 2.0));
        return new Fit(a, b, span, lastTime, rms, used);
    }
}
