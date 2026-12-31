//! Stroke-local rise and fall speeds in physical pixels per millisecond.
//! Never include a plateau or a later bounce in the first descent.
#[derive(Default)]
pub(super) struct Rise {
    rates: [(f64, f64, f64); 5],
    count: usize,
    quiet: usize,
    last: Option<(f64, f64)>,
    done: bool,
    pub speed: Option<f64>,
    pub discontinuous: bool,
}
impl Rise {
    pub fn observe(&mut self, ms: f64, gap: f64, bar: f64) {
        if self.done
            || ms < 0.
            || bar < 5.
            || gap < 0.
            || !ms.is_finite()
            || self.last.is_some_and(|v| ms <= v.0)
        {
            return;
        }
        let Some((t, g)) = self.last.replace((ms, gap)) else {
            return;
        };
        let dt = ms - t;
        let travel = g - gap;
        let noise = 1f64.max(0.06 * bar);
        if dt > 42. {
            self.done = self.speed.is_some();
            self.count = 0;
            self.quiet = 0;
            return;
        }
        let rising = travel > noise;
        self.rates[self.count % 5] = (if rising { travel / dt } else { 0. }, travel, dt);
        self.count += 1;
        if !rising {
            self.quiet += 1;
            if self.quiet >= 2 {
                self.done = self.speed.is_some()
                    || self.count >= 2
                        && travel < -noise
                        && self.rates[(self.count - 2) % 5].1 < -noise;
                self.count = 0;
                self.quiet = 0;
            }
            return;
        }
        self.quiet = 0;
        let mut sorted = [0.; 5];
        let mut n = 0;
        let mut net = 0.;
        let window = &self.rates[..self.count.min(5)];
        for &(v, d, _) in window {
            net += d;
            if v > 0. {
                sorted[n] = v;
                n += 1;
            }
        }
        if n < 3 || net < 0.3 * bar {
            return;
        }
        sorted[..n].sort_unstable_by(f64::total_cmp);
        let speed = 0.5 * (sorted[(n - 1) / 2] + sorted[n / 2]);
        self.discontinuous |= window
            .iter()
            .any(|&(_, d, dt)| d > 2. * speed * dt + 2. * noise);
        self.speed = Some(speed);
    }
}
#[derive(Default)]
pub(super) struct Fall {
    start: Option<(f64, f64)>,
    last: f64,
    end: f64,
    at: f64,
    count: usize,
    ended: bool,
}
impl Fall {
    pub fn observe(&mut self, ms: f64, gap: f64, bar: f64) {
        if ms < 0. || gap < 0. || bar < 5. || self.start.is_some() && ms <= self.last {
            return;
        }
        self.last = ms;
        if self
            .start
            .is_none_or(|(_, peak)| gap < peak || !self.ended && self.count == 0 && gap == peak)
        {
            self.start = Some((ms, gap));
            self.end = gap;
            self.at = ms;
            self.count = 0;
            self.ended = false;
            return;
        }
        if self.ended {
            return;
        }
        let noise = 1f64.max(0.06 * bar);
        let (t, peak) = self.start.unwrap();
        let projected = peak + (gap - peak) * (self.at - t) / (ms - t);
        if ms - self.at > 42.
            || gap - self.end <= noise
            || self.count > 0 && (self.end - projected).abs() > 2. * noise
        {
            self.ended = true;
            return;
        }
        self.end = gap;
        self.at = ms;
        self.count += 1;
    }
    pub fn measure(&self, closest: f64, stop: f64, bar: f64) -> Option<f64> {
        let (t, peak) = self.start?;
        let tol = 1.5f64.max(0.09 * bar);
        if self.count < 2
            || (peak - closest).abs() > tol
            || (self.end - stop).abs() > tol
            || self.end - peak < 2.5f64.max(0.14 * bar)
        {
            return None;
        }
        Some((self.end - peak) / (self.at - t))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn speed_excludes_plateau_and_flags_a_jump() {
        let mut rise = Rise::default();
        let mut fall = Fall::default();
        for (k, g) in [45., 41., 37., 33., 29., 10., 5., 0., 0., 3., 6., 9., 9., 9.]
            .into_iter()
            .enumerate()
        {
            rise.observe(k as f64 * 16., g, 20.);
            fall.observe(k as f64 * 16., g, 20.);
        }
        assert!(rise.discontinuous);
        // Last five rising intervals cover 4, 4, 19, 5, and 5 pixels.
        assert_eq!(rise.speed, Some(5. / 16.));
        assert_eq!(fall.measure(0., 9., 20.), Some(3. / 16.));
    }
}
