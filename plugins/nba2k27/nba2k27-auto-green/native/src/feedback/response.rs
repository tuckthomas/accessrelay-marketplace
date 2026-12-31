use super::*;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::path::{Path, PathBuf};

#[derive(Serialize, Deserialize, Clone)]
#[serde(rename_all = "PascalCase")]
struct Point {
    correction: f64,
    anchor_ms: Option<f64>,
    error: Option<f64>,
    noise: f64,
    near_top: Option<f64>,
    success: bool,
    miss: bool,
    epoch: i32,
    settled: Option<bool>,
    travel: Option<f64>,
    travel_noise: Option<f64>,
}
fn identity(profile: &Value, action: &str, layout: &str, width: u64, height: u64) -> String {
    let id = s(profile, "id").replace('-', "").to_ascii_lowercase();
    let fingerprint = s(profile, "configurationFingerprint");
    format!("{id}|{fingerprint}|{action}|{layout}|0|{width}x{height}")
}
fn path(profile: &Value, directory: &str, key: &str) -> Option<PathBuf> {
    let id = s(profile, "id").replace('-', "").to_ascii_lowercase();
    if directory.is_empty() || id.len() != 32 || !id.bytes().all(|ch| ch.is_ascii_hexdigit()) {
        return None;
    }
    let hash = Sha256::digest(key.as_bytes());
    Some(
        Path::new(directory)
            .join("MeterTiming")
            .join(format!("{id}.response-v1.{hash:x}.json")),
    )
}
fn load(path: &Path) -> Option<Vec<Point>> {
    let size = path.metadata().ok()?.len();
    if !(1..=65536).contains(&size) {
        return None;
    }
    let points: Vec<Point> = serde_json::from_slice(&std::fs::read(path).ok()?).ok()?;
    if !(1..=48).contains(&points.len())
        || points.iter().any(|p| {
            p.correction.abs() * 10000.0 >= i64::MAX as f64
                || !(0..i32::MAX).contains(&p.epoch)
                || p.noise <= 0.0
                || p.near_top.is_some_and(|v| v < 0.0)
        })
    {
        return None;
    }
    Some(points)
}
fn save(path: &Path, data: &[Point]) -> std::io::Result<()> {
    use std::io::Write;
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent)?;
    }
    let unique = time::OffsetDateTime::now_utc().unix_timestamp_nanos();
    let tmp = path.with_extension(format!("{}.{}.tmp", std::process::id(), unique));
    let mut file = std::fs::OpenOptions::new()
        .create_new(true)
        .write(true)
        .open(&tmp)?;
    let result = (|| {
        file.write_all(&serde_json::to_vec(data)?)?;
        file.sync_all()?;
        drop(file);
        std::fs::rename(&tmp, path)
    })();
    if result.is_err() {
        let _ = std::fs::remove_file(tmp);
    }
    result
}
pub fn release_response_starting_correction(
    profile: &Value,
    key: &str,
    regime: &str,
    width: u64,
    height: u64,
    directory: &str,
) -> Option<f64> {
    if width == 0 || height == 0 {
        return None;
    }
    let name = identity(profile, key, regime, width, height);
    let data = load(&path(profile, directory, &name)?)?;
    let end = data.last()?;
    if !end.success {
        return None;
    }
    let mut run = 0;
    for point in data.iter().rev() {
        if point.epoch != end.epoch || point.correction != end.correction || point.miss {
            break;
        }
        run = if point.success && point.settled.unwrap_or(point.near_top.is_some()) {
            run + 1
        } else {
            0
        };
        if run >= 4 {
            return Some(end.correction);
        }
    }
    None
}
#[derive(Default)]
pub(super) struct Response {
    data: Vec<Point>,
    identity: String,
    path: Option<PathBuf>,
    generation: i64,
    delay: f64,
    epoch: i32,
}
fn median(values: impl Iterator<Item = f64>) -> f64 {
    let mut sorted: Vec<_> = values.collect();
    sorted.sort_by(f64::total_cmp);
    (sorted[(sorted.len() - 1) / 2] + sorted[sorted.len() / 2]) * 0.5
}
impl Response {
    pub fn bind(&mut self, init: &Value, p: &Value, layout: &str, finish: &Value) -> bool {
        let r = &p["receipt"];
        let profile = &init["profile"];
        let width = finish["sourceWidth"].as_u64().unwrap_or(0);
        let height = finish["sourceHeight"].as_u64().unwrap_or(0);
        let name = identity(profile, s(r, "configurationKey"), layout, width, height);
        let delay = n(r, "decoderRecoveryMs") - n(r, "streamDelayAdjustmentMs");
        let generation = i(r, "sessionGeneration");
        if self.identity == name {
            if generation == self.generation && (self.delay - delay).abs() < 1.0 {
                return false;
            }
            self.epoch = self.epoch.saturating_add(1);
            self.delay = delay;
            self.generation = generation;
            return true;
        }
        let changed = !self.identity.is_empty();
        *self = Self {
            identity: name,
            generation,
            delay,
            ..Default::default()
        };
        if width > 0 && height > 0 && profile["id"] == p["profileId"] {
            self.path = path(profile, s(init, "directory"), &self.identity);
            if let Some(saved) = self.path.as_deref().and_then(load) {
                self.epoch = saved
                    .iter()
                    .map(|p| p.epoch)
                    .max()
                    .unwrap_or(0)
                    .saturating_add(1);
                self.data = saved;
            }
        }
        changed
    }
    pub fn observe(
        &mut self,
        current: f64,
        late: Option<f64>,
        grade: &str,
        f: &Value,
        start: bool,
        learn: bool,
    ) -> Value {
        let width = n(f, "capWidthPx");
        if width < 5.0 {
            return Value::Null;
        }
        let anchor = f["anchorFromHalfMs"].as_f64().zip(late).map(|(a, b)| a + b);
        let excellent = grade == "excellent";
        let position = s(f, "measuredPosition");
        let reversed = position == "reversed";
        let turn = b(&f["turn"], "reliable");
        let mut uncertainty = 1.5f64.max(0.09 * width) + 0.5;
        let prior: Vec<_> = self
            .data
            .iter()
            .filter_map(|p| p.near_top.map(|v| v * width))
            .collect();
        if prior.len() >= 3 {
            let middle = median(prior.iter().copied());
            uncertainty =
                uncertainty.max(middle + median(prior.iter().map(|v| (v - middle).abs())));
        }
        let direction = if !excellent {
            grade
        } else if reversed {
            "slightlyLate"
        } else {
            "slightlyEarly"
        };
        let early = timing::direction(direction) > 0;
        let measurement = timing::measure(direction, f);
        let resolved = measurement.is_some_and(|m| m.resolved);
        let enough = i(f, "samples") >= 6;
        let clear = !b(f, "discontinuousRise")
            && enough
            && (!b(f, "inferredCap") || resolved || b(&f["fill"], "reliable"));
        let reliable = enough
            && resolved
            && (!excellent || clear && matches!(position, "short" | "reversed"))
            && (early
                || turn
                || measurement.is_some_and(|m| m.travel.is_some())
                || !excellent && (b(f, "inferredCap") || f["position"] == "unresolved")
                || b(&f["fill"], "reliable") && f["fill"]["position"] == "reversed"
                || b(f, "capRetreat")
                || n(f, "fillRetreatPx") >= 2.5f64.max(0.14 * width));
        let near = excellent
            && b(f, "settledNearRim")
            && n(f, "stoppedPx").min(n(&f["fill"], "settledGapPx")) <= uncertainty;
        let quiet = near
            || excellent
                && clear
                && !reversed
                && reliable
                && measurement.is_some_and(|m| m.gap <= uncertainty);
        let success = excellent && (near || clear && (b(f, "verifiedTop") || quiet));
        let sign = if early { 1.0 } else { -1.0 };
        let error = if !clear {
            None
        } else if success {
            Some(0.0)
        } else if reliable {
            measurement.map(|m| sign * m.gap / width)
        } else {
            None
        };
        let speed = f["fillSpeedPxPerMs"]
            .as_f64()
            .unwrap_or(n(f, "approachSpeedPxPerMs"));
        let (travel, noise) = if let Some((gap, duration)) = measurement
            .and_then(|m| m.travel.map(|t| (m.gap, t)))
            .filter(|_| error.is_some())
        {
            (
                Some(if success { 0.0 } else { sign * duration }),
                Some(duration * uncertainty / gap),
            )
        } else if error == Some(0.0) && speed > 0.0 {
            (Some(0.0), Some(uncertainty / speed))
        } else {
            (None, None)
        };
        if learn && (success || error.is_some() || !excellent) {
            if self.data.len() == 48 {
                self.data.remove(0);
            }
            self.data.push(Point {
                correction: current,
                anchor_ms: anchor,
                error,
                noise: uncertainty / width,
                near_top: (near || b(f, "verifiedTop") && success)
                    .then(|| n(f, "stoppedPx") / width),
                success,
                miss: !excellent,
                epoch: self.epoch,
                settled: Some(start && success && (near || b(f, "verifiedTop"))),
                travel,
                travel_noise: noise,
            });
            if let Some(path) = &self.path {
                let _ = save(path, &self.data);
            }
        }
        let (slope, pairs) = self.fit(false);
        let (gain, timed) = self.fit(true);
        #[derive(Default)]
        struct Wins {
            value: f64,
            wins: i32,
            total: i32,
            now: i32,
            miss: i32,
        }
        let mut proven: Vec<Wins> = Vec::new();
        for p in &self.data {
            let idx = proven
                .iter()
                .position(|v| v.value == p.correction)
                .unwrap_or_else(|| {
                    proven.push(Wins {
                        value: p.correction,
                        ..Default::default()
                    });
                    proven.len() - 1
                });
            let g = &mut proven[idx];
            g.total += 1;
            g.wins += p.success as i32;
            if p.epoch == self.epoch {
                g.now += p.success as i32;
                g.miss += p.miss as i32;
            }
        }
        proven.retain(|g| {
            g.now >= 2 && g.now > g.miss || g.miss == 0 && g.wins >= 2 && g.wins * 2 > g.total
        });
        proven.sort_by(|a, b| {
            b.now
                .cmp(&a.now)
                .then((b.wins * a.total).cmp(&(a.wins * b.total)))
                .then(b.wins.cmp(&a.wins))
                .then(
                    (a.value - current)
                        .abs()
                        .total_cmp(&(b.value - current).abs()),
                )
        });
        let current_wins: Vec<_> = self
            .data
            .iter()
            .filter(|p| p.epoch == self.epoch && p.success)
            .map(|p| p.correction)
            .collect();
        let recovery = if excellent || proven.iter().any(|g| g.value == current) {
            None
        } else {
            proven
                .iter()
                .find(|g| sign * (g.value - current) > 0.0)
                .filter(|g| {
                    g.now != 0
                        || current_wins.is_empty()
                        || !current_wins.contains(&current)
                            && current_wins.iter().any(|x| (x - g.value).abs() <= 15.0)
                })
                .map(|g| g.value)
        };
        json!({"uncertaintyPx":uncertainty,"withinUncertainty":quiet,"excellentGrade":excellent,"actualAnchorFromHalfMs":anchor,
            "msPerWidth":slope,"responsePairs":pairs,"successfulLowMs":proven.iter().map(|g|g.value).reduce(f64::min),
            "successfulHighMs":proven.iter().map(|g|g.value).reduce(f64::max),"recoveryMs":recovery,"successes":proven.first().map_or(0,|g|g.wins),
            "turnSupported":turn,"reliableFinish":reliable,"travelGain":gain,"travelPairs":timed,
            "hasNearbyCurrentEpochSuccess":current_wins.iter().any(|x|(x-current).abs()<=12.0),
            "nearbyCurrentEpochSuccesses":current_wins.iter().filter(|&&x|(x-current).abs()<=8.0).count()})
    }
    fn fit(&self, travel: bool) -> (Option<f64>, i32) {
        let mut epochs = std::collections::BTreeMap::new();
        for p in &self.data {
            if p.error.is_none()
                || p.anchor_ms.is_none()
                || travel && (p.travel.is_none() || !p.travel_noise.is_some_and(|v| v > 0.0))
            {
                continue;
            }
            epochs.entry(p.epoch).or_insert_with(Vec::new).push(p);
        }
        let (mut spread, mut moved, mut fell, mut noise, mut shots, mut pairs, mut rep) =
            (0.0, 0.0, 0.0, 0.0, 0.0, 0, false);
        for mut points in epochs.into_values() {
            points.sort_by(|a, b| a.correction.total_cmp(&b.correction));
            let levels: Vec<_> = points
                .chunk_by(|a, b| a.correction == b.correction)
                .map(|samples| {
                    (
                        samples[0].correction,
                        median(samples.iter().filter_map(|p| p.anchor_ms)),
                        median(
                            samples
                                .iter()
                                .filter_map(|p| if travel { p.travel } else { p.error }),
                        ),
                        median(samples.iter().map(|p| {
                            if travel {
                                p.travel_noise.unwrap_or(0.0)
                            } else {
                                p.noise
                            }
                        })),
                        samples.len() as f64,
                    )
                })
                .collect();
            let initial = pairs;
            for (j, x) in levels.iter().enumerate() {
                for y in &levels[..j] {
                    if (x.0 - y.0).abs() >= 4.0 {
                        pairs += 1;
                        rep |= x.4 > 1.0 && y.4 > 1.0;
                    }
                }
            }
            if pairs == initial {
                continue;
            }
            let weight = points.len() as f64;
            let correction = levels.iter().map(|v| v.0 * v.4).sum::<f64>() / weight;
            let anchor = levels.iter().map(|v| v.1 * v.4).sum::<f64>() / weight;
            let error = levels.iter().map(|v| v.2 * v.4).sum::<f64>() / weight;
            for (x, a, e, n, k) in levels {
                let change = k * (x - correction);
                spread += change * (x - correction);
                moved += change * (a - anchor);
                fell -= change * (e - error);
                noise += k * n * n;
                shots += k;
            }
        }
        if !rep && pairs < 2
            || moved < 0.5 * spread
            || fell <= 0.0
            || !(fell + moved + spread).is_finite()
        {
            return (None, pairs);
        }
        if !travel {
            return (Some(moved / fell), pairs);
        }
        let evidence = moved * moved / spread / (noise / shots + 81.0);
        let slope = (evidence * fell / moved + 4.0) / (evidence + 4.0);
        (Some((1.0 / slope).clamp(0.5, 1.5)), pairs)
    }
}
