//! V2 opens the verified root. Each v3 handle owns one worker's state.
//! The only serialized input is immutable configuration, read before the first observation.
use super::{Service, Session};
use crate::{Frame, live_v3::*};
use std::{
    ffi::c_void,
    panic::{AssertUnwindSafe, catch_unwind},
    ptr, slice,
};

const FEATURES: u32 = PREDICT | GAP | TRACK | PLAN | SEARCH | SCENE | RESET | POLICY;
struct Live {
    policy: Option<crate::feedback::LivePolicy>,
    service: Service,
    generation: i64,
    cursor: Cursor,
    stopped: bool,
}

#[derive(Default)]
struct Cursor {
    last: Option<(i64, i64)>,
    plan: Option<(i64, i64)>,
    searched: bool,
    pose: i64,
}
impl Cursor {
    fn admit(&mut self, r: &Request) -> Result<(), i32> {
        let key = (r.sequence, r.capture);
        if r.op == RESET {
            self.plan = None;
            self.searched = false;
            self.pose = 0;
            return Ok(());
        }
        if self
            .last
            .is_some_and(|(seq, t)| r.sequence <= seq || r.capture < t)
        {
            return Err(STALE);
        }
        if r.op == PLAN {
            if self
                .plan
                .is_some_and(|(seq, t)| r.sequence <= seq || r.capture < t)
            {
                return Err(STALE);
            }
            self.plan = Some(key);
            self.searched = false;
            return Ok(());
        }
        if r.op == SEARCH {
            if self.searched || self.plan != Some(key) {
                return Err(STALE);
            }
            self.searched = true;
            return Ok(());
        }
        if self.plan.is_some_and(|(n, t)| {
            r.sequence < n || r.capture < t || r.sequence == n && r.capture != t
        }) {
            return Err(STALE);
        }
        if r.op == SCENE {
            if r.pose_capture <= self.pose {
                return Err(STALE);
            }
            self.pose = r.pose_capture;
        }
        self.plan = None;
        self.last = Some(key);
        Ok(())
    }
}

fn boundary(f: impl FnOnce() -> Result<(), i32>) -> i32 {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(Ok(())) => 0,
        Ok(Err(e)) => e,
        Err(_) => FAULT,
    }
}

/// # Safety
/// The host passes an exclusive root handle for setup, initialized UTF-8 and writable output.
unsafe extern "C" fn open(
    root: *mut c_void,
    config: *const u8,
    length: usize,
    generation: i64,
    kind: u32,
    result: *mut *mut c_void,
) -> i32 {
    boundary(|| {
        let root = root.cast::<Session>();
        if root.is_null()
            || !root.is_aligned()
            || result.is_null()
            || !result.is_aligned()
            || config.is_null()
            || !(1..=4_194_304).contains(&length)
            || generation <= 0
        {
            return Err(INVALID);
        }
        unsafe {
            result.write(ptr::null_mut());
        }
        let session = unsafe { &mut *root };
        if session.faulted {
            return Err(FAULT);
        }
        let Service::Plugin(plugin) = &mut session.service else {
            return Err(INVALID);
        };
        let op = match kind {
            PREDICT => "$predictor",
            SCENE => "$scene",
            TRACK => "$tracker",
            POLICY => "$feedback",
            _ => return Err(INCOMPATIBLE),
        };
        let settings: serde_json::Value =
            serde_json::from_slice(unsafe { slice::from_raw_parts(config, length) })
                .map_err(|_| INVALID)?;
        if !settings["settings"].is_object() || !settings["id"].is_string() {
            return Err(INVALID);
        }
        let service = plugin.start(op, &settings).map_err(|_| INVALID)?;
        if matches!(&service, Service::Tracker(t) if !t.is_enabled()) {
            return Err(INCOMPATIBLE);
        }
        let child = Box::new(Live {
            policy: if kind == POLICY {
                Some(crate::feedback::LivePolicy::new(&settings)?)
            } else {
                None
            },
            service,
            generation,
            cursor: Cursor::default(),
            stopped: false,
        });
        unsafe {
            result.write(Box::into_raw(child).cast());
        }
        Ok(())
    })
}

/// # Safety
/// All pointer ranges are live, nonoverlapping and exclusively writable for output.
/// One caller owns this handle. The extension never stores host pointers.
unsafe extern "C" fn call(
    handle: *mut c_void,
    request: *const Request,
    output: *mut Reply,
    storage: *const Buffers,
) -> i32 {
    let handle = handle.cast::<Live>();
    if handle.is_null() || !handle.is_aligned() {
        return INVALID;
    }
    let live = unsafe { &mut *handle };
    if live.stopped {
        return FAULT;
    }
    let rc = boundary(|| {
        if request.is_null()
            || !request.is_aligned()
            || output.is_null()
            || !output.is_aligned()
            || storage.is_null()
            || !storage.is_aligned()
        {
            return Err(INVALID);
        }
        let r = unsafe { &*request };
        if r.generation != live.generation {
            return Err(STALE);
        }
        let input = unsafe { r.view()? };
        let dst = unsafe { &*storage };
        if dst.track_capacity > MAX_TRACKS || dst.polygon_capacity > MAX_POLYGON {
            return Err(CAPACITY);
        }
        if dst.track_capacity > 0 && (dst.tracks.is_null() || !dst.tracks.is_aligned())
            || dst.polygon_capacity > 0 && (dst.polygon.is_null() || !dst.polygon.is_aligned())
        {
            return Err(INVALID);
        }
        let tracks = if dst.track_capacity > 0 {
            unsafe { slice::from_raw_parts_mut(dst.tracks, dst.track_capacity) }
        } else {
            &mut []
        };
        let polygon = if dst.polygon_capacity > 0 {
            unsafe { slice::from_raw_parts_mut(dst.polygon, dst.polygon_capacity) }
        } else {
            &mut []
        };
        let mut frame = Frame::bgra(
            r.width as usize,
            r.height as usize,
            r.stride as usize,
            input.pixels,
        );
        frame.mask = input.mask;
        let mut reply = Reply::for_request(r);
        match (&mut live.service, r.op) {
            (Service::Predictor(p), PREDICT | GAP | RESET) => {
                live.cursor.admit(r)?;
                p.live(&input, &frame, &mut reply)?;
            }
            (Service::Scene(s), SCENE | RESET) => {
                if r.op == SCENE && tracks.len() != MAX_TRACKS {
                    return Err(CAPACITY);
                }
                live.cursor.admit(r)?;
                s.live(&input, &frame, &mut reply, tracks)?;
            }
            (Service::Tracker(t), TRACK | PLAN | SEARCH | RESET) => {
                if r.op == TRACK && polygon.len() != MAX_POLYGON {
                    return Err(CAPACITY);
                }
                live.cursor.admit(r)?;
                t.live(&input, &frame, &mut reply, polygon)?;
            }
            _ => return Err(INCOMPATIBLE),
        }
        reply.validate(r, tracks, polygon)?;
        unsafe {
            output.write(reply);
        }
        Ok(())
    });
    if matches!(rc, FAULT | CAPACITY) {
        live.stopped = true;
    }
    rc
}
unsafe extern "C" fn policy(
    handle: *mut c_void,
    input: *const PolicyInput,
    result: *mut PolicyResult,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    let raw = handle.cast::<Live>();
    if raw.is_null()
        || !raw.is_aligned()
        || input.is_null()
        || !input.is_aligned()
        || result.is_null()
        || !result.is_aligned()
    {
        return INVALID;
    }
    let live = unsafe { &mut *raw };
    if live.stopped {
        return FAULT;
    }
    let rc = boundary(|| {
        let q = unsafe { &*input };
        if q.generation != live.generation {
            return Err(STALE);
        }
        let (pixels, lines, preferences) = unsafe { q.view()? };
        if capacity > MAX_RECORD
            || capacity > 0 && output.is_null()
            || q.op == COMMIT && capacity != MAX_RECORD
        {
            return Err(CAPACITY);
        }
        let buffer = if capacity == 0 {
            &mut [][..]
        } else {
            unsafe { slice::from_raw_parts_mut(output, capacity) }
        };
        let mut response = PolicyResult {
            generation: q.generation,
            sequence: q.sequence,
            token: q.token,
            ..Default::default()
        };
        let Service::Feedback(f) = &mut live.service else {
            return Err(INCOMPATIBLE);
        };
        live.policy.as_mut().ok_or(INCOMPATIBLE)?.dispatch(
            f,
            q,
            if q.op == GRADE_CHANGE {
                preferences
            } else {
                pixels
            },
            lines,
            &mut response,
            buffer,
        )?;
        response.validate(q, capacity)?;
        unsafe {
            result.write(response);
        }
        Ok(())
    });
    if matches!(rc, FAULT | CAPACITY) {
        live.stopped = true;
    }
    rc
}
unsafe extern "C" fn close(handle: *mut c_void) {
    if !handle.is_null() && handle.cast::<Live>().is_aligned() {
        let _ = catch_unwind(AssertUnwindSafe(|| unsafe {
            drop(Box::from_raw(handle.cast::<Live>()));
        }));
    }
}

/// # Safety
/// The host supplies a valid layout and space for the requested API table.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ar_vision_provider_v3(
    layout: *const Layout,
    bytes: usize,
    result: *mut Api,
) -> i32 {
    boundary(|| {
        if bytes != size_of::<Layout>()
            || layout.is_null()
            || !layout.is_aligned()
            || result.is_null()
            || !result.is_aligned()
            || unsafe { *layout } != Layout::CURRENT
            || size_of::<usize>() != 8
        {
            return Err(INCOMPATIBLE);
        }
        unsafe {
            result.write(Api {
                layout: Layout::CURRENT,
                capabilities: FEATURES,
                reserved: 0,
                open: Some(open),
                call: Some(call),
                close: Some(close),
                policy: Some(policy),
            });
        }
        Ok(())
    })
}
#[cfg(test)]
mod checks {
    use super::*;
    #[test]
    fn rejects_mismatched_layout_before_table_write() {
        let mut api = Api::default();
        let bad = Layout {
            poll: 42,
            ..Layout::CURRENT
        };
        assert_eq!(
            unsafe { ar_vision_provider_v3(&bad, size_of::<Layout>(), &mut api) },
            INCOMPATIBLE
        );
        assert!(api.call.is_none());
    }
    #[test]
    fn only_matching_track_can_consume_a_search() {
        let mut cursor = Cursor::default();
        let mut r = Request {
            op: PLAN,
            sequence: 3,
            capture: 40,
            ..Default::default()
        };
        cursor.admit(&r).unwrap();
        r.op = SEARCH;
        r.capture = 41;
        assert_eq!(cursor.admit(&r), Err(STALE));
        r.capture = 40;
        cursor.admit(&r).unwrap();
        assert_eq!(cursor.admit(&r), Err(STALE));
        r.op = TRACK;
        cursor.admit(&r).unwrap();
        r.op = RESET;
        cursor.admit(&r).unwrap();
        r.op = TRACK;
        assert_eq!(cursor.admit(&r), Err(STALE));
    }
}
