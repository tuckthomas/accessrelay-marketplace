//! Manual overlay. Observe only the backboard and the court, without creating
//! a Pilot, importing progress, or requesting HUD, pose or controller data.
use super::{
    fit::Fit,
    lines::{Lines, direction},
};
use accessrelay_engine_policy::{guides::Provider, prelude::*};
use nba2k27_policy::{
    Image,
    basket::Basket,
    court::{Court, Rim, ft, scoreboard},
};

const PAINT: u32 = 1;
const THREE: u32 = 2;
const MID: u32 = 4;

#[derive(Default)]
pub(super) struct Observer {
    basket: Basket,
    rim: Option<(f64, Rim)>,
    fit: Fit,
    camera: Option<Camera>,
}

#[derive(Clone, Copy)]
struct Camera {
    time: f64,
    at: Rim,
    speed: Rim,
}
impl Camera {
    fn predict(self, dt: f64) -> Rim {
        Rim {
            x: self.at.x + dt * self.speed.x,
            y: self.at.y + dt * self.speed.y,
            width: self.at.width + dt * self.speed.width,
        }
    }
    fn track(previous: Option<Self>, time: f64, rim: Rim) -> Self {
        let mut next = Self {
            time,
            at: rim,
            speed: Rim::default(),
        };
        if let Some(last) = previous {
            let dt = time - last.time;
            if dt > 0. && dt <= 0.3 {
                let p = last.predict(dt);
                let (x, y, width) = (rim.x - p.x, rim.y - p.y, rim.width - p.width);
                if x.abs() < 0.03 && y.abs() < 0.03 && width.abs() < 0.12 * rim.width {
                    next.at = Rim {
                        x: rim.x - 0.2 * x,
                        y: rim.y - 0.2 * y,
                        width: rim.width - 0.2 * width,
                    };
                    next.speed = Rim {
                        x: last.speed.x + 0.5 * x / dt,
                        y: last.speed.y + 0.5 * y / dt,
                        width: last.speed.width + 0.5 * width / dt,
                    };
                }
            }
        }
        next
    }
}

impl Observer {
    fn locate(&mut self, image: Image<'_>, now: f64, ahead: f64) -> Option<(Court, Lines)> {
        if !image.full() {
            return None;
        }
        let rim = self.basket.find(now, image, None)?;
        if !(0.10..=0.33).contains(&rim.y)
            || self.rim.is_some_and(|(t, last)| {
                now - t <= 0.6 && ((rim.x - last.x).abs() >= 0.05 || (rim.y - last.y).abs() >= 0.05)
            })
        {
            return None;
        }
        self.rim = Some((now, rim));
        let (court, confirmed) = self.fit.locate(now, rim, image);
        let lines = self.fit.observe(now, court?, image, confirmed);
        // A tiny red marker on a transition is insufficient for a projection.
        if rim.y < 0.17 && (lines.visible & 7 == 0 || lines.visible >> 5 == 0)
            || !confirmed && lines.visible == 0 && !scoreboard(image)
        {
            return None;
        }
        let fitted = self.fit.fitted_rim(rim, image.aspect());
        let camera = Camera::track(self.camera, now, fitted);
        self.camera = Some(camera);
        let at = camera.predict(0.7 * ahead.clamp(0., 0.16));
        Some((Court::project(at, image.aspect(), 1.)?, lines))
    }
}

impl Provider for Observer {
    const ID: &'static str = "nba2k27-autopilot";
    const LAYERS: &'static [&'static str] = &["showPaint", "showThreePoint", "showMidRange"];

    fn measure(&mut self, input: &GuideInput, bgra: &[u8], output: &mut GuideDrawing) {
        let image = Image {
            w: input.width as usize,
            h: input.height as usize,
            stride: input.stride as usize,
            data: bgra,
        };
        let t = input.capture as f64 / input.frequency as f64;
        let ahead = (input.now - input.capture) as f64 / input.frequency as f64 + 0.04;
        if let Some((court, lines)) = self.locate(image, t, ahead) {
            lines.guides(court, output, input.mask);
        } else if self.camera.is_some_and(|last| t - last.time > 0.25) {
            self.fit.reset();
            self.camera = None;
        }
    }
}

// The manual observer and the active offline pilot share drawing only. The
// latter uses its existing measured court without re-reading any pixels.
impl Lines {
    pub(super) fn guides(self, c: Court, out: &mut GuideDrawing, mask: u32) {
        if mask == 0 {
            return;
        }
        let evidence = self.visible | self.held;
        let style = |edge: u32| {
            if evidence & (1 << edge) == 0 {
                GUIDE_ESTIMATED
            } else {
                0
            }
        };
        let mut used = 0;
        let mut path = |style, points: &[Point]| {
            let end = used + points.len();
            if end > out.points.len() || out.count as usize >= out.paths.len() {
                return;
            }
            for (dest, p) in out.points[used..end].iter_mut().zip(points) {
                *dest = GuidePoint {
                    x: p.x as f32,
                    y: p.y as f32,
                };
            }
            out.paths[out.count as usize] = GuidePath {
                end: end as u16,
                style,
            };
            out.count += 1;
            used = end;
        };
        let project = |x, y| c.screen(ft(x, y));
        let left = project(-self.lane(-1.), -5.25);
        let left_top = project(-self.lane(-1.), self.top());
        let right_top = project(self.lane(1.), self.top());
        let right = project(self.lane(1.), -5.25);
        if mask & (THREE | MID) != 0 {
            let mut outline = [Point::default(); 57];
            outline[0] = project(-self.corner(-1.), -5.25);
            let mut from = -self.join(-1.);
            outline[1] = c.screen(direction(from) * self.radius(from));
            for i in 0..5 {
                let to = if i == 4 {
                    self.join(1.)
                } else {
                    (i as f64 - 1.5) * 27f64.to_radians()
                };
                for j in 1..=10 {
                    let ray = direction(from + (to - from) * (j as f64 / 10.));
                    outline[1 + i * 10 + j] = c.screen(ray * self.outer(ray));
                }
                from = to;
            }
            outline[52] = project(self.corner(1.), -5.25);
            if mask & MID != 0 {
                outline[53..].copy_from_slice(&[right, right_top, left_top, left]);
                path(
                    GUIDE_ACCENT | GUIDE_FILL | if evidence == 0 { GUIDE_ESTIMATED } else { 0 },
                    &outline,
                );
            }
            if mask & THREE != 0 {
                path(GUIDE_PRIMARY | style(3), &outline[..2]);
                for i in 0..5 {
                    let start = 1 + i * 10;
                    path(
                        GUIDE_PRIMARY | style(5 + i as u32),
                        &outline[start..start + 11],
                    );
                }
                path(GUIDE_PRIMARY | style(4), &outline[51..53]);
            }
        }
        if mask & PAINT != 0 {
            path(GUIDE_SECONDARY | style(0), &[left, left_top]);
            path(GUIDE_SECONDARY | style(2), &[left_top, right_top]);
            path(GUIDE_SECONDARY | style(1), &[right_top, right]);
            path(GUIDE_SECONDARY | GUIDE_ESTIMATED, &[right, left]);
        }
        // An implausible projection must never invalidate the pilot's action.
        if !out.valid() {
            out.count = 0;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn independent_layers_and_bounded_geometry() {
        let c = Court::project(
            Rim {
                x: 0.5,
                y: 0.20,
                width: 0.017,
            },
            16. / 9.,
            1.,
        )
        .unwrap();
        let lines = Lines {
            visible: 1,
            held: 4,
            ..Default::default()
        };
        for (mask, count) in [
            (0, 0),
            (PAINT, 4),
            (THREE, 7),
            (MID, 1),
            (PAINT | MID | THREE, 12),
        ] {
            let mut d = GuideDrawing::default();
            lines.guides(c, &mut d, mask);
            assert!(d.valid());
            assert_eq!(d.count, count);
            if mask & MID != 0 {
                assert_eq!(d.paths[0].style, GUIDE_ACCENT | GUIDE_FILL);
                assert_eq!(d.paths[0].end, 57);
            }
            if mask == PAINT {
                assert_eq!(d.paths[0].style, GUIDE_SECONDARY);
                assert_eq!(d.paths[1].style, GUIDE_SECONDARY);
                assert_eq!(d.paths[2].style, GUIDE_SECONDARY | GUIDE_ESTIMATED);
            }
            if count == 12 {
                assert_eq!(d.paths[11].end, 124);
            }
        }
    }

    #[test]
    fn blank_picture_has_no_lines_and_camera_cut_drops_velocity() {
        let q = GuideInput {
            width: 640,
            height: 360,
            stride: 2560,
            capture: 1,
            now: 1,
            frequency: 1000,
            mask: 7,
            ..Default::default()
        };
        let mut d = GuideDrawing::default();
        Observer::default().measure(&q, &vec![0; 640 * 360 * 4], &mut d);
        assert_eq!(d.count, 0);
        let first = Rim {
            x: 0.5,
            y: 0.2,
            width: 0.03,
        };
        let a = Camera::track(None, 0., first);
        let b = Camera::track(Some(a), 0.08, Rim { x: 0.51, ..first });
        assert!(b.predict(0.08).x > b.at.x);
        let c = Camera::track(Some(b), 0.16, Rim { x: 0.7, ..first });
        assert_eq!(c.predict(0.08).x, 0.7);
    }
}
