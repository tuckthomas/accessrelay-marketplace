//! Pose-based tracking for scene review. This output never drives release timing.
use super::*;
use crate::live_v3 as v3;
use crate::signal::{person, person_json};
use capture::*;
type Color = [f64; 3];
fn delta(a: Color, b: Color) -> f64 {
    (a[0] - b[0]).hypot(a[1] - b[1]).hypot(a[2] - b[2])
}
fn lerp(a: f64, b: f64, t: f64) -> f64 {
    a + (b - a) * t
}
fn median(mut a: Vec<f64>) -> f64 {
    a.sort_unstable_by(f64::total_cmp);
    a[a.len() / 2]
}
fn color(samples: &[[i32; 3]]) -> Color {
    let mut channels = [0.; 3];
    for k in 0..3 {
        channels[k] = median(samples.iter().map(|v| v[k] as f64).collect())
    }
    let [r, g, b] = channels;
    let y = 0.299 * r + 0.587 * g + 0.114 * b;
    [0.7 * y, 0.564 * (b - y), 0.713 * (r - y)]
}
fn joint(p: &v3::Joint) -> Point {
    (p.x, p.y)
}
fn valid(p: &v3::Joint) -> bool {
    (0.38..=1.).contains(&p.confidence) && v3::unit(p.x) && v3::unit(p.y)
}
fn pair(v: &[v3::Joint; 17], j: usize) -> Option<Point> {
    let (a, b) = (&v[j], &v[j + 1]);
    if !valid(a) || !valid(b) {
        return None;
    }
    let (p, q) = (joint(a), joint(b));
    Some(((p.0 + q.0) * 0.5, (p.1 + q.1) * 0.5))
}
fn jersey(k: &[v3::Joint; 17], region: Rect, frame: &Frame<'_>) -> Option<Color> {
    let (a, b, c, d) = (joint(&k[5]), joint(&k[6]), joint(&k[11]), joint(&k[12]));
    if (c.1 + d.1 - a.1 - b.1) * 0.5 * (frame.height as f64) / region.h < 6.
        || (a.0 - b.0).abs().max((c.0 - d.0).abs()) * (frame.width as f64) / region.w < 3.
    {
        return None;
    }
    let mut pixels = [[0; 3]; 25];
    for (j, pixel) in pixels.iter_mut().enumerate() {
        let u = 0.25 + (j % 5) as f64 * 0.125;
        let v = 0.15 + (j / 5) as f64 * 0.15;
        let x = lerp(lerp(a.0, b.0, u), lerp(c.0, d.0, u), v);
        let y = lerp(lerp(a.1, b.1, u), lerp(c.1, d.1, u), v);
        *pixel = tracker::sample(frame, (x - region.x) / region.w, (y - region.y) / region.h);
    }
    Some(color(&pixels))
}
#[derive(Default, Clone)]
struct Track {
    id: u64,
    pose: v3::Person,
    index: usize,
    body: Rect,
    x: f64,
    y: f64,
    vx: f64,
    vy: f64,
    born: i64,
    seen: i64,
    hits: u64,
    shirt: Color,
    colors: u32,
    team: i32,
    off: i32,
    on_court: bool,
    moved: bool,
    dx: f64,
    dy: f64,
    gap: Option<f64>,
    closing: Option<f64>,
    at: i64,
    reachable: bool,
}
impl Track {
    fn outside(&self) -> bool {
        self.off >= if self.on_court { 14 } else { 2 }
    }
    fn role(&self) -> i64 {
        if self.outside() {
            4
        } else if self.team >= 5 {
            2
        } else if self.team <= -5 {
            3
        } else {
            0
        }
    }
    fn fit(&self, mark: Point, aspect: f64) -> Option<f64> {
        let k = &self.pose.keypoints;
        let hip = pair(k, 11)?;
        let foot = pair(k, 15).map_or(self.body.bottom(), |v| v.1);
        let dx = (hip.0 - mark.0) * aspect / self.body.h;
        let dy = (foot - mark.1) / self.body.h + 0.21;
        (dx.abs() <= 0.65 && dy.abs() <= 0.5).then_some(dx.hypot(dy))
    }
    fn measure(&mut self, subject: &Track, now: i64, aspect: f64, hz: f64) -> bool {
        let (a, b) = (&self.pose.keypoints, &subject.pose.keypoints);
        let h = subject.body.h;
        let gap = pair(a, 5)
            .zip(pair(b, 5))
            .filter(|_| (0.55..=1.6).contains(&(self.body.h / h)));
        let Some((source, target)) = gap else {
            self.gap = None;
            self.closing = None;
            self.reachable = false;
            return false;
        };
        let x = (source.0 - target.0) * aspect / h;
        let y = (source.1 - target.1) / h;
        let dist = x.hypot(1.6 * y);
        let dt = (now - self.at) as f64 / hz;
        if let Some(previous) = self.gap.filter(|_| (0.008..0.35).contains(&dt)) {
            let speed = (previous - dist) / dt;
            self.closing = Some(
                self.closing
                    .map_or(speed, |old| lerp(old, speed, 1. - (-dt / 0.1).exp())),
            );
        }
        self.gap = Some(dist);
        self.at = now;
        self.reachable = dist - self.closing.unwrap_or(0.).clamp(0., 4.) * 0.6
            <= if self.reachable { 1.4 } else { 1. };
        let near = x.hypot(y);
        self.pose.confidence >= 0.55
            && near < 0.75
            && (near < 0.47
                || [9, 10].into_iter().any(|j| {
                    valid(&a[j])
                        && joint(&a[j]).1 < target.1 + 0.12 * h
                        && (joint(&a[j]).0 - target.0).abs() * aspect < 0.4 * h
                }))
    }
}
struct Ground {
    appearance: Color,
    walked: f64,
    stood: f64,
}
pub struct Scene {
    boundary: Option<(court::Boundary, i64)>,
    street: bool,
    tracks: Vec<Track>,
    found: Vec<(usize, Rect, f64, f64, Option<Color>)>,
    pairs: Vec<(f64, usize, usize)>,
    moved: Vec<(usize, f64, f64, f64)>,
    ground: Vec<Ground>,
    next: u64,
    subject: Option<u64>,
    rival: u64,
    votes: i32,
    hz: f64,
    last: i64,
}
impl Scene {
    pub fn new(init: &Value) -> Res<Self> {
        Ok(Self {
            tracks: Vec::with_capacity(v3::MAX_TRACKS),
            found: Vec::with_capacity(v3::MAX_PEOPLE),
            pairs: Vec::with_capacity(v3::MAX_PEOPLE * 8),
            moved: Vec::with_capacity(v3::MAX_PEOPLE),
            boundary: None,
            street: false,
            ground: Vec::with_capacity(24),
            next: 1,
            subject: None,
            rival: 0,
            votes: 0,
            hz: init["ticksPerSecond"]
                .as_f64()
                .unwrap_or(10_000_000.)
                .max(1.),
            last: 0,
        })
    }
    fn reset(&mut self) {
        self.tracks.clear();
        self.street = false;
        self.boundary = None;
        self.ground.clear();
        self.subject = None;
        self.last = 0;
        self.votes = 0
    }
    fn follow(
        &mut self,
        people: &[v3::Person],
        marker: Option<Point>,
        now: i64,
        aspect: f64,
        region: Rect,
        image: Option<&Frame<'_>>,
    ) {
        let found = &mut self.found;
        found.clear();
        for (index, person) in people.iter().enumerate() {
            let k = &person.keypoints;
            let r = Rect::from(person.bounds);
            if r.h <= 0. {
                continue;
            }
            let marked = marker.is_some_and(|mark| {
                (r.cx() - mark.0).abs() < 0.025 && (r.bottom() - mark.1 + 0.025).abs() < 0.035
            });
            let court = self
                .boundary
                .filter(|(_, when)| (now - *when) as f64 <= 0.25 * self.hz);
            if !marked && !court.map_or(!self.street, |(projection, _)| projection.contains(r, k)) {
                continue;
            }
            let (x, y, shirt) = match pair(k, 5).zip(pair(k, 11)) {
                Some((a, b)) => (
                    (a.0 + b.0) * 0.5,
                    (a.1 + b.1) * 0.5,
                    image.and_then(|im| jersey(k, region, im)),
                ),
                _ => (r.cx(), r.y + r.h * 0.36, None),
            };
            found.push((index, r, x * aspect, y, shirt));
        }
        let pairs = &mut self.pairs;
        pairs.clear();
        for (idx, tr) in self.tracks.iter().enumerate() {
            let dt = (now - tr.seen) as f64 / self.hz;
            for (j, &(_, body, x, y, shirt)) in found.iter().enumerate() {
                let ratio = body.h / tr.body.h;
                let d = (x - tr.x - tr.vx * dt.min(0.25)).hypot(y - tr.y - tr.vy * dt.min(0.25))
                    / tr.body.h;
                if !(0.55..=1.8).contains(&ratio) || d > 1.1f64.min(0.4 + 1.5 * dt) {
                    continue;
                }
                let difference = shirt
                    .filter(|_| tr.colors >= 3)
                    .map_or(0., |c| 0.5 * (delta(c, tr.shirt) / 60.).min(1.));
                pairs.push((d + 0.5 * ratio.ln().abs() + difference, idx, j))
            }
        }
        pairs.sort_by(|a, b| a.0.total_cmp(&b.0));
        let mut assigned = [None; v3::MAX_PEOPLE];
        let mut used = [false; v3::MAX_TRACKS];
        for &(_, idx, j) in pairs.iter() {
            if !used[idx] && assigned[j].is_none() {
                used[idx] = true;
                assigned[j] = Some(idx)
            }
        }
        let moved = &mut self.moved;
        moved.clear();
        for (j, (index, r, x, y, shirt)) in found.iter().copied().enumerate() {
            if assigned[j].is_none() && self.tracks.len() >= v3::MAX_TRACKS {
                continue;
            }
            let idx = assigned[j].unwrap_or_else(|| {
                self.tracks.push(Track {
                    id: self.next,
                    born: now,
                    seen: now,
                    ..Default::default()
                });
                self.next += 1;
                self.tracks.len() - 1
            });
            let tr = &mut self.tracks[idx];
            let dt = (now - tr.seen) as f64 / self.hz;
            if (0.008..0.35).contains(&dt) {
                let weight = if tr.hits < 2 { 1. } else { 0.5 };
                tr.vx = lerp(tr.vx, (x - tr.x) / dt, weight);
                tr.vy = lerp(tr.vy, (y - tr.y) / dt, weight);
                moved.push((idx, x - tr.x, y - tr.y, dt))
            } else {
                tr.vx = 0.;
                tr.vy = 0.
            }
            tr.seen = now;
            tr.pose = people[index];
            tr.body = r;
            tr.index = index;
            tr.x = x;
            tr.y = y;
            tr.hits += 1;
            if let Some(color) = shirt {
                let weight = if tr.colors == 0 { 1. } else { 0.25 };
                for (value, current) in tr.shirt.iter_mut().zip(color) {
                    *value = lerp(*value, current, weight)
                }
                tr.colors += 1;
            }
        }
        if moved.len() >= 6 {
            let x = median(moved.iter().map(|m| m.1 / m.3).collect());
            let y = median(moved.iter().map(|m| m.2 / m.3).collect());
            for &(index, dx, dy, dt) in moved.iter() {
                let tr = &mut self.tracks[index];
                let decay = (-dt / 2.).exp();
                tr.dx = tr.dx * decay + dx - x * dt;
                tr.dy = tr.dy * decay + dy - y * dt;
                tr.moved |= tr.dx.hypot(tr.dy) > 0.6 * tr.body.h;
            }
        }
        self.tracks.retain(|tr| {
            (now - tr.seen) as f64 / self.hz
                <= if region.w > 0.99
                    || ((region.x..=region.right()).contains(&(tr.x / aspect))
                        && (region.y..=region.bottom()).contains(&tr.y))
                {
                    0.6
                } else {
                    1.2
                }
        });
        if !self.tracks.iter().any(|tr| Some(tr.id) == self.subject) {
            self.subject = None
        }
    }
    fn find_subject(&mut self, now: i64, mark: Point, aspect: f64) {
        let mut ranked = self
            .tracks
            .iter()
            .filter(|t| t.seen == now)
            .filter_map(|t| Some((t.fit(mark, aspect)?, t.id)))
            .collect::<Vec<_>>();
        ranked.sort_by(|a, b| a.0.total_cmp(&b.0));
        let keep = self.tracks.iter().any(|t| {
            Some(t.id) == self.subject && (t.seen != now || ranked.iter().any(|v| v.1 == t.id))
        });
        let old = self.subject;
        if let Some(&(best, id)) = ranked.first()
            && ranked.get(1).is_none_or(|x| x.0 - best >= 0.17)
        {
            self.votes = if Some(id) == old {
                0
            } else if id == self.rival {
                self.votes + 1
            } else {
                1
            };
            self.rival = id;
            if !keep || self.votes >= 4 {
                self.subject = Some(id)
            }
        } else if !keep {
            self.subject = None
        }
        if self.subject != old {
            self.votes = 0;
            for t in &mut self.tracks {
                t.gap = None;
                t.closing = None;
                t.team = 0;
                t.reachable = false
            }
        }
    }
    fn name_teams(&mut self, subject: &Track) {
        if subject.colors < 4 {
            return;
        }
        let candidates = self
            .tracks
            .iter()
            .filter(|t| t.id != subject.id && !t.outside() && t.on_court && t.colors >= 4)
            .map(|t| t.shirt)
            .collect::<Vec<_>>();
        let other = candidates
            .iter()
            .filter(|&&color| delta(color, subject.shirt) >= 22.)
            .collect::<Vec<_>>();
        let rivals = if other.len() >= 3 && other.len() + 2 <= candidates.len() {
            let center = std::array::from_fn(|k| median(other.iter().map(|c| c[k]).collect()));
            let count = other.iter().filter(|&&&c| delta(c, center) < 30.).count();
            (count >= 3 && count + 1 >= other.len() && delta(center, subject.shirt) > 45.)
                .then_some(center)
        } else {
            None
        };
        for t in &mut self.tracks {
            if t.id == subject.id || t.outside() || !t.on_court || t.colors < 4 {
                continue;
            }
            let vote = match rivals {
                Some(_) if delta(t.shirt, subject.shirt) < 22. => 1,
                Some(r) if delta(t.shirt, r) < 30. => -1,
                _ => -t.team.signum(),
            };
            t.team = (t.team + vote).clamp(-8, 8)
        }
    }
    fn floor(&mut self, now: i64, region: Rect, aspect: f64, image: &Frame<'_>) -> &'static str {
        let mut status = "notChecked";
        if region.w > 0.99 {
            status = "noAnchor";
            let anchor = self
                .tracks
                .iter()
                .filter(|t| t.seen == now && !t.outside())
                .max_by_key(|t| (Some(t.id) == self.subject, (t.body.h * 1e4) as i32));
            if let Some(subject) = anchor {
                let (court, _) = tracker::court(image, subject.body);
                status = if court.len() < 3 { "notFound" } else { "found" };
                if court.len() >= 3 {
                    let edge = |x: f64| {
                        court
                            .iter()
                            .zip(court.iter().cycle().skip(1))
                            .filter(|(a, b)| x >= a.0.min(b.0) && x <= a.0.max(b.0))
                            .map(|(a, b)| {
                                if (a.0 - b.0).abs() < 1e-9 {
                                    a.1.min(b.1)
                                } else {
                                    lerp(a.1, b.1, (x - a.0) / (b.0 - a.0))
                                }
                            })
                            .min_by(f64::total_cmp)
                    };
                    let (left, right) = court
                        .iter()
                        .fold((1f64, 0f64), |(l, r), v| (l.min(v.0), r.max(v.0)));
                    let heights = (0..5)
                        .filter_map(|j| edge(left + (right - left) * (0.2 + 0.15 * j as f64)))
                        .collect::<Vec<_>>();
                    let (lo, hi) = heights
                        .iter()
                        .fold((1f64, 0f64), |(l, r), &v| (l.min(v), r.max(v)));
                    if right - left <= 0.5 || hi - lo >= 0.05 || heights.len() < 5 {
                        status = "uneven"
                    } else if self.tracks.iter().any(|t| {
                        (t.moved || t.id == subject.id)
                            && edge(t.body.cx())
                                .is_some_and(|y| y - t.body.bottom() > 0.01 + 0.2 * t.body.h)
                    }) {
                        status = "rejected"
                    } else {
                        for tr in &mut self.tracks {
                            if (now - tr.seen) as f64 / self.hz > 0.12
                                || pair(&tr.pose.keypoints, 15).is_some()
                            {
                                continue;
                            }
                            if let Some(top) = edge(tr.body.cx()) {
                                if top - tr.body.bottom() > 0.01 + 0.2 * tr.body.h {
                                    tr.off += 1
                                } else if top <= tr.body.bottom() + 0.01 {
                                    tr.off = 0;
                                    tr.on_court = true
                                }
                            }
                        }
                    }
                }
            }
        }
        for t in &mut self.tracks {
            if t.seen != now {
                continue;
            }
            let Some((x, _)) = pair(&t.pose.keypoints, 15) else {
                continue;
            };
            let y = t.pose.keypoints[15].y.max(t.pose.keypoints[16].y);
            let mut pixels = [[0; 3]; 9];
            let mut ok = true;
            for (j, px) in pixels.iter_mut().enumerate() {
                let xx =
                    (x + ((j % 3) as f64 - 1.) * 0.12 * t.body.h / aspect - region.x) / region.w;
                let yy = (y + (0.07 + (j / 3) as f64 * 0.025) * t.body.h - region.y) / region.h;
                if !(0.0..1.).contains(&xx) || !(0.0..1.).contains(&yy) {
                    ok = false;
                    break;
                }
                *px = tracker::sample(image, xx, yy);
            }
            if !ok {
                continue;
            }
            let appearance = color(&pixels);
            let idx = self
                .ground
                .iter()
                .enumerate()
                .map(|(n, v)| (n, delta(v.appearance, appearance)))
                .filter(|v| v.1 <= 16.)
                .min_by(|a, b| a.1.total_cmp(&b.1))
                .map(|p| p.0)
                .unwrap_or_else(|| {
                    if self.ground.len() >= 24 {
                        let pos = self
                            .ground
                            .iter()
                            .enumerate()
                            .min_by(|a, b| {
                                (a.1.walked + a.1.stood).total_cmp(&(b.1.walked + b.1.stood))
                            })
                            .unwrap()
                            .0;
                        self.ground.swap_remove(pos);
                    }
                    self.ground.push(Ground {
                        appearance,
                        walked: 0.,
                        stood: 0.,
                    });
                    self.ground.len() - 1
                });
            let g = &mut self.ground[idx];
            if Some(t.id) == self.subject || t.moved {
                g.walked += 1.
            } else if (now - t.born) as f64 > self.hz && t.dx.hypot(t.dy) < 0.3 * t.body.h {
                g.stood += 1.
            }
            if g.walked + g.stood > 400. {
                g.walked /= 2.;
                g.stood /= 2.
            }
            if t.moved || Some(t.id) == self.subject {
                t.off = 0
            } else if g.walked * 4. > g.stood {
                t.off = (t.off - 1).max(0)
            } else if g.stood >= 10. {
                t.off = (t.off + 1).min(20)
            }
            t.on_court |= t.moved || !t.outside() && g.walked >= 10. && g.walked * 4. > g.stood;
        }
        status
    }
    pub fn call(&mut self, op: &str, p: &Value, frame: Option<&Frame<'_>>) -> Res<Value> {
        match op {
            "reset" => {
                self.reset();
                return Ok(Value::Null);
            }
            "analyze" => {}
            _ => return Err("Invalid scene operation.".into()),
        }
        let now = i(&p["sample"]["captureTicks"]);
        if now <= self.last || i(&p["sourceWidth"]) <= 0 || i(&p["sourceHeight"]) <= 0 {
            return Ok(Value::Null);
        }
        let raw = p["sample"]["people"]
            .as_array()
            .map(Vec::as_slice)
            .unwrap_or_default();
        if raw.len() > v3::MAX_PEOPLE {
            return Err("Too many poses.".into());
        }
        let people: Vec<_> = raw.iter().map(|p| person(p).unwrap_or_default()).collect();
        let aspect = f(&p["sourceWidth"]) / f(&p["sourceHeight"]);
        let region = if valid_rect(&p["region"]) {
            Rect::read(&p["region"])
        } else {
            FULL
        };
        let subject = p["subject"].is_object().then(|| point(&p["subject"]));
        let mut results = vec![];
        let a=self.analyze(now,&people,aspect,region,subject,frame,|t|{
            results.push(json!({"id":t.id,"poseIndex":t.index,"priorPose":(t.flags&2!=0).then(||person_json(&t.prior)),
                "role":t.role,"relevant":t.flags&1!=0,"separation":(t.flags&4!=0).then_some(t.separation),
                "closingSpeed":(t.flags&8!=0).then_some(t.closing)}));
            Ok(())
        }).map_err(|_|"Invalid scene result.")?;
        Ok(
            json!({"captureTicks":now,"people":results,"assessment":{"court":a.category.read().unwrap_or_default(),"offCourt":a.excluded,
            "outOfReach":a.distant,"subjectId":self.subject,"proposedContest":a.filtered!=0,"unfilteredContest":a.observed!=0}}),
        )
    }
    pub(crate) fn live(
        &mut self,
        v: &v3::View<'_>,
        frame: &Frame<'_>,
        out: &mut v3::Reply,
        tracks: &mut [v3::Tracked],
    ) -> Result<(), i32> {
        let r = v.request;
        if r.op == v3::RESET {
            self.reset();
            return Ok(());
        }
        let subject =
            (r.context.flags & v3::HAS_SUBJECT != 0).then_some((r.subject.x, r.subject.y));
        let mut len = 0;
        out.scene = self.analyze(
            r.pose_capture,
            v.people,
            r.source_width as f64 / r.source_height as f64,
            r.region.into(),
            subject,
            Some(frame),
            |t| {
                *tracks.get_mut(len).ok_or(v3::CAPACITY)? = t;
                len += 1;
                Ok(())
            },
        )?;
        out.flags = v3::ACQUIRED;
        out.count = len as u32;
        Ok(())
    }
    #[allow(clippy::too_many_arguments)]
    fn analyze(
        &mut self,
        now: i64,
        people: &[v3::Person],
        aspect: f64,
        region: Rect,
        subject: Option<Point>,
        frame: Option<&Frame<'_>>,
        mut emit: impl FnMut(v3::Tracked) -> Result<(), i32>,
    ) -> Result<v3::Assessment, i32> {
        if now <= self.last {
            return Err(v3::STALE);
        }
        if self.last > 0 && (now - self.last) as f64 > self.hz * 1.2 {
            self.reset();
        }
        self.last = now;
        let image = frame.filter(|im| {
            im.width > 0
                && im.height > 0
                && im.stride >= im.width * 4
                && im.pixels.len() >= im.height * im.stride
        });
        if region.w >= 0.99
            && region.h >= 0.99
            && let Some(frame) = image
        {
            self.street = court::Boundary::scoreboard(frame);
            if let Some(boundary) = court::Boundary::measure(frame, aspect) {
                self.boundary = Some((boundary, now))
            }
        }
        self.follow(people, subject, now, aspect, region, image);
        if let Some(mark) = subject {
            self.find_subject(now, mark, aspect)
        }
        let court = image.map_or("notChecked", |im| self.floor(now, region, aspect, im));
        let subject = self
            .tracks
            .iter()
            .find(|t| Some(t.id) == self.subject)
            .cloned();
        if let Some(sub) = subject.as_ref() {
            self.name_teams(sub)
        }
        let (mut contest, mut raw, mut off, mut far) = (false, false, 0, 0);
        for t in &mut self.tracks {
            if (now - t.seen) as f64 > 0.2 * self.hz || (self.street && t.seen != now) {
                continue;
            }
            let main = Some(t.id) == self.subject;
            let role = if main { 1 } else { t.role() };
            if !main
                && t.seen == now
                && let Some(sub) = subject.as_ref().filter(|u| u.seen == now)
            {
                let crowds = t.measure(sub, now, aspect, self.hz);
                raw |= crowds;
                contest |= crowds && role != 2 && role != 4;
            }
            let confirmed = main || t.hits >= 2;
            let relevant =
                confirmed && role != 4 && (self.subject.is_none() || main || t.reachable);
            if role == 4 {
                off += 1
            } else if confirmed && !relevant {
                far += 1
            }
            let round = |x: f64| (x * 1000.).round_ties_even() / 1000.;
            emit(v3::Tracked {
                id: t.id as i64,
                index: t.index as i32,
                role: role as i32,
                flags: u32::from(relevant)
                    | (u32::from(t.seen != now) << 1)
                    | (u32::from(t.gap.is_some()) << 2)
                    | (u32::from(t.closing.is_some()) << 3),
                reserved: 0,
                prior: if t.seen != now {
                    t.pose
                } else {
                    Default::default()
                },
                separation: t.gap.map(round).unwrap_or_default(),
                closing: t.closing.map(round).unwrap_or_default(),
            })?;
        }
        let mut result = v3::Assessment {
            subject_id: self.subject.unwrap_or_default() as i64,
            excluded: off,
            distant: far,
            filtered: contest as u32,
            observed: raw as u32,
            ..Default::default()
        };
        result.category.put(court)?;
        Ok(result)
    }
}
