//! Estimate a pace for each sweep independently. Near the opening, a one
//! pixel error can dominate the slope, so retain the uncertainty of the pace
//! estimate out to the target even when all crossing intervals overlap.
use super::{forecast::Estimate, pixels::Meter, sweeps::Reference};
fn median(xs: &[f64]) -> f64 {
    let mut tmp = [0.; 13];
    let n = xs.len();
    tmp[..n].copy_from_slice(xs);
    tmp[..n].sort_unstable_by(f64::total_cmp);
    (tmp[(n - 1) / 2] + tmp[n / 2]) * 0.5
}
fn fit(times: &[f64], phase: &[f64], end: f64, edge: f64) -> Option<(f64, f64)> {
    let n = times.len() as f64;
    let mt = times.iter().sum::<f64>() / n;
    let mp = phase.iter().sum::<f64>() / n;
    let mut xx = 0.;
    let mut xy = 0.;
    for (&t, &p) in times.iter().zip(phase) {
        xx += (p - mp).powi(2);
        xy += (p - mp) * (t - mt);
    }
    if xx <= 0. {
        return None;
    }
    let slope = xy / xx;
    if !(0.7..=1.4).contains(&slope) {
        return None;
    }
    let residual = times
        .iter()
        .zip(phase)
        .map(|(t, p)| (t - mt - slope * (p - mp)).powi(2))
        .sum::<f64>();
    let variance = (edge * edge * (n - 2.)).max(residual) / (n - 4.).max(1.) / xx;
    let variation = 0.02f64.powi(2).max((slope - 1.).powi(2) - 9. * variance);
    let pace = 1. + (slope - 1.) * variation / (variation + variance);
    let remaining = ((slope - pace).powi(2) - 4. * variance).max(0.);
    let doubt = (variation * variance / (variation + variance) + remaining).sqrt();
    Some((pace, doubt * (end - mp).max(0.)))
}
pub(super) fn align(
    refs: &[Reference],
    readings: &[(f64, f64)],
    m: Meter,
    t: f64,
    target: f64,
    opening: Option<f64>,
    gray: bool,
) -> Option<Estimate> {
    let mut candidates = [(0., 0., 0., 0.); 5];
    let mut deadlines = [0.; 5];
    let mut count = 0;
    for reference in refs {
        let mut times = [0.; 13];
        let mut phase = [0.; 13];
        let mut first = 0.;
        let mut n = 0;
        let end = *reference.times.last()?;
        if (readings.len() == 4 || gray && readings.len() == 3) && reference.levels[0] == 0.2 {
            if let Some(start) = opening.filter(|v| *v < readings[0].0) {
                times[0] = start;
                n = 1;
                first = 0.2;
            }
        }
        let mut speed = 0.;
        for &(at, q) in readings {
            if let Some((remaining, v)) = reference.at(q) {
                if n == 0 {
                    first = q;
                }
                times[n] = at;
                phase[n] = end - remaining;
                speed = v * target;
                n += 1;
            }
        }
        let dt = t - times[0];
        let rise = m.progress / target - first;
        let sparse = gray
            && m.inferred
            && readings.len() <= 4
            && n == 4
            && dt >= 90.
            && rise >= 0.20
            && m.score >= 0.85;
        if n < 5 && !sparse || dt < 75. || rise < 0.15 || !(0.00015..=0.03).contains(&speed) {
            continue;
        }
        let Some((pace, error)) = fit(&times[..n], &phase[..n], end, 0.5 / (m.span * speed)) else {
            continue;
        };
        for j in 0..n {
            times[j] -= pace * phase[j];
        }
        let shift = median(&times[..n]);
        let flank = if sparse { 2 } else { 3 };
        let drift = (median(&times[..flank]) - median(&times[n - flank..n])).abs();
        let current = (times[n - 1] - shift).abs();
        for time in &mut times[..n] {
            *time = (*time - shift).abs();
        }
        let deviation = median(&times[..n]);
        if deviation > 8. || drift > 12. || current > 16. {
            continue;
        }
        deadlines[count] = pace * end + shift;
        candidates[count] = (
            deadlines[count],
            (1.4826 * deviation).max(drift.max(current) * 0.5),
            speed / pace,
            error,
        );
        count += 1;
    }
    if count < 2 {
        return None;
    }
    let center = median(&deadlines[..count]);
    let mut spread = 0f64;
    let mut n = 0;
    let mut residual = [0.; 5];
    let mut velocities = [0.; 5];
    let mut errors = [0.; 5];
    for &(deadline, dev, velocity, error) in &candidates[..count] {
        let delta = (deadline - center).abs();
        if delta > 12. {
            continue;
        }
        spread = spread.max(delta);
        residual[n] = dev;
        velocities[n] = velocity;
        errors[n] = error;
        n += 1;
    }
    if n < 2 || 2 * n <= count {
        return None;
    }
    let velocity = median(&velocities[..n]);
    let resolution = 1. / (m.span * velocity);
    let uncertainty = (resolution.powi(2)
        + spread.powi(2)
        + median(&residual[..n]).powi(2)
        + median(&errors[..n]).powi(2))
    .sqrt();
    Some(Estimate {
        tau: center - t,
        velocity,
        uncertainty,
        rate: 0.,
    })
}
