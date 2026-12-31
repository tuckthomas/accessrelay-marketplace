//! Native vision contract v2. No allocator, borrowed frame, or unwind crosses the interface.
mod live;
use crate::{
    Evidence, Frame,
    feedback::Feedback,
    predictor::Predictor,
    profiles::{Profiles, Scene, Tracker},
};
use serde_json::{Value, json};
use std::{
    collections::HashMap,
    ffi::{CStr, c_char},
    panic::{AssertUnwindSafe, catch_unwind},
    ptr, slice,
};

#[repr(C)]
pub struct Image {
    width: i32,
    height: i32,
    stride: i32,
    pixels: *const u8,
    len: usize,
    mask: *const u32,
    words: usize,
    tiles: *const u8,
    tile_count: usize,
    ensure: Option<extern "C" fn(i32) -> i32>,
    queue: Option<extern "C" fn(i32, i32, i32, i32)>,
    measure: Option<crate::Measure>,
}

impl Image {
    unsafe fn view(&self) -> Result<Frame<'_>, String> {
        if !(1..=16384).contains(&self.width)
            || !(1..=16384).contains(&self.height)
            || self.stride < self.width * 4
            || self.stride > 1_048_576
        {
            return Err("Invalid frame dimensions.".into());
        }
        let (width, height, stride) = (
            self.width as usize,
            self.height as usize,
            self.stride as usize,
        );
        if self.pixels.is_null() || self.len != height * stride {
            return Err("Invalid pixel buffer.".into());
        }
        let mask = if self.words == 0 {
            if self.tile_count != 0 || self.measure.is_some() {
                return Err("Missing classification mask.".into());
            }
            &[][..]
        } else {
            if self.words != width.div_ceil(8) * height
                || self.mask.is_null()
                || !self.mask.is_aligned()
            {
                return Err("Invalid classification mask.".into());
            }
            unsafe { slice::from_raw_parts(self.mask, self.words) }
        };
        let pixels = if self.tile_count == 0 {
            if self.ensure.is_some() || self.queue.is_some() {
                return Err("Missing tile table.".into());
            }
            unsafe { slice::from_raw_parts(self.pixels, self.len) }
        } else {
            if self.tile_count != width.div_ceil(64) * height.div_ceil(64)
                || self.tiles.is_null()
                || self.ensure.is_none()
            {
                return Err("Invalid shared tile table.".into());
            }
            &[][..]
        };
        Ok(Frame {
            width,
            height,
            stride,
            pixels,
            mask,
            storage: self.pixels,
            tiles: self.tiles,
            ensure: self.ensure,
            queue_region: self.queue,
            measure: self.measure,
            #[cfg(test)]
            mock_bands: None,
        })
    }
}

#[repr(C)]
pub struct Reply {
    session: *mut Session,
    data: *mut u8,
    length: usize,
}

struct Plugin {
    profiles: Profiles,
    context: Value,
    evidence: HashMap<String, Evidence>,
}
enum Service {
    Plugin(Box<Plugin>),
    Predictor(Box<Predictor>),
    Feedback(Box<Feedback>),
    Tracker(Box<Tracker>),
    Scene(Box<Scene>),
}

pub struct Session {
    service: Service,
    faulted: bool,
}
impl Plugin {
    fn start(&mut self, op: &str, p: &Value) -> Result<Service, String> {
        let mut init = self.profiles.session(p["id"].as_str(), &p["settings"])?;
        init["context"] = self.context.clone();
        init["ticksPerSecond"] = self.context["ticksPerSecond"].clone();
        let key = init["profile"]["id"].as_str().unwrap_or("").to_owned();
        let evidence = self
            .evidence
            .entry(key)
            .or_insert_with(|| std::sync::Arc::new(std::sync::Mutex::new(json!({}))))
            .clone();
        match op {
            "$predictor" => Ok(Service::Predictor(Box::new(Predictor::new(
                &init, evidence,
            )?))),
            "$environment" | "$feedback" => {
                Ok(Service::Feedback(Box::new(Feedback::new(&init, evidence)?)))
            }
            "$tracker" => Ok(Service::Tracker(Box::new(Tracker::with_evidence(
                &init, evidence,
            )?))),
            "$scene" => Ok(Service::Scene(Box::new(Scene::new(&init)?))),
            _ => Err("Unknown service.".into()),
        }
    }
}
impl Service {
    fn invoke(&mut self, op: &str, p: &Value, frame: Option<&Frame<'_>>) -> Result<Value, String> {
        match self {
            Self::Plugin(root) if op == "history" => {
                let mut metadata = Feedback::new(
                    &json!({"profile":{}, "settings":{}, "context":root.context}),
                    Default::default(),
                )?;
                metadata.call("history", p, None)
            }
            Self::Plugin(root) => root.profiles.call(op, p, frame),
            Self::Predictor(s) => s.call(op, p, frame),
            Self::Feedback(s) => s.call(op, p, frame),
            Self::Scene(s) => s.call(op, p, frame),
            Self::Tracker(s) => s.call(op, p, frame),
        }
    }
}
enum Output {
    Open(Service),
    Json(Vec<u8>),
}
fn dispatch(
    session: Option<&mut Session>,
    op: &str,
    request: &[u8],
    frame: Option<&Frame<'_>>,
) -> Result<Output, String> {
    let p: Value = serde_json::from_slice(request).map_err(|e| e.to_string())?;
    if op == "$open" && session.is_none() {
        return Ok(Output::Open(Service::Plugin(Box::new(Plugin {
            profiles: Profiles::new(&p)?,
            context: p,
            evidence: HashMap::new(),
        }))));
    }
    let session = session.ok_or("Session required.")?;
    if session.faulted {
        return Err("The session has stopped after a native error.".into());
    }
    if op.starts_with('$') {
        let Service::Plugin(root) = &mut session.service else {
            return Err("Expected a plugin handle.".into());
        };
        return root.start(op, &p).map(Output::Open);
    }
    let result = session.service.invoke(op, &p, frame)?;
    serde_json::to_vec(&result)
        .map(Output::Json)
        .map_err(|e| e.to_string())
}

/// # Safety
/// Host guarantees exclusive session access, a terminated operation name, valid non-overlapping
/// buffers and synchronous image callbacks. Data and session ownership transfer to the caller.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ar_vision_call_v2(
    session: *mut Session,
    operation: *const c_char,
    input: *const u8,
    length: usize,
    image: *const Image,
    reply: *mut Reply,
) -> i32 {
    if reply.is_null()
        || operation.is_null()
        || input.is_null()
        || !(1..=64 * 1024 * 1024).contains(&length)
    {
        return -1;
    }
    let out = unsafe { &mut *reply };
    *out = Reply {
        session: ptr::null_mut(),
        data: ptr::null_mut(),
        length: 0,
    };
    let call = catch_unwind(AssertUnwindSafe(|| unsafe {
        let op = CStr::from_ptr(operation)
            .to_str()
            .map_err(|_| "Invalid operation.")?;
        let frame = image.as_ref().map(|i| i.view()).transpose()?;
        dispatch(
            session.as_mut(),
            op,
            slice::from_raw_parts(input, length),
            frame.as_ref(),
        )
    }));
    let (status, bytes) = match call {
        Ok(Ok(Output::Open(service))) => {
            out.session = Box::into_raw(Box::new(Session {
                service,
                faulted: false,
            }));
            return 0;
        }
        Ok(Ok(Output::Json(data))) => (0, data),
        Ok(Err(message)) => (1, message.into_bytes()),
        Err(_) => {
            if let Some(s) = unsafe { session.as_mut() } {
                s.faulted = true;
            }
            (
                2,
                b"Native plugin operation failed. Session stopped.".to_vec(),
            )
        }
    };
    out.length = bytes.len();
    out.data = Box::into_raw(bytes.into_boxed_slice()).cast::<u8>();
    status
}

/// # Safety
/// Data and length must be an unreleased pair from a call to ar_vision_call_v2.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ar_vision_free_v2(data: *mut u8, length: usize) {
    if !data.is_null() {
        unsafe { drop(Box::from_raw(ptr::slice_from_raw_parts_mut(data, length))) }
    }
}

/// # Safety
/// Handle must be live, exclusively owned, and returned by ar_vision_call_v2.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ar_vision_close_v2(session: *mut Session) {
    if !session.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| unsafe { drop(Box::from_raw(session)) }));
    }
}

#[cfg(test)]
mod tile_abi {
    use super::*;
    use std::cell::Cell;

    thread_local! {
        static REQUESTS: Cell<i32> = const{Cell::new(0)};
        static TABLE: Cell<*mut u8> = const{Cell::new(std::ptr::null_mut())};
    }

    extern "C" fn populate(tile: i32) -> i32 {
        if !(0..4).contains(&tile) {
            return 0;
        }
        REQUESTS.with(|v| v.set(v.get() + 1));
        TABLE.with(|t| unsafe { t.get().add(tile as usize).write(3) });
        1
    }
    extern "C" fn decline(_: i32) -> i32 {
        0
    }

    #[test]
    fn one_fetch_per_tile_including_partial_edges() {
        let mut states = [0u8; 4];
        TABLE.with(|t| t.set(states.as_mut_ptr()));
        REQUESTS.with(|v| v.set(0));
        let mask = [0u32; 65 * 9];
        let pixels = vec![0xabu8; 65 * 264];
        let mut input = Image {
            width: 65,
            height: 65,
            stride: 264,
            pixels: pixels.as_ptr(),
            len: pixels.len(),
            mask: mask.as_ptr(),
            words: mask.len(),
            tiles: states.as_ptr(),
            tile_count: states.len(),
            ensure: Some(populate),
            queue: None,
            measure: None,
        };
        {
            let f = unsafe { input.view().unwrap() };
            for _ in 0..2 {
                for y in 0..65 {
                    for x in 0..65 {
                        assert_eq!(f.pixel(x, y), 0xabababab);
                    }
                }
            }
            assert_eq!(f.pixel(65, 0), 0);
            assert_eq!(REQUESTS.with(|v| v.get()), 4);
        }
        states.fill(0);
        input.ensure = Some(decline);
        assert_eq!(unsafe { input.view().unwrap() }.pixel(64, 64), 0);
        input.tile_count -= 1;
        assert!(unsafe { input.view() }.is_err());
        TABLE.with(|t| t.set(std::ptr::null_mut()));
    }
}
