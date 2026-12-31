// Measure settlement independently of the timing forecast. Never infer a make
// or a miss from a missing frame, an occluded edge, or a scheduled output.
use super::{
    forecast::Sample,
    pixels::{Image, Meter},
    shell,
};
use serde_json::{Value, json};
#[derive(Default)]
pub(super) struct Endpoint {
    pub token: i64,
    pub generation: i64,
    pub anchor: i64,
    pub half: i64,
    pub early: i64,
    pub mid: i64,
    meter: Meter,
    closest: f64,
    at: i64,
    approached: bool,
    continuous: bool,
    last: i64,
    count: usize,
    n: usize,
    peak: usize,
    contacts: usize,
    trace: super::trace::Trace,
    extent: [Option<f64>; 5],
    prior_extent: Option<f64>,
    peak_extent: Option<(f64, f64)>,
    masked: [bool; 5],
    split_at: Option<f64>,
    recent: [(f64, usize, bool); 5],
    approach: Option<f64>,
    line: Vec<(f64, f64)>,
    stroke_shell: Option<Value>,
    rise: super::speed::Rise,
    strip_fall: super::speed::Fall,
    ribbon_fall: super::speed::Fall,
}
/// Gap is measured from the physical arrow tip. The predictive shaft's
/// 8%-90% interval is only a search window and cannot define the finish.
pub(super) fn arrow_end(f: &Image<'_>, mut m: Meter) -> Option<Meter> {
    let x = m.x;
    let bar = f.bar();
    let h = f.height();
    if bar < 5. || x < bar || x >= f.w() - bar || m.y < 0. || m.y >= f.h() - 2. * bar {
        return None;
    }
    let y = super::detector::shaft_top(f, x, m.y)?;
    let depth = (1.65 * bar).max(0.80 * h).ceil().clamp(12., f.h()) as i32;
    let half = (0.35 * bar).round_ties_even().max(3.) as i32;
    let (mut start, mut count, mut last) = (-1, 0, -1);
    let top = y.round_ties_even() as i32;
    let white = |p: super::pixels::Pixel| p.l() >= 148. && p.c() <= 45;
    for d in 0..=depth.min(f.f.height as i32 - top - 1) {
        let py = (top + d) as f64;
        if white(f.at(x - 0.72 * bar, py)) && white(f.at(x + 0.72 * bar, py)) {
            if d as f64 <= 0.18 * bar {
                return None;
            }
            continue;
        }
        let (mut lit, mut n) = (0, 0);
        for dx in (-half..=half).step_by((half / 2).max(1) as usize) {
            let p = f.at(x + dx as f64, py);
            if p.colored(f.color, false) {
                continue;
            }
            n += 1;
            lit += i32::from(white(p));
        }
        if n == 0 || 2 * lit < n {
            continue;
        }
        if start < 0 || (d - last) as f64 > 3f64.max(0.48 * bar) {
            start = d;
            count = 0;
        }
        last = d;
        count += 1;
    }
    if (count as f64) < 4f64.max(0.34 * bar) || (last as f64) < 1.15 * bar {
        return None;
    }
    m.y = y;
    m.height = h;
    m.bar = bar;
    m.span = h;
    m.foot = y + h;
    m.progress = 1. - start as f64 / h;
    m.verified = true;
    Some(m)
}

/// A moving cap can seed a fresh shell after release. A colored spot on
/// its own cannot establish timing, position, or contact.
fn curve_end(f: &Image<'_>, m: Meter) -> Option<Meter> {
    let radius = (1.65 * m.bar).ceil().clamp(12., 64.) as i32;
    let inset = m.span - 0.96 * m.height;
    let slope = m.side * 0.69;
    let x = m.x - slope * inset;
    let y = m.y - inset;
    let nx = 1. / (1. + slope * slope).sqrt();
    let ny = -slope * nx;
    let mut spans = [(f64::INFINITY, f64::NEG_INFINITY, 0i32); 129];
    for py in (y as i32 - radius).max(0)..=(y as i32 + radius).min(f.f.height as i32 - 1) {
        for px in (x as i32 - radius).max(0)..=(x as i32 + radius).min(f.f.width as i32 - 1) {
            if !f.seed(px as usize, py as usize, false) {
                continue;
            }
            let dx = px as f64 - x;
            let dy = py as f64 - y;
            let row = radius + (-ny * dx + nx * dy).round_ties_even() as i32;
            if !(0..=2 * radius).contains(&row) {
                continue;
            }
            let u = nx * dx + ny * dy;
            let row = &mut spans[row as usize];
            row.0 = row.0.min(u);
            row.1 = row.1.max(u);
            row.2 += 1;
        }
    }
    let support = (0.18 * m.bar) as i32;
    let mut best: Option<(f64, f64, f64)> = None;
    for (i, pair) in spans[..2 * radius as usize + 1].windows(2).enumerate() {
        let (a, b) = (pair[0], pair[1]);
        if a.2.min(b.2) < support.max(2) {
            continue;
        }
        let widths = (a.1 - a.0, b.1 - b.0);
        if widths.0.min(widths.1) < 0.60 * m.bar || widths.0.max(widths.1) > 1.55 * m.bar {
            continue;
        }
        let center = 0.25 * (a.0 + a.1 + b.0 + b.1);
        let offset = i as f64 - radius as f64;
        if (center - 0.5 * (a.0 + a.1)).abs() > 0.14 * m.bar {
            continue;
        }
        if best
            .is_some_and(|(v, t, _)| offset - t < 0.65 * m.bar && (center - v).abs() < 0.4 * m.bar)
        {
            continue;
        }
        let distance = center * center + offset * offset;
        if best.is_none_or(|p| distance < p.2) {
            best = Some((center, offset, distance));
        }
    }
    best.and_then(|(c, v, _)| {
        shell::refine(
            f,
            m.x + nx * c - ny * v,
            m.y + ny * c + nx * v,
            m.side,
            m.score,
        )
    })
    .or_else(|| shell::refine(f, m.x, m.y, m.side, m.score))
}
/// Reject the tick itself and near-rim readings that conflict with the
/// independent narrow strip. A missing edge never denotes zero gap.
pub(super) fn accepted(
    gap: f64,
    edge: &mut super::trace::Edge,
    marker: Option<f64>,
    radius: f64,
    m: Meter,
    split: usize,
    solid: usize,
) -> bool {
    let tol = 1.5f64.max(0.09 * m.bar);
    let covered = marker.is_some_and(|line| {
        (gap - line).abs() <= radius || edge.gap.is_some_and(|s| (s - line).abs() <= radius)
    });
    if covered || edge.masked && gap <= 1.24 * m.bar {
        edge.masked = true;
        edge.gap = None;
        return false;
    }
    let near = (0.15 * m.bar).max(tol + 0.5);
    if gap > near {
        if edge.gap.is_some_and(|v| v <= tol + 0.5) {
            *edge = Default::default();
        }
        return true;
    }
    if edge.gap.is_some_and(|s| {
        (gap - s).abs() <= tol
            && (gap > tol || s <= tol + 0.5)
            && (s > tol || gap <= tol + 0.5)
            && (gap > tol || m.inferred || split > 0 || solid == 0)
    }) {
        return true;
    }
    if !edge.masked && edge.gap.is_some_and(|s| s <= near) {
        *edge = Default::default();
    }
    false
}

impl Endpoint {
    pub fn start(
        &mut self,
        token: i64,
        generation: i64,
        anchor: i64,
        m: Meter,
        h: &[Sample],
        landmarks: [i64; 3],
    ) {
        if m.bar < 5. {
            return;
        }
        let mut speed = super::speed::Rise::default();
        for s in h {
            if s.p > 0. && s.p < 1. {
                speed.observe(s.t, (1. - s.p) * m.span, m.bar);
            }
        }
        let approach = speed.speed.filter(|_| !speed.discontinuous);
        let stroke_shell=(m.verified&&m.side!=0.).then(||{
      let rim=m.foot-m.span;
      json!({"progress":m.progress,"rim":rim,"foot":m.foot,"width":1.2*m.bar,
       "rimX":m.x-m.side*0.69*(m.y-rim),"leadingEdge":m.foot-m.span*m.progress,"curvature":-m.side*171./244.})
    });
        *self = Self {
            token,
            generation,
            anchor,
            half: landmarks[2],
            early: landmarks[0],
            mid: landmarks[1],
            meter: m,
            closest: f64::INFINITY,
            continuous: true,
            approached: m.progress < 0.75,
            approach,
            stroke_shell,
            ..Self::default()
        };
    }
    pub fn tick(
        &mut self,
        f: &Image<'_>,
        now: i64,
        ms: f64,
        found: Option<Meter>,
    ) -> Option<Value> {
        if self.anchor == 0 {
            return None;
        }
        let elapsed = (now - self.anchor) as f64 * ms;
        if elapsed > 680. {
            self.anchor = 0;
            return None;
        }
        let m = self.meter;
        let cur = found.filter(|v| {
            v.side == m.side
                && (m.x - v.x).abs() < 0.32 * m.height
                && (m.y - v.y).abs() < 0.32 * m.height
        });
        let hint = cur.unwrap_or(m);
        f.queue(hint.x, hint.y);
        let fresh = if m.side == 0. {
            arrow_end(f, hint)
        } else {
            curve_end(f, hint)
        };
        let Some(mut cur) = fresh else {
            if m.side != 0. && elapsed >= 0. {
                self.trace
                    .observe(elapsed, None, Default::default(), None, m.bar);
            }
            return None;
        };
        cur.inferred = m.inferred;
        self.meter = cur;
        let mut split = 0;
        let mut solid = 0;
        let mut run = 0;
        let mut marker = None;
        let (origin, tip) = if cur.side == 0. {
            (cur.x, cur.foot - cur.span)
        } else {
            let inset = cur.span - 0.96 * cur.height;
            (cur.x - cur.side * 0.69 * inset, cur.y - inset)
        };
        let mut marker_radius = 0.;
        let (mut marker_run, mut left_lit, mut right_lit) = (0, false, false);
        let mut rows = [0u8; 97];
        let depth = (3.2 * cur.bar).ceil().clamp(10., 96.) as usize;
        let scan_start = if cur.side == 0. {
            depth as i32 + 1
        } else {
            -(0.6 * cur.bar) as i32
        };
        for j in scan_start..=depth as i32 {
            let d = j as f64;
            let dy = d - 79.25 * f.scale;
            let r = 122. * f.scale;
            let chord = (r * r - dy * dy).max(1.).sqrt();
            let initial = (r * r - (79.25 * f.scale).powi(2)).max(1.).sqrt();
            let x = origin + cur.side * (chord - initial);
            let y = tip + d;
            let k = -cur.side * dy / chord;
            let u = cur.bar / (1. + k * k).sqrt();
            let at = |q: f64| f.at(x + q * u, y - q * u * k);
            let white = |q| {
                let p = at(q);
                p.l() >= 148. && p.c() <= 45
            };
            let color = |q| at(q).colored(f.color, false);
            let mut whites = 0;
            let mut greens = 0;
            for q in [-0.10, 0., 0.10] {
                if color(q) {
                    greens += 1;
                } else if white(q) {
                    whites += 1;
                }
            }
            if marker.is_none() && d <= 3. * cur.bar {
                let (left, right) = (white(-0.44), white(0.44));
                if (left || right) && white(0.) {
                    marker_run += 1;
                    left_lit |= left;
                    right_lit |= right;
                } else {
                    let n = marker_run as f64;
                    if left_lit && right_lit && n >= 2f64.max(0.08 * cur.bar) && n <= 0.5 * cur.bar
                    {
                        marker_radius = 0.5 * (n + 1.);
                        marker = Some(d - marker_radius);
                    }
                    marker_run = 0;
                    left_lit = false;
                    right_lit = false;
                }
            }
            if j < 0 {
                continue;
            }
            let bright = |q, limit| {
                let p = at(q);
                p.l() >= 155. && p.c() <= limit
            };
            let limit = if d < 0.65 * cur.bar { 45 } else { 40 };
            if [-0.11, 0., 0.11]
                .into_iter()
                .filter(|&q| bright(q, limit))
                .count()
                >= 2
            {
                rows[j as usize] = if bright(-0.4, 40) || bright(0.4, 40) {
                    2
                } else {
                    1
                };
            }
            if d < 0.9 * cur.bar && (color(-0.39) || color(-0.46)) && (color(0.39) || color(0.46)) {
                if whites >= 2 {
                    run += 1;
                    split = split.max(run);
                } else {
                    run = 0;
                }
                if greens >= 2 {
                    solid += 1;
                }
            } else {
                run = 0;
            }
        }
        if let Some(d) = marker {
            if self.line.len() < 128 {
                self.line.push((elapsed, d));
            }
        }
        if elapsed < 0. {
            return None;
        }
        let mut edge = if cur.side == 0. {
            super::trace::Edge::default()
        } else {
            super::trace::edge(&rows[..=depth], cur.bar)
        };
        let gap = (1. - cur.progress) * cur.span;
        let measured = (cur.side == 0.
            || accepted(gap, &mut edge, marker, marker_radius, cur, split, solid))
        .then_some(gap);
        if cur.side != 0. {
            self.trace.observe(elapsed, measured, edge, marker, cur.bar);
        }
        if let Some(tip) = edge.gap {
            self.strip_fall.observe(elapsed, tip, cur.bar);
        }
        let gap = measured?;
        let extent = fresh.filter(|v| v.verified).map(|v| v.progress * v.span);
        self.extent[self.count % 5] = extent;
        let masked = marker.is_some_and(|t| (t - gap).abs() <= 0.35 * cur.bar);
        self.masked[self.count % 5] = masked;
        if !masked
            || edge
                .gap
                .is_some_and(|g| (g - gap).abs() <= 1.5f64.max(0.09 * cur.bar))
        {
            self.rise.observe(elapsed, gap, cur.bar);
            if !edge.masked {
                self.ribbon_fall.observe(elapsed, gap, cur.bar);
            }
        }
        if self.last > 0 && (now - self.last) as f64 * ms > 42. {
            self.n = 0;
            self.prior_extent = None;
            if self.closest > 0.25 * cur.bar {
                self.continuous = false;
            }
        }
        if gap >= 0.70 * cur.bar && self.closest > 0.55 * cur.bar {
            self.approached = true;
        }
        if self.last == 0 && gap < 0.70 * cur.bar {
            self.continuous = false;
        }
        if gap < self.closest {
            self.closest = gap;
            self.at = now;
        }
        let tolerance = (0.09 * cur.bar).max(1.5);
        let colored = cur.side != 0. && !cur.inferred;
        let contact = colored
            && gap <= tolerance
            && split as f64 >= (0.10 * cur.bar).round_ties_even().max(1.)
            && self.approached
            && edge
                .gap
                .is_some_and(|g| g <= tolerance + 0.5 && (gap - g).abs() <= tolerance);
        if contact {
            self.contacts += 1;
        }
        if gap <= tolerance {
            if colored && self.approached && !edge.masked && split > self.peak {
                self.peak = split;
                self.split_at = Some(elapsed);
            }
            if let Some((a, b)) = extent.zip(self.prior_extent) {
                if (a - b).abs() <= tolerance && self.peak_extent.is_none_or(|v| v.0 < a.min(b)) {
                    self.peak_extent = Some((a.min(b), elapsed));
                }
            }
            self.prior_extent = extent;
        } else {
            self.prior_extent = None;
        }
        self.recent[self.count % 5] = (gap, solid, contact);
        self.last = now;
        self.count += 1;
        self.n += 1;
        if elapsed < 390. || self.count < 6 || self.n < 5 || !self.approached {
            return None;
        }
        let mut gaps = self.recent.map(|v| v.0);
        gaps.sort_unstable_by(f64::total_cmp);
        if gaps[3] - gaps[1] > tolerance {
            return None;
        }
        let mut solids = self.recent.map(|v| v.1);
        solids.sort_unstable();
        let contacts = self.recent.iter().filter(|v| v.2).count();
        let stop = gaps[2];
        let retreat = stop - self.closest;
        let reversed = retreat >= (0.14 * cur.bar).max(2.5)
            && self.closest < 0.4 * cur.bar
            && (now - self.at) as f64 * ms >= 50.;
        let cap_retreat = self.split_at.is_some_and(|v| elapsed - v >= 50.)
            && retreat >= (0.14 * cur.bar).max(2.5)
            && self.peak as f64 >= (0.2 * cur.bar).max(3.)
            && solids[2] as f64 >= (0.32 * cur.bar).max(4.);
        let fill_retreat =
            self.peak_extent
                .filter(|v| elapsed - v.1 >= 50.)
                .and_then(|(peak, _)| {
                    let mut v = self.extent.map(|e| e.unwrap_or(f64::INFINITY));
                    v.sort_unstable_by(f64::total_cmp);
                    v[2].is_finite().then_some((peak - v[2]).max(0.))
                });
        let distant = self.closest >= cur.bar && retreat <= 0.65 * cur.bar;
        let position = if stop <= tolerance {
            if !colored || contacts >= 3 {
                "top"
            } else {
                "unresolved"
            }
        } else if reversed
            && (cur.side == 0.
                || cap_retreat
                || fill_retreat.is_some_and(|d| d >= (0.14 * cur.bar).max(2.5)))
        {
            "reversed"
        } else if self.continuous
            && stop >= tolerance + 1.
            && (distant || retreat <= tolerance)
            && self.masked.iter().filter(|&&m| m).count() < 3
        {
            "short"
        } else {
            "unresolved"
        };
        let peak_ms = (self.at - self.anchor) as f64 * ms;
        let mut fill = self
            .trace
            .measure(elapsed, cur.bar, self.closest, peak_ms, stop);
        if fill["position"] == "top" && (colored && contacts < 3 || stop > tolerance) {
            fill["position"] = json!("unresolved");
            fill["reliable"] = json!(false);
        }
        let turn = if cur.inferred {
            None
        } else {
            self.trace.turn(
                cur.bar,
                self.closest,
                stop,
                position,
                &fill,
                !self.rise.discontinuous,
            )
        };
        let (a, b) = fill["peakGapPx"]
            .as_f64()
            .zip(fill["settledGapPx"].as_f64())
            .filter(|_| fill["reliable"] == true)
            .unwrap_or((self.closest, stop));
        let fall = self
            .strip_fall
            .measure(a, b, cur.bar)
            .or_else(|| self.ribbon_fall.measure(a, b, cur.bar));
        let closest_line = self
            .line
            .iter()
            .min_by(|a, b| a.1.abs().total_cmp(&b.1.abs()));
        let reliable = if cur.inferred {
            fill["reliable"] == true || position == "short" && distant
        } else {
            position != "unresolved"
        };
        let conflict = !cur.inferred
            && position != "unresolved"
            && fill["reliable"] == true
            && fill["position"] != position;
        let measured = if conflict {
            "unresolved"
        } else if fill["reliable"] == true {
            fill["position"].as_str().unwrap_or("unresolved")
        } else if cur.inferred {
            "unresolved"
        } else {
            position
        };
        let finish = json!({
           "generation":self.generation,"token":self.token,"anchor":self.anchor,"landmark":self.mid,"earlyLandmark":self.early,
           "position":position,"measuredPosition":measured,"conflicting":conflict,"closestPx":self.closest,
           "stoppedPx":stop,"capWidthPx":cur.bar,"samples":self.count,"inferredCap":cur.inferred,"fillRetreatPx":fill_retreat,
           "whiteLineSamples":self.line.len(),"firstWhiteLinePx":self.line.first().map(|v|v.1),"lastWhiteLinePx":self.line.last().map(|v|v.1),
           "whiteLineClosestMs":closest_line.map(|v|v.0),"closestWhiteLinePx":closest_line.map(|v|v.1),
           "peakSplitRows":self.peak,"settledSolidRows":solids[2],"capRetreat":cap_retreat,"closestFromAnchorMs":peak_ms,
           "fill":fill,"turn":turn,
           "fillSpeedPxPerMs":self.rise.speed,"approachSpeedPxPerMs":self.approach,"retractionSpeedPxPerMs":fall,"discontinuousRise":self.rise.discontinuous,"strokeShell":self.stroke_shell,
           "sourceWidth":f.f.width,"sourceHeight":f.f.height,"anchorFromHalfMs":(self.half>0).then(||(self.anchor-self.half)as f64*ms),
           "capContactSamples":colored.then_some(self.contacts),"settledCapContacts":colored.then_some(contacts)
        });
        if reliable {
            self.anchor = 0;
        }
        Some(finish)
    }
}
