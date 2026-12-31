//! Nameplate, wrist and ball contact evidence. Reused detections may carry
//! position but must never count as another contact.
use super::clock::rgb;
use accessrelay_engine_policy::prelude::*;
use nba2k27_policy::{Image, ball, distance, drives, foot, point};
pub fn rebounds(img: Image<'_>) -> Option<u128> {
    let (mut ink, mut panel) = (0, 0);
    for x in (2305..2338).step_by(2) {
        for y in (93..107).step_by(2) {
            ink += i32::from(rgb(img, x, y)[1] >= 102);
        }
        panel += i32::from(rgb(img, x, 114)[1] < 85);
    }
    if !(30..=100).contains(&ink) || panel < 14 {
        return None;
    }
    let mut glyph = 0u128;
    for j in 0..8 {
        for i in 0..16 {
            let [r, g, _] = rgb(img, 2306 + i * 2, 62 + j * 3);
            if g >= 125 && r >= 110 {
                glyph |= 1 << (j * 16 + i);
            }
        }
    }
    (8..=92).contains(&glyph.count_ones()).then_some(glyph)
}
#[derive(Default, Clone, Copy)]
pub struct Names {
    pub own: bool,
    pub other: bool,
    pub overlap: bool,
    pub handler: Option<Point>,
}
pub fn badges(stars: &[(usize, usize, usize)], img: Image<'_>, marker: Option<Point>) -> Names {
    let (w, h) = (img.w as f64, img.h as f64);
    let mut mine = None;
    let mut other = None;
    let mut overlap = false;
    for &(x, y, r) in stars {
        let aligned = marker.is_some_and(|m| {
            let (dx, dy) = (x as f64 / w - m.x, y as f64 / h - m.y);
            dx > -0.087 && dx < 0.035 && dy > 0.006 && dy < 0.098
        });
        if aligned && mine.is_none() {
            mine = Some((x, y));
        } else {
            if other.is_none() {
                other = Some((x, y, r));
            }
            overlap |= aligned;
        }
    }
    if let (Some((x, y)), Some((u, v, _))) = (mine, other) {
        overlap |= x.abs_diff(u) + y.abs_diff(v) <= 3 * (img.h / 88).max(3);
    }
    let handler = other
        .filter(|_| marker.is_some() || stars.len() != 1)
        .map(|(x, y, r)| point((x + 6 * r) as f64 / w, (y as f64 - 5. * r as f64) / h));
    Names {
        own: mine.is_some(),
        other: other.is_some(),
        overlap,
        handler,
    }
}
pub fn hold(img: Image<'_>) -> bool {
    const PATTERN: [u64; 4] = [
        0x0002003c50788811,
        0xdce239c85748e9d3,
        0x5322064857489a51,
        0xd0ee39c85d78e9d1,
    ];
    for x in 1760 * img.w / 2560..=2290 * img.w / 2560 {
        let mut cost = 0;
        for j in (0..4).rev() {
            let mut bits = 0u64;
            for i in 0..64 {
                let [r, g, b] = img.rgb(x + i * 3 * img.w / 2560, (143 + 4 * j) * img.h / 1440);
                let low = r.min(g).min(b);
                if low > 141 && r.max(g).max(b) - low < 32 {
                    bits |= 1 << i;
                }
            }
            let err = (bits ^ PATTERN[j]).count_ones();
            cost += err;
            if err > 12 || cost > 32 {
                break;
            }
            if j == 0 {
                return true;
            }
        }
    }
    false
}
#[derive(Default, Clone, Copy)]
pub struct Read {
    pub center: Option<Point>,
    pub near: bool,
    pub at_handler: bool,
    pub incoming: bool,
    pub contested: bool,
    pub player_contact: bool,
    pub handler_contact: bool,
}
#[derive(Default)]
pub struct Track {
    center: Option<Point>,
    velocity: Point,
    seen: f64,
    last_distance: f64,
    handler: Option<(Point, f64)>,
    sequence: Option<i64>,
    last: Read,
}
#[derive(Default, Copy, Clone)]
struct Candidate {
    p: Point,
    score: i32,
}
fn red([r, g, b]: [i32; 3]) -> bool {
    g < 110 && (37..=149).contains(&(r - g)) && r - b > 29 && b - g > -59 && b - g < 39
}
fn blue([r, g, b]: [i32; 3]) -> bool {
    b > 36 && b < 145 && b > g + 9 && b > r + 11
}
fn search(img: Image<'_>, at: Point, height: f64, prior: Option<Point>) -> Candidate {
    let (w, h) = (img.w as f64, img.h as f64);
    let r = ((height * h * 0.052).round() as i32).max(3);
    let step = (r / 3).max(1) as usize;
    let (x, y) = ((at.x * w) as i32, (at.y * h) as i32);
    let mut best = Candidate::default();
    for cy in ((2 * r).max(y - 16 * r)..(h as i32 - 2 * r).min(y - 2 * r)).step_by(step) {
        for cx in ((2 * r).max(x - 9 * r)..(w as i32 - 2 * r).min(x + 9 * r)).step_by(step) {
            let sample = |i: i32, j: i32| img.rgb((cx + i) as usize, (cy + j) as usize);
            let px = sample(0, 0);
            let warm = red(px);
            if !warm && !blue(px) {
                continue;
            }
            let (mut fill, mut color, mut shadow, mut highlights, mut edge) = (0, 0, 0, 0, 0);
            for j in -2..=2 {
                for i in -2..=2 {
                    if i * i + j * j > 5 {
                        continue;
                    }
                    let px = sample(i * r / 3, j * r / 3);
                    let [a, g, b] = px;
                    if warm {
                        if !red(px) {
                            continue;
                        }
                        fill += 1;
                        color += i32::from(a > 169 && g >= 45 && b >= g - 14);
                        shadow += i32::from(a < 147 && g > 18 && g < 71);
                        highlights += i32::from(g >= b + 12 && a >= g + 55);
                    } else {
                        if blue(px) {
                            color += 1;
                            highlights += i32::from(b >= 71 && b - g >= 16 && g < 97 && a < 89);
                        }
                        fill += i32::from(b < 148 && g < 87 && a < 87);
                        shadow += i32::from(b < 95 && g < 56 && a < 56);
                    }
                }
            }
            if color < 3 || fill < 13 || shadow < 5 || highlights < 2 {
                continue;
            }
            for j in -1..=1 {
                for i in -1..=1 {
                    if i == 0 && j == 0 {
                        continue;
                    }
                    let d = if i * j == 0 { r * 3 / 2 } else { r };
                    let px = sample(i * d, j * d);
                    edge += i32::from(if warm {
                        !red(px) && px[1] >= 105
                    } else {
                        px[1] >= 90 || px[0] >= 95
                    });
                }
            }
            if edge < 5 {
                continue;
            }
            let p = point(cx as f64 / w, cy as f64 / h);
            let mut score = fill + color.min(10) + 3 * edge;
            if prior.is_some_and(|a| distance(a, p, img.aspect()) < height * 0.32) {
                score += 9;
            }
            if score > best.score {
                best = Candidate { p, score };
            }
        }
    }
    best
}
impl Track {
    pub fn observe(
        &mut self,
        q: &Input,
        v: &View<'_>,
        player: Option<(Point, f64)>,
        names: Names,
        wrist: bool,
    ) -> Read {
        let detected = drives(q);
        if detected && self.sequence == Some(q.frame.object_sequence) {
            return Read {
                player_contact: false,
                handler_contact: false,
                ..self.last
            };
        }
        self.sequence = detected.then_some(q.frame.object_sequence);
        let now = (if detected {
            q.frame.object_capture
        } else {
            q.frame.capture
        }) as f64
            / q.frequency as f64;
        let img = Image::new(v);
        let aspect = img.aspect();
        let dt = now - self.seen;
        if dt <= 0. || dt > 0.4 {
            self.center = None;
            self.velocity = Point::default();
            self.last_distance = f64::INFINITY;
        }
        let predicted = self
            .center
            .map(|c| point(c.x + self.velocity.x * dt, c.y + self.velocity.y * dt));
        let ball = if detected {
            ball::center(v.objects, predicted, aspect)
        } else {
            None
        };
        let find = |at: Point, size: f64| {
            if !detected {
                return search(img, at, size, predicted);
            }
            ball.filter(|b| {
                (b.x - at.x).abs() * aspect <= 0.47 * size
                    && at.y - b.y >= 0.1 * size
                    && at.y - b.y <= 0.83 * size
            })
            .map_or_else(Candidate::default, |p| Candidate { p, score: 100 })
        };
        let own = player.map(|(at, h)| find(at, h)).unwrap_or_default();
        let mut away = names
            .handler
            .map(|p| find(p, (0.31 * p.y).clamp(0.09, 0.32)))
            .unwrap_or_default();
        let mut best = if own.score >= away.score { own } else { away };
        if detected {
            best = ball.map_or_else(Candidate::default, |p| Candidate { p, score: 100 });
        } else if let Some(p) =
            predicted.filter(|p| p.x > 0.02 && p.x < 0.98 && p.y > 0.12 && p.y < 0.88)
        {
            let h = (0.30 * (p.y + 0.1)).clamp(0.095, 0.32);
            let flight = find(point(p.x, p.y + 0.43 * h), h);
            if flight.score > best.score {
                best = flight;
            }
        }
        for person in v.people {
            let h = person.bounds.height;
            let at = foot(person);
            if !(0.07..=0.45).contains(&h)
                || person.confidence < 0.35
                || player.is_some_and(|(p, h)| distance(p, at, aspect) < 0.16 * h)
            {
                continue;
            }
            let b = find(at, h);
            if b.score > best.score {
                best = b;
            }
            if b.score > away.score
                && names
                    .handler
                    .is_some_and(|p| distance(p, at, aspect) < 0.53 * h)
            {
                away = b;
            }
        }
        if own.score > 0 && away.score == 0 {
            best = own;
        } else if away.score > 0 && own.score == 0 {
            best = away;
        }
        let contested = names.overlap
            || player
                .zip(names.handler)
                .is_some_and(|((p, h), b)| distance(p, b, aspect) < 0.59 * h);
        let maintained = self.handler.zip(names.handler).is_some_and(|((p, t), b)| {
            (0.0..=0.42).contains(&(now - t)) && distance(p, b, aspect) < 0.11
        });
        if best.score == 0 {
            let at_handler = maintained
                && !contested
                && !wrist
                && (!detected
                    || names.handler.zip(predicted).is_some_and(|(p, b)| {
                        distance(p, b, aspect) < (p.y * 0.32).clamp(0.1, 0.35)
                    }));
            if wrist || contested {
                self.handler = None;
            }
            self.last = Read {
                near: wrist,
                at_handler,
                contested,
                player_contact: wrist && !contested,
                ..Default::default()
            };
            return self.last;
        }
        let p = best.p;
        let dist = player.map_or(f64::INFINITY, |(a, h)| {
            distance(p, point(a.x, p.y.clamp(a.y - 0.76 * h, a.y)), aspect) / h
        });
        let incoming = own.score == 0
            && !wrist
            && dist < 1.1
            && dt > 0.
            && dt <= 0.35
            && self.last_distance.is_finite()
            && self.last_distance > 0.48
            && self
                .center
                .is_some_and(|c| distance(c, p, aspect) < 2.7 * dt)
            && self.last_distance - dist > (dt * 0.65).max(0.10);
        let near = wrist || own.score > 0 || dist < 0.40;
        let handler_contact = away.score > 0
            && names
                .handler
                .is_some_and(|a| distance(a, away.p, aspect) < (a.y * 0.32).clamp(0.1, 0.35));
        let free = !contested && !near && !incoming;
        if !free {
            self.handler = None;
        } else if handler_contact {
            self.handler = names.handler.map(|a| (a, now));
        }
        if let Some(c) = self.center.filter(|_| dt > 0. && dt <= 0.35) {
            self.velocity = point(
                ((p.x - c.x) / dt).clamp(-1., 1.),
                ((p.y - c.y) / dt).clamp(-1., 1.),
            );
        }
        self.center = Some(p);
        self.seen = now;
        self.last_distance = dist;
        self.last = Read {
            center: Some(p),
            near,
            at_handler: free && (handler_contact || maintained),
            incoming,
            contested,
            player_contact: !contested && !handler_contact && (wrist || own.score > 0),
            handler_contact,
        };
        self.last
    }
}
