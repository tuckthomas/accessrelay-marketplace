namespace EliteScriptStudio.Packs.Nba2K27;

// One track per HUD layout for the current assistance session. The host still
// validates every change and is the only owner of the active correction.
internal sealed class NbaLiveTiming(bool coverage, bool minimalGreen = false)
{
    private double? _established, _early, _late, _initial;
    private string? _pending, _lastFullPair;
    internal double? ExpectedCorrection { get; private set; }

    // Switching layouts or a rejected host update breaks a run of misses.
    // Retain only a setting that produced two Excellent grades on this layout.
    internal void Restart(bool resetBaseline = false)
    {
        _early = _late = ExpectedCorrection = null;
        _pending = _lastFullPair = null;
        if (resetBaseline) _initial = _established = null;
    }

    internal AdaptiveTimingStep Refine(AdaptiveTimingStep step, string timing, bool clamped)
    {
        double current = step.PreviousCorrectionMs;
        _initial ??= current;
        if (clamped || timing == "excellent")
        {
            bool confirmed = _pending == "excellent" && ExpectedCorrection == current;
            Restart();
            if (!clamped)
            {
                ExpectedCorrection = current;
                _pending = timing;
                if (confirmed) _established = current;
            }
            return step;
        }
        ExpectedCorrection = step.NextCorrectionMs;
        if (step.DeltaMs == 0)
        {
            _pending = timing;
            return step;
        }

        // The base policy has already required two matching directions at this
        // exact setting. Slight or mixed-severity grades retain its small step.
        bool strongPair = _pending == timing && timing is ("early" or "late");
        _pending = null;
        int direction = Math.Sign(step.DeltaMs);
        double? opposite = direction > 0 ? _late : _early;
        bool repeated = _lastFullPair == timing;
        _lastFullPair = strongPair ? timing : null;
        if (direction > 0) _early = current;
        else _late = current;
        if (opposite is { } stale && direction * (stale - current) <= 0)
        {
            if (direction > 0) _late = null;
            else _early = null;
            opposite = null;
        }
        double next = step.NextCorrectionMs;
        if (minimalGreen)
        {
            // Each confirmed pair buys one millisecond, even on a repeated
            // miss or a change of direction. Never jump to a previous bracket.
            next = current + direction;
        }
        else if (opposite is { } bound)
        {
            // Stay in the bracket, including when the endpoints are only half
            // a millisecond apart. A small miss never increases the base step.
            double gap = Math.Abs(bound - current);
            double half = Math.Min(gap, Math.Max(.5, Math.Round(gap) / 2));
            next = current + direction * (strongPair ? half : Math.Min(half, Math.Abs(step.DeltaMs)));
        }
        else if (strongPair && _established is { } good && direction * (good - current) > 0)
        {
            next = good;
        }
        else if (strongPair && (coverage || repeated))
        {
            // Distance keeps the original first step. Escalate by one step
            // only after a second confirmed pair at the adjusted setting.
            double magnitude = coverage && repeated ? 16 : 8;
            next = current + direction * magnitude;
        }

        // A run of misses cannot erase a verified setting. Move the center
        // only after another two verified finishes or an explicit adjustment.
        if ((_established ?? (minimalGreen ? _initial : null)) is { } center)
            next = Math.Clamp(next, center - 8, center + 8);
        next = Math.Clamp(next, Math.Min(current, -100), Math.Max(current, 100));
        ExpectedCorrection = next;
        if (next == current)
            return new(current, current, 0, "Timing held at the limit around the last verified setting.");
        if (next == step.NextCorrectionMs) return step;
        return new(current, next, next - current,
            $"Two {timing} grades moved the correction from {current:+0.#;-0.#;0} to {next:+0.#;-0.#;0} ms.");
    }
}
