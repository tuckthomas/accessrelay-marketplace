// The only free parameters in the curved shell are reflection and translation.
// Width, span and bend are determined by the original capture resolution.
use super::pixels::{Image, Meter, Pixel};
#[derive(Clone, Copy)]
struct Arc {
    x: f64,
    y: f64,
    side: f64,
    scale: f64,
}
impl Arc {
    fn center(self, y: f64) -> (f64, f64) {
        let r = 122. * self.scale;
        let d = y - self.y;
        let h = (r * r - d * d).max(1.).sqrt();
        (self.x + self.side * (h - r), -self.side * d / h)
    }
    fn foot(self) -> f64 {
        self.y + 91.75 * self.scale
    }
    fn width(self) -> f64 {
        21. * self.scale
    }
    fn cross(self, f: &Image<'_>, y: f64, q: f64) -> Pixel {
        let (x, s) = self.center(y);
        let u = self.width() * q / (1. + s * s).sqrt();
        f.at(x + u, y - s * u)
    }
    fn strip(self, f: &Image<'_>, y: f64) -> f64 {
        let (x, s) = self.center(y);
        let dx = 0.09 * self.width() / (1. + s * s).sqrt();
        (2. * f.bilinear(x, y) + f.bilinear(x + dx, y - s * dx) + f.bilinear(x - dx, y + s * dx))
            * 0.25
    }
    fn inner(self, f: &Image<'_>, y: f64) -> Option<f64> {
        let a = self.cross(f, y, -0.37).l();
        let b = self.cross(f, y, 0.37).l();
        (a.min(b) <= 135. && a.max(b) <= 164.).then_some(a.min(b))
    }
    /// A bright background can join the fill at its foot. Only when
    /// the center stays lit past the end, corroborate the fixed span with
    /// a visible outer cap edge and independent endings of both rails.
    fn bright_foot(self, f: &Image<'_>) -> Option<f64> {
        let width = self.width();
        let radius = (0.32 * width).ceil() as i32;
        let rim = (self.foot() - f.span()).round_ties_even();
        if rim < radius as f64 || self.foot() + radius as f64 >= f.h() {
            return None;
        }
        let support = |y| {
            [-0.27, -0.18, -0.09, 0., 0.09, 0.18, 0.27]
                .into_iter()
                .filter(|&q| self.cross(f, y, q).colored(f.color, false))
                .count()
        };
        let mut before = support(rim - radius as f64 - 1.);
        for j in -radius..=radius {
            let y = rim + j as f64;
            let count = support(y);
            let crossing = before < 4 && count >= 4;
            before = count;
            if !crossing || support(y + 1.) < 5 || support(y + 2.) < 5 {
                continue;
            }
            let foot = y + f.span();
            let arc = Arc {
                y: foot - 91.75 * self.scale,
                ..self
            };
            let offset = (0.17 * width).max(2.);
            if arc.strip(f, foot - offset) < 152. || arc.strip(f, foot + offset) < 148. {
                continue;
            }
            let end = |side: f64| {
                let mut votes = 0;
                for q in [0.30, 0.34, 0.38, 0.42] {
                    let inner = arc.cross(f, foot - offset, side * q);
                    let outer = arc.cross(f, foot + offset, side * q);
                    if inner.c() < 45
                        && (65.0..=137.).contains(&inner.l())
                        && (outer.c() > 45 || outer.l() - inner.l() > 18.)
                    {
                        votes += 1;
                    }
                }
                votes >= 2
            };
            if end(-1.) && end(1.) {
                return Some(foot);
            }
        }
        None
    }
    fn find_foot(self, f: &Image<'_>) -> Option<f64> {
        let radius = (self.width() * 0.52).ceil() as i32;
        let mut best = 0.;
        let mut foot = None;
        let guess = self.foot().round_ties_even();
        for j in -radius..=radius {
            let y = guess + j as f64;
            if y >= f.h() - 1. {
                continue;
            }
            let inner = self.strip(f, y - 2.);
            if inner < 152. || self.cross(f, y - 2., 0.).c() > 44 {
                continue;
            }
            let a = self.strip(f, y);
            let b = self.strip(f, y + 1.);
            if a < 148. || b >= 148. || a - b < 4. || self.inner(f, y - 3.).is_none() {
                continue;
            }
            let score = (inner - b).min(50.) - (j.abs() * 24 / radius) as f64;
            if score > best {
                best = score;
                foot = Some(y + (a - 148.) / (a - b));
            }
        }
        // The original subpixel fit is preferable on an unambiguous
        // luminance cutoff. A bright continuation needs independent edges.
        if foot.is_none_or(|y| self.strip(f, y + 2.) >= 148.) {
            if let Some(verified) = self.bright_foot(f) {
                return Some(verified);
            }
        }
        if foot.is_some() {
            return foot;
        }
        let past = |y| {
            let rail = |q| {
                let p = self.cross(f, y, q);
                if p.c() > 44 { 255. } else { p.l() }
            };
            rail(-0.37).min(rail(0.37))
        };
        for j in -radius..=radius {
            let y = guess + j as f64;
            if y >= f.h() - 2. {
                continue;
            }
            let Some(dark) = self.inner(f, y - 3.) else {
                continue;
            };
            let end = past(y);
            if end <= 135. || end - dark < 22. {
                continue;
            }
            let outside = self.cross(f, y + 2., 0.);
            if self.cross(f, y - 2., 0.).c() > 44
                || self.strip(f, y - 2.) < 152.
                || outside.l() < 148.
            {
                continue;
            }
            let beyond = past(y + 2.);
            if outside.c() > 44
                || beyond > 135.
                    && self.strip(f, y + 2.) - beyond < 18.
                    && self.strip(f, y - 3.) - dark > 36.
            {
                return Some(y - 0.5);
            }
        }
        None
    }
    fn leading(self, f: &Image<'_>) -> Option<f64> {
        let foot = self.foot();
        let gap = (0.095 * self.width()).round_ties_even().max(1.) as i32;
        let marker_gap = (0.54 * self.width()).ceil() as i32;
        let search = gap + (0.08 * self.width()).ceil() as i32;
        let (mut start, mut lit, mut pending) = (-1, 0, -1);
        let (mut l, mut r) = (i32::MAX, i32::MAX);
        let mut marker = false;
        for y in ((foot - f.span()).floor() as i32..=foot.round_ties_even() as i32).rev() {
            let row = y as f64;
            if if start < 0 {
                foot - row > 0.32 * self.width()
            } else {
                start - y > 1 + if marker { marker_gap } else { search }
            } {
                break;
            }
            let center = self.cross(f, row, 0.);
            if center.c() > 44 || center.l() < 130. || self.strip(f, row) < 143. {
                continue;
            }
            let shoulder = |q| {
                let p = self.cross(f, row, q);
                p.l() > 146. && p.c() <= 60
            };
            let left = shoulder(-0.37);
            let right = shoulder(0.37);
            if left || right {
                if (1..4).contains(&lit) && left != right && start - y > gap {
                    start = -1;
                    lit = 0;
                }
                if left {
                    l = y;
                }
                if right {
                    r = y;
                }
                marker |= lit >= 4 && l <= y + 1 && r <= y + 1;
                pending = -1;
                continue;
            }
            if !marker && start >= 0 && start - y > gap + 1 {
                break;
            }
            if marker {
                if pending != y + 1 {
                    pending = y;
                    continue;
                }
                marker = false;
                pending = -1;
                lit += 1;
            }
            start = y;
            lit += 1;
        }
        let y = start as f64;
        if lit < 4 || (lit as f64) < 0.77 * (foot - y) {
            return None;
        }
        let low = self.strip(f, y - 1.);
        let high = self.strip(f, y);
        Some(if low < 143. && high - low >= 8. {
            y - 1. + (143. - low) / (high - low)
        } else {
            y
        })
    }
}
#[cfg(test)]
#[test]
fn bright_background_requires_the_tip_and_both_rail_ends() {
    use super::pixels::Color;
    use crate::Frame;
    let (w, h) = (2560, 1440);
    for side in [-1., 1.] {
        let arc = Arc {
            x: 1280.,
            y: 691.25,
            side,
            scale: 1.,
        };
        let foot = arc.foot();
        let rim = foot - 171.;
        for (cap, paired, bright) in [
            (true, true, true),
            (false, true, true),
            (true, false, true),
            (true, true, false),
        ] {
            let mut src = vec![0u8; 4 * w * h];
            for y in 590..810 {
                for x in 1190..1370 {
                    let dx = x as f64 - arc.x + side * 122.;
                    let dy = y as f64 - arc.y;
                    let radius = dx.hypot(dy);
                    let t = arc.y + 122. * dy / radius;
                    let q = radius - 122.;
                    let pixel = if t < rim || q.abs() > 10.5 {
                        [30; 3]
                    } else if cap && t < rim + 16. {
                        [45, 205, 70]
                    } else if t <= foot && q.abs() < 3.8 {
                        [190; 3]
                    } else if t <= foot || !paired && q > 4. {
                        [99; 3]
                    } else if bright {
                        [198; 3]
                    } else {
                        [24; 3]
                    };
                    let i = 4 * (y * w + x);
                    src[i..i + 3].copy_from_slice(&pixel);
                }
            }
            let frame = Frame::bgra(w, h, 4 * w, &src);
            let image = Image::new(&frame, Color::new(&serde_json::Value::Null));
            let tip = arc.bright_foot(&image);
            if cap && paired && bright {
                assert!((tip.unwrap() - foot).abs() <= 1.);
                assert_eq!(arc.find_foot(&image), tip);
            } else {
                assert!(tip.is_none());
                if !bright {
                    assert!((arc.find_foot(&image).unwrap() - foot).abs() < 1.);
                }
            }
        }
    }
}

fn rail(f: &Image<'_>, expected: f64, y: f64, half: f64, side: f64) -> Option<f64> {
    let radius = (0.72 * half).ceil() as i32;
    let mut best = 0.;
    let mut result = None;
    for j in -radius..=radius {
        let x = expected + j as f64;
        let inner = f.at(x - side * half * 0.29, y);
        if !(76.0..=130.).contains(&inner.l())
            || inner.c() > 35 && !(inner.c() > 60 && inner.colored(f.color, false))
        {
            continue;
        }
        let ridge = f.at(x, y).l();
        let contrast = ridge - inner.l();
        if contrast < 10. || ridge > 164. {
            continue;
        }
        let outside = f.at(x + side * half * 0.2, y).l();
        let score = contrast.min(34.) + (ridge - outside).clamp(-8., 20.) * 0.45
            - j.abs() as f64 * 12. / half;
        if score > best {
            best = score;
            result = Some(x);
        }
    }
    result
}
pub(super) fn refine(f: &Image<'_>, x: f64, y: f64, side: f64, score: f64) -> Option<Meter> {
    let bottom = y + 0.96 * f.height();
    let span = f.span();
    if side == 0. || bottom < span || bottom >= f.h() {
        return None;
    }
    let mut arc = Arc {
        x: x + side * 28. * f.scale,
        y: bottom - span + 79.25 * f.scale,
        side,
        scale: f.scale,
    };
    let (mut s, mut ss, mut e, mut es, mut n) = (0., 0., 0., 0., 0.);
    for i in 0..15 {
        let y = bottom - span * (0.83 - i as f64 * 0.052);
        let (cx, k) = arc.center(y);
        let half = arc.width() * 0.5 * (1. + k * k).sqrt();
        let Some(l) = rail(f, cx - half, y, half, -1.) else {
            continue;
        };
        let Some(r) = rail(f, cx + half, y, half, 1.) else {
            continue;
        };
        if l < 1. || r >= f.w() - 1. || !(0.75..=1.27).contains(&((r - l) / (2. * half))) {
            continue;
        }
        let d = (l + r) * 0.5 - cx;
        s += k;
        ss += k * k;
        e += d;
        es += d * k;
        n += 1.;
    }
    let det = n * ss - s * s;
    if n < 7. || det < 0.025 * n * n {
        return None;
    }
    let dy = (s * e - n * es) / det;
    let dx = (e + s * dy) / n;
    if dy.abs() > 0.65 * arc.width() || dx.abs() > 0.6 * arc.width() {
        return None;
    }
    arc.x += dx;
    arc.y += dy;
    // Bright floor, lettering or a uniform can be continuous with the
    // white channel. Its luminance then cannot anchor the foot. Recover
    // the bottom from the common cut of both interior rails, only when
    // this frame supplies a strong paired-rail fit on the whole arc.
    let foot = arc.find_foot(f).or_else(|| {
        if n < 9. {
            return None;
        }
        let guess = arc.foot().round_ties_even();
        let r = (0.32 * arc.width()).ceil() as i32;
        let mut best = None;
        let mut quality = 0.;
        for j in -r..=r {
            let y = guess + j as f64;
            let Some(before) = arc.inner(f, y - 3.) else {
                continue;
            };
            if before > 128. || arc.strip(f, y - 3.) < 148. {
                continue;
            }
            let mut matched = 0;
            for side in [-1., 1.] {
                for q in [0.31, 0.37, 0.43] {
                    let a = arc.cross(f, y - 3., q * side);
                    let b = arc.cross(f, y + 3., q * side);
                    if a.c() < 45 && a.l() < 138. && (b.l() - a.l() > 22. || b.c() > 45) {
                        matched += 1;
                    }
                }
            }
            let score = matched as f64 - (j.abs() as f64) / (r as f64);
            if matched >= 4 && score > quality {
                best = Some(y);
                quality = score;
            }
        }
        best
    })?;
    if foot < span || (foot - arc.foot()).abs() > 0.35 * arc.width() {
        return None;
    }
    arc.y += foot - arc.foot();
    let leading = arc.leading(f)?;
    let rim = foot - span;
    let origin = foot - 0.96 * f.height();
    let center = arc.center(rim).0 + side * 0.69 * (origin - rim);
    let mut m = Meter::curve(
        f,
        center,
        origin,
        side,
        foot,
        ((foot - leading) / span).clamp(0., 1.),
        score,
    );
    m.verified = true;
    Some(m)
}
#[derive(Clone, Copy)]
struct Section {
    x: f64,
    y: f64,
    dx: f64,
    dy: f64,
}
impl Section {
    fn new(cx: f64, cy: f64, side: f64, h: f64, bar: f64, t: f64) -> Self {
        let slope = side * (0.76 * (1. - 2. * t) - 0.07);
        let dx = bar / (1. + slope * slope).sqrt();
        Self {
            x: cx + side * h * (0.76 * t * (1. - t) - 0.07 * t),
            y: cy + h * t,
            dx,
            dy: -slope * dx,
        }
    }
    fn sample(self, f: &Image<'_>, q: f64) -> Pixel {
        f.at(self.x + self.dx * q, self.y + self.dy * q)
    }
    fn neutral(self, f: &Image<'_>, p: Pixel) -> bool {
        if p.c() < 25 {
            return true;
        }
        if p.c() > 52 {
            return false;
        }
        let a = self.sample(f, -1.3);
        let b = self.sample(f, 1.3);
        let (ar, ab, br, bb) = (a.r - a.g, a.b - a.g, b.r - b.g, b.b - b.g);
        if (ar - br).abs() > 24 || (ab - bb).abs() > 24 {
            return false;
        }
        let (r, blue) = ((ar + br) / 2, (ab + bb) / 2);
        if r.max(blue).max(0) - r.min(blue).min(0) < p.c() + 14 {
            return false;
        }
        let sr = p.r - p.g;
        let sb = p.b - p.g;
        let dot = sr * r + sb * blue;
        dot > 0 && ((sr * blue - sb * r).abs() as f64) <= 0.35 * dot as f64
    }
    fn outside(self, f: &Image<'_>, shade: f64) -> bool {
        let outer = |q| {
            let p = self.sample(f, q);
            (p.l() - shade).abs() > 15. || p.c() > 30
        };
        if (outer(-0.78) && outer(0.78)) || (outer(-1.15) && outer(1.15)) {
            return true;
        }
        let rim = |side: f64| {
            let mut peak = shade;
            for k in 0..9 {
                let q = 0.44 + 0.055 * k as f64;
                let p = self.sample(f, side * q);
                if q <= 0.70 && p.c() < 32 {
                    peak = peak.max(p.l());
                }
                if peak > shade + 9. && peak - p.l() >= 23. {
                    return true;
                }
            }
            false
        };
        rim(-1.) && rim(1.)
    }
}
pub(super) fn shade(hist: &[usize; 256], lo: usize, hi: usize) -> Option<f64> {
    let mut best = 0;
    let mut level = None;
    for i in lo..=hi {
        let n = hist[i - 3..=i + 3].iter().sum::<usize>();
        if n > best {
            best = n;
            level = Some(i as f64);
        }
    }
    level
}
/// Score the six cap-centred outline hypotheses. The GPU can eliminate a
/// hypothesis only by an upper bound. Survivors get the exact native samples.
pub(super) fn outline(f: &Image<'_>, x: f64, y: f64, side: f64) -> f64 {
    let h = f.height();
    let section = |t| Section::new(x, y, side, h, 21. * f.scale, t);
    let supported = |s: Section| {
        let center = s.sample(f, 0.);
        if center.c() >= 35 || center.l() <= 70. {
            return false;
        }
        let a = s.sample(f, -0.1);
        let b = s.sample(f, 0.1);
        let low = a.l().min(b.l()).min(center.l());
        let high = a.l().max(b.l()).max(center.l());
        a.c() < 35 && b.c() < 35 && low > 70. && high - low < 18.
    };
    let mut support = 0;
    for i in 2..30 {
        if support + 30 - i < 12 {
            return 0.;
        }
        if supported(section(i as f64 / 30.)) {
            support += 1;
            if support == 14 {
                break;
            }
        }
    }
    if support < 12 {
        return 0.;
    }
    let sep = |inner: Pixel, outer: Pixel| {
        (inner.l() - outer.l())
            .abs()
            .max((outer.c() - inner.c()) as f64 * 0.7)
    };
    let mut total = 0.;
    for i in 2..30 {
        let s = section(i as f64 / 30.);
        let c = s.sample(f, 0.);
        let a = s.sample(f, -0.6);
        let b = s.sample(f, 0.6);
        let rim = sep(s.sample(f, -0.32), a).min(sep(s.sample(f, 0.32), b));
        let contrast = sep(c, a).min(sep(c, b));
        total += if c.c() < 25 && c.l() > 55. { 0.2 } else { 0. }
            + 0.3 * (contrast / 55.).min(1.)
            + 0.5 * (rim / 50.).min(1.);
    }
    let mut penalty = 0.;
    for i in 1..=3 {
        let s = section(1. + i as f64 * 0.045);
        if s.y >= f.h() - 1. {
            break;
        }
        if supported(s) {
            penalty += 0.12;
        }
    }
    ((total / 28. * 1.6 * if support >= 14 { 1. } else { 0.88 }).min(1.) - penalty).max(0.)
}

pub(super) fn ribbon(
    f: &Image<'_>,
    cx: f64,
    cy: f64,
    side: f64,
    bar: f64,
    strict: bool,
    gray: bool,
) -> Option<Meter> {
    let h = f.height();
    let first = (0.06 * h).ceil() as usize;
    let last = (1.24 * h) as usize;
    if cy < 0. || cy + 0.96 * h >= f.h() {
        return None;
    }
    let section = |t| Section::new(cx, cy, side, h, bar, t);
    if gray {
        let mut matched = 0;
        for t in [0.24, 0.39, 0.55, 0.71, 0.84] {
            let s = section(t);
            let l = s.sample(f, -0.38);
            let r = s.sample(f, 0.38);
            if (62.0..=168.).contains(&l.l())
                && (l.l() - r.l()).abs() <= 15.
                && s.neutral(f, l)
                && s.neutral(f, r)
                && s.outside(f, 0.5 * (l.l() + r.l()))
            {
                matched += 1;
            }
        }
        if matched < 3 {
            return None;
        }
    }
    let mut hist = [0usize; 256];
    for row in (first..=last).step_by(2) {
        let t = row as f64 / h;
        if !(0.16..=0.88).contains(&t) {
            continue;
        }
        let s = section(t);
        for q in [-0.45, -0.33, 0.33, 0.45] {
            let p = s.sample(f, q);
            if s.neutral(f, p) {
                hist[p.l().round_ties_even() as usize] += 1;
            }
        }
    }
    let shade = shade(&hist, 66, 164)?;
    let threshold = (shade + 37.).max(136.);
    let (mut covered, mut body, mut outline, mut total, mut unread) = (0i32, 0, 0, 0i32, 0i32);
    let (mut start, mut end, mut lit, mut best_start, mut best_end, mut best_lit) =
        (0, 0, 0usize, 0, 0, 0usize);
    let mut in_window = false;
    let gap = (0.20 * bar).round_ties_even().max(3.) as usize;
    for row in first..=last {
        let t = row as f64 / h;
        let s = section(t);
        let mut bright = 0;
        let mut rail = [false; 11];
        for (i, q) in [
            -0.60, -0.45, -0.33, -0.22, -0.10, 0., 0.10, 0.22, 0.33, 0.45, 0.60,
        ]
        .into_iter()
        .enumerate()
        {
            let p = s.sample(f, q);
            let neutral = s.neutral(f, p);
            rail[i] = neutral && (p.l() - shade).abs() < 10.;
            if (3..=7).contains(&i) && neutral && p.l() >= threshold {
                bright += 1;
            }
        }
        let rails = (rail[1] || rail[2] || rail[3]) && (rail[7] || rail[8] || rail[9]);
        let green = |d| {
            [0.38, 0.46, 0.54]
                .into_iter()
                .any(|q| s.sample(f, q * d).colored(f.color, false))
        };
        let window = t <= 0.62 && !rails && green(-1.) && green(1.);
        if window {
            if in_window && unread as f64 <= 0.06 * h {
                total -= unread;
                covered += unread;
            }
            in_window = true;
            unread = 0;
        }
        if window && t >= 0.16 {
            covered += 1;
        } else if (0.16..=0.88).contains(&t) {
            total += 1;
            if rails {
                body += 1;
                in_window = false;
                if strict && s.outside(f, shade) {
                    outline += 1;
                }
            } else {
                unread += 1;
            }
        }
        if bright < 2
            || !(window || rail[0] || rail[1] || rail[2] || rail[8] || rail[9] || rail[10])
        {
            continue;
        }
        if lit == 0 || row - end > gap {
            start = row;
            lit = 0;
        }
        end = row;
        lit += 1;
        if t > 0.83
            && t < 1.12
            && lit >= 5
            && (end - start) as f64 >= (0.38 * bar).max(4.)
            && lit > best_lit
        {
            best_start = start;
            best_end = end;
            best_lit = lit;
        }
    }
    let confidence = body as f64 / total.max(1) as f64;
    let silhouette = outline as f64 / total.max(1) as f64;
    if covered as f64 > 1.8 * total as f64
        || strict && (confidence < 0.78 || silhouette < 0.65)
        || best_lit == 0
        || confidence < 0.72
        || (best_lit as f64) < (best_end - best_start + 1) as f64 * 0.8
    {
        return None;
    }
    let mut edge = best_start as f64;
    if best_start > first {
        let cross = |row: f64| {
            let s = section(row / h);
            (f.bilinear(s.x, s.y)
                + f.bilinear(s.x - 0.1 * s.dx, s.y - 0.1 * s.dy)
                + f.bilinear(s.x + 0.1 * s.dx, s.y + 0.1 * s.dy))
                / 3.
        };
        let a = cross(edge - 1.);
        let b = cross(edge);
        if a < threshold && b >= threshold && b - a >= 8. {
            edge += (threshold - a) / (b - a) - 0.5;
        }
    }
    let shift = best_end as f64 - 0.96 * h;
    if shift.abs() > 0.11 * 0.96 * h {
        return None;
    }
    let score = if strict {
        0.5 * (confidence + silhouette)
    } else {
        confidence
    };
    if gray && score < 0.81 {
        return None;
    }
    let p = ((best_end as f64 - edge) / f.span()).clamp(0., 1.);
    let mut flat = Meter::curve(
        f,
        cx + side * 0.69 * shift,
        cy + shift,
        side,
        cy + best_end as f64,
        p,
        score,
    );
    flat.inferred = gray;
    // A merged cap or bright court line can move the seed. Refit the same
    // two rails from the measured foot and its immediate neighbors before
    // accepting a flat fallback. All hypotheses use only the current frame.
    let mut fitted = refine(f, cx, cy, side, score);
    if fitted.is_none() {
        for (dx, dy) in [
            (side * 0.69 * shift, shift),
            (0., 0.),
            (side * bar * 0.22, bar * 0.30),
            (-side * bar * 0.22, -bar * 0.30),
            (side * bar * 0.18, 0.),
            (-side * bar * 0.18, 0.),
        ] {
            if dx == 0. && dy == 0. {
                continue;
            }
            if let Some(v) = refine(f, cx + dx, cy + dy, side, score) {
                if (v.progress - p).abs() < 0.10 || p < 0.12 {
                    fitted = Some(v);
                    break;
                }
            }
        }
    }
    if fitted.is_some_and(|v| v.progress < 0.12) {
        for (dx, dy) in [
            (0., 0.),
            (side * bar * 0.13, 0.),
            (-side * bar * 0.13, 0.),
            (side * bar * 0.22, bar * 0.3),
            (-side * bar * 0.22, -bar * 0.3),
        ] {
            if let Some(v) = refine(f, cx + dx, cy + dy, side, score) {
                if v.progress > 0.25
                    && fitted.is_some_and(|short| (short.foot - v.foot).abs() < bar * 0.28)
                {
                    fitted = Some(v);
                    break;
                }
            }
        }
    }
    if let Some(mut fit) = fitted {
        // Reject a detached short foot when a long continuous strip is visible.
        // Geometry and edge must independently place the foot in this frame.
        if fit.progress < 0.12 && p > 0.25 && (fit.foot - flat.foot).abs() < 0.28 * bar {
            fit.progress = p;
        }
        fit.inferred = gray;
        return Some(fit);
    }
    Some(flat)
}

// A large target window can cover the upper rail ridges. Use the outer
// tip along the known tangent to seed the fixed-scale arc. Require the
// bright interior and two neutral rails below the window in this image.
pub(super) fn deep_fit(f: &Image<'_>, x: f64, y: f64, side: f64, score: f64) -> Option<Meter> {
    let mut best = None;
    let mut confidence = 0.;
    for across in [0., -0.09, 0.09, -0.18, 0.18] {
        let cx = x + side * (0.13 + across) * f.bar();
        let cy = y + 0.07 * f.bar();
        let mut arc = Arc {
            x: cx + side * 28. * f.scale,
            y: cy + 0.96 * f.height() - 91.75 * f.scale,
            side,
            scale: f.scale,
        };
        let foot = arc
            .find_foot(f)
            .filter(|v| (arc.foot() - v).abs() < 0.22 * f.bar())
            .unwrap_or(arc.foot());
        arc.y += foot - arc.foot();
        let mut pair = 0;
        let mut lit = 0;
        for j in 1..=12 {
            let row = foot - j as f64 * 0.036 * f.span();
            let a = arc.cross(f, row, -0.35);
            let b = arc.cross(f, row, 0.35);
            if a.c() > 35
                || b.c() > 35
                || a.l().min(b.l()) < 58.
                || a.l().max(b.l()) > 140.
                || (a.l() - b.l()).abs() > 26.
            {
                continue;
            }
            pair += 1;
            if arc.strip(f, row) > 150. {
                lit += 1;
            }
        }
        if pair < 7 || lit < 3 {
            continue;
        }
        let Some(edge) = arc.leading(f) else { continue };
        let p = ((foot - edge) / f.span()).clamp(0., 1.);
        let quality = (pair + lit) as f64 - across.abs();
        if quality > confidence {
            let mut m = Meter::curve(f, cx, foot - 0.96 * f.height(), side, foot, p, score);
            m.verified = true;
            best = Some(m);
            confidence = quality;
        }
    }
    best
}
