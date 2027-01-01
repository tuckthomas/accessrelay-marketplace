//! Opt-in synthetic counterpart to Studio's NativeCallVerification.
//! The real v2 ABI links from the rlib so only this test executable installs
//! the allocator. No production DLL, model, controller or saved profile is used.
//! cargo test --release --locked --test native_call_metrics -- --ignored --nocapture --test-threads=1
#![cfg(all(windows, target_pointer_width = "64"))]

extern crate accessrelay_auto_green as _;

use serde::Serialize;
use serde_json::{Value, json};
use std::{
    alloc::{GlobalAlloc, Layout, System},
    cell::Cell,
    ffi::{CStr, c_char, c_void},
    fs,
    path::PathBuf,
    ptr,
    time::{Instant, SystemTime, UNIX_EPOCH},
};

const HZ: i64 = 10_000_000;
const WARMUP: usize = 120;
const FRAMES: usize = 1_200;
const WIDTH: i32 = 320;
const HEIGHT: i32 = 180;
const SIZE: usize = (WIDTH * HEIGHT * 4) as usize;

#[derive(Clone, Copy, Default, Serialize)]
struct Traffic {
    allocations: u64,
    allocated_bytes: u64,
    frees: u64,
    freed_bytes: u64,
    reallocations: u64,
    realloc_old_bytes: u64,
    realloc_new_bytes: u64,
}

thread_local! {
    // Constant-initialized, Copy, no destructor or heap-backed state. An
    // allocator hook cannot itself allocate, acquire a lock or unwind.
    static ACTIVE: Cell<Option<Traffic>> = const { Cell::new(None) };
}

fn count(update: impl FnOnce(&mut Traffic)) {
    let _ = ACTIVE.try_with(|slot| {
        if let Some(mut value) = slot.get() {
            update(&mut value);
            slot.set(Some(value));
        }
    });
}

struct Counting;
#[global_allocator]
static HEAP: Counting = Counting;

// SAFETY: System receives exactly the original layouts and pointers. Count only
// successful requests. A successful realloc is a separate event, regardless
// of whether the platform moved the block.
unsafe impl GlobalAlloc for Counting {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        let p = unsafe { System.alloc(layout) };
        allocated(p, layout)
    }
    unsafe fn alloc_zeroed(&self, layout: Layout) -> *mut u8 {
        let p = unsafe { System.alloc_zeroed(layout) };
        allocated(p, layout)
    }
    unsafe fn dealloc(&self, p: *mut u8, layout: Layout) {
        unsafe { System.dealloc(p, layout) };
        count(|t| {
            t.frees = t.frees.saturating_add(1);
            t.freed_bytes = t.freed_bytes.saturating_add(layout.size() as u64);
        });
    }
    unsafe fn realloc(&self, p: *mut u8, layout: Layout, size: usize) -> *mut u8 {
        let new = unsafe { System.realloc(p, layout, size) };
        if !new.is_null() {
            count(|t| {
                t.reallocations = t.reallocations.saturating_add(1);
                t.realloc_old_bytes = t.realloc_old_bytes.saturating_add(layout.size() as u64);
                t.realloc_new_bytes = t.realloc_new_bytes.saturating_add(size as u64);
            });
        }
        new
    }
}

fn allocated(p: *mut u8, layout: Layout) -> *mut u8 {
    if !p.is_null() {
        count(|t| {
            t.allocations = t.allocations.saturating_add(1);
            t.allocated_bytes = t.allocated_bytes.saturating_add(layout.size() as u64);
        });
    }
    p
}

struct Scope;
impl Scope {
    fn begin() -> Self {
        assert!(ACTIVE.get().is_none());
        ACTIVE.set(Some(Traffic::default()));
        Self
    }
    fn finish(self) -> Traffic {
        ACTIVE.get().unwrap()
    }
}
impl Drop for Scope {
    fn drop(&mut self) {
        ACTIVE.set(None);
    }
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetCurrentThread() -> isize;
    fn GetThreadTimes(
        h: isize,
        created: *mut u64,
        exited: *mut u64,
        kernel: *mut u64,
        user: *mut u64,
    ) -> i32;
}
fn cpu() -> u64 {
    let (mut born, mut exited, mut kernel, mut user) = (0, 0, 0, 0);
    // The pseudo-handle names the test thread only. FILETIME is 8 bytes.
    assert_ne!(
        unsafe {
            GetThreadTimes(
                GetCurrentThread(),
                &mut born,
                &mut exited,
                &mut kernel,
                &mut user,
            )
        },
        0
    );
    kernel + user
}

#[repr(C)]
struct Image {
    width: i32,
    height: i32,
    stride: i32,
    pixels: *const u8,
    len: usize,
    mask: *const u32,
    words: usize,
    tiles: *const u8,
    tile_count: usize,
    // Null Ensure, Queue and Measure callbacks on the CPU BGRA path.
    callbacks: [usize; 3],
}
#[repr(C)]
#[derive(Default)]
struct Reply {
    session: *mut c_void,
    data: *mut u8,
    len: usize,
}
const _: () = assert!(size_of::<Image>() == 88 && size_of::<Reply>() == 24);

unsafe extern "C" {
    fn ar_vision_call_v2(
        session: *mut c_void,
        op: *const c_char,
        data: *const u8,
        len: usize,
        image: *const Image,
        out: *mut Reply,
    ) -> i32;
    fn ar_vision_free_v2(data: *mut u8, len: usize);
    fn ar_vision_close_v2(session: *mut c_void);
}

struct Handle(*mut c_void);
impl Drop for Handle {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe { ar_vision_close_v2(self.0) };
        }
    }
}
impl Reply {
    fn bytes(&self) -> &[u8] {
        assert!(
            self.session.is_null()
                && !self.data.is_null()
                && (1..=64 * 1024 * 1024).contains(&self.len)
        );
        // The plugin owns this byte range until Reply is dropped.
        unsafe { std::slice::from_raw_parts(self.data, self.len) }
    }
}
impl Drop for Reply {
    fn drop(&mut self) {
        if !self.data.is_null() {
            unsafe { ar_vision_free_v2(self.data, self.len) };
        }
        if !self.session.is_null() {
            unsafe { ar_vision_close_v2(self.session) };
        }
    }
}

impl Handle {
    fn call(&mut self, op: &CStr, request: &[u8], bgra: Option<&[u8]>) -> Reply {
        let image = bgra.map(|bytes| {
            assert_eq!(bytes.len(), SIZE);
            Image {
                width: WIDTH,
                height: HEIGHT,
                stride: WIDTH * 4,
                pixels: bytes.as_ptr(),
                len: bytes.len(),
                mask: ptr::null(),
                words: 0,
                tiles: ptr::null(),
                tile_count: 0,
                callbacks: [0; 3],
            }
        });
        let mut reply = Reply::default();
        // All inputs are live immutable borrows through the synchronous call.
        // The returned session or bytes are owned exactly once by Reply.
        let rc = unsafe {
            ar_vision_call_v2(
                self.0,
                op.as_ptr(),
                request.as_ptr(),
                request.len(),
                image.as_ref().map_or(ptr::null(), ptr::from_ref),
                &mut reply,
            )
        };
        assert_eq!(rc, 0, "synthetic v2 operation {op:?} rejected");
        reply
    }
    fn open(&mut self, op: &CStr, input: &Value) -> Self {
        let mut r = self.call(op, &to_bytes(input), None);
        assert!(r.data.is_null() && r.len == 0 && !r.session.is_null());
        Handle(std::mem::replace(&mut r.session, ptr::null_mut()))
    }
    fn json(&mut self, op: &CStr, input: &Value) -> Value {
        serde_json::from_slice(self.call(op, &to_bytes(input), None).bytes()).unwrap()
    }
}
fn to_bytes(v: &Value) -> Vec<u8> {
    serde_json::to_vec(v).unwrap()
}

struct Input {
    observe: Vec<u8>,
    analyze: Vec<u8>,
    plan: Vec<u8>,
    search: [Vec<u8>; 2],
    track: [Vec<u8>; 2],
}

fn inputs() -> Vec<Input> {
    let joints: Vec<_> = (0..17)
        .map(|i| {
            json!({
                "x":0.5, "y":if i>=15{0.7}else{0.5}, "confidence":0.9, "z":0
            })
        })
        .collect();
    let people = json!([{"bounds":{"left":0.43,"top":0.3,"width":0.14,"height":0.4},
        "confidence":0.9,"keypoints":joints}]);
    let text = [
        Value::Null,
        json!([{"text":"Example","confidence":0.95,
        "bounds":{"left":0.46,"top":0.74,"width":0.08,"height":0.02}}]),
    ];
    let mut prior = Value::Null;
    (0..WARMUP+FRAMES).map(|i| {
        let phase = i%60;
        let held = (8..40).contains(&phase);
        let now = 5*HZ + i as i64*HZ/60;
        let press = if held {5*HZ+(i-phase+8) as i64*HZ/60} else {0};
        let token = if held {i/60+1} else {0};
        let trigger = held.then(|| {
            let history: Vec<_> = (0..16).map(|p|json!({"timestamp":press-(15-p)*HZ/250,
                "composedLeftX":0,"composedLeftY":0,"composedLeftTrigger":0,"composedRightTrigger":0})).collect();
            json!({"timestamp":press,"leftX":0,"leftY":0,"composedLeftX":0,"composedLeftY":0,
                "movementHistory":history})
        });
        let mut context = json!({"physical":{"buttons":0,"leftTrigger":0,"rightTrigger":0,
            "leftX":0,"leftY":0,"rightX":0,"rightY":0},"inputTimestamp":now,"sessionGeneration":1,
            "shotToken":token,"shotStartedTimestamp":press,"armed":true,"triggerSample":trigger,
            "holdStartedTimestamp":press,"strokeAnchorTimestamp":0,"minimumStrokeLeadMs":null,
            "streamDelayAdjustmentMs":0,"streamUncertaintyMs":0,"heldPaddles":if held {8} else {0},
            "assignedTriggerMask":2097152,"virtualTriggerHeld":false,"sourcePtsNs":null});
        if held && phase>8 {context["pose"] = prior.take();}
        prior = json!({"sessionGeneration":1,"shotToken":token,"captureTicks":now,"people":people,
            "analysisMs":1,"provider":"Synthetic","hands":null});
        let request = json!({"sequence":i+1,"generation":1,"captureTicks":now});
        let mut plan = request.clone();
        plan["width"]=json!(WIDTH);
        plan["height"]=json!(HEIGHT);
        let mut observe = request.clone();
        observe["context"] = context;
        Input {
            observe:to_bytes(&observe),
            analyze:to_bytes(&json!({"sample":prior,
                "region":{"left":0,"top":0,"width":1,"height":1},"sourceWidth":WIDTH,"sourceHeight":HEIGHT,
                "subject":{"x":0.5,"y":0.78},"horizontalFlicks":0,"lastRightTriggerPulse":0,
                "objects":{"state":0,"mode":0,"detections":null,"observed":false,"drives":false}})),
            plan:to_bytes(&plan),
            search:std::array::from_fn(|k| {
                plan["text"]=text[k].clone();
                to_bytes(&plan)
            }),
            track:std::array::from_fn(|k|to_bytes(&json!({"sequence":i+1,"generation":1,"captureTicks":now,
                "people":people,"text":text[k],"executionProvider":"Synthetic"}))),
        }
    }).collect()
}

#[derive(Default, Clone, Copy, Serialize)]
struct Calls {
    calls: usize,
    request_bytes: usize,
    response_bytes: usize,
}
impl Calls {
    fn run(
        &mut self,
        session: &mut Handle,
        op: &CStr,
        input: &[u8],
        image: Option<&[u8]>,
    ) -> Reply {
        let reply = session.call(op, input, image);
        self.calls += 1;
        self.request_bytes += input.len();
        self.response_bytes += reply.bytes().len();
        reply
    }
}

#[derive(Clone, Copy)]
enum Work {
    Prediction,
    Scene,
    Tracking,
}
impl Work {
    fn run(self, session: &mut Handle, input: &Input, image: &[u8], counts: &mut [Calls; 3]) {
        match self {
            Self::Prediction => {
                counts[0].run(session, c"observe", &input.observe, Some(image));
            }
            Self::Scene => {
                counts[0].run(session, c"analyze", &input.analyze, Some(image));
            }
            Self::Tracking => {
                let k = match counts[0]
                    .run(session, c"prepareTrack", &input.plan, None)
                    .bytes()
                {
                    br#"{"readText":true}"# => 1,
                    br#"{"readText":false}"# => 0,
                    _ => panic!("unexpected plan response"),
                };
                counts[1].run(session, c"searchRegion", &input.search[k], None);
                counts[2].run(session, c"track", &input.track[k], Some(image));
            }
        }
    }
}

struct Fixture(PathBuf);
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

#[test]
#[ignore = "isolated offline CPU and Rust heap measurements"]
fn measure_native_calls() {
    let nonce = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap()
        .as_nanos();
    let dir = std::env::temp_dir().join(format!("v2-metrics-{}-{nonce}", std::process::id()));
    fs::create_dir(&dir).unwrap();
    let folder = Fixture(dir);
    let base = &folder.0;
    let mut root = Handle(ptr::null_mut()).open(
        c"$open",
        &json!({
        "profileDirectory":base,"defaultProfileDirectory":base,"appDirectory":base,
        "dataDirectory":base,"packageDirectory":base,"ticksPerSecond":HZ}),
    );
    let profile = root.json(
        c"saveProfile",
        &json!({"profile":{"heightInches":78,"wingspanInches":82,
        "shotSpeed":3,"release1Percent":60,"usesShotMeter":true,"threePointRating":85,
        "nickname":"Fixture","position":"PG","gamertag":"Example","lastName":"Example",
        "meterReleaseType":"Push","base":"A","upperRelease1":"B","upperRelease2":"C"}}),
    );
    let id = profile["selectedId"].as_str().unwrap();
    let enabled = root.json(c"enablePlayerAssistance", &json!({"settings":{}}));
    let config = json!({"id":id,"settings":{"pluginAssistance":enabled,"trainingCapture":{},
        "shootButton":16384,"minimumConfidence":0.9,"maximumUncertaintyMs":5,"maximumFrameAgeMs":80,
        "maximumLatenessMs":5,"maximumShotDurationMs":5000}});
    let tracking = json!({"id":id,"settings":root.json(c"prepareAutomaticCapture",&config)});
    let pixels = vec![0; SIZE];
    let rows = inputs();
    for (name, work, op, cfg, ops) in [
        (
            "prediction",
            Work::Prediction,
            c"$predictor",
            &config,
            &["observe"][..],
        ),
        ("scene", Work::Scene, c"$scene", &config, &["analyze"][..]),
        (
            "tracking",
            Work::Tracking,
            c"$tracker",
            &tracking,
            &["prepareTrack", "searchRegion", "track"][..],
        ),
    ] {
        // Use a fresh handle for each pass. CPU time excludes counter updates.
        // Requests, pictures, model output and telemetry are prepared outside
        // the measured loop. Only the plugin allocates in a successful call.
        let mut totals = Vec::new();
        for counting in [false, true] {
            let mut session = root.open(op, cfg);
            for row in &rows[..WARMUP] {
                work.run(&mut session, row, &pixels, &mut [Calls::default(); 3]);
            }
            let mut calls = [Calls::default(); 3];
            let start_cpu = cpu();
            let begin = Instant::now();
            let scope = counting.then(Scope::begin);
            for row in &rows[WARMUP..] {
                work.run(&mut session, row, &pixels, &mut calls);
            }
            let heap = scope.map(Scope::finish);
            let wall = begin.elapsed();
            let ticks = cpu() - start_cpu;
            assert!(ACTIVE.get().is_none());
            if let Some(h) = heap {
                assert!(h.allocations > 0 && h.frees > 0);
            }
            for c in &calls[..ops.len()] {
                assert_eq!(c.calls, FRAMES);
                assert!(c.request_bytes > 0 && c.response_bytes > 0);
            }
            totals.push(json!({"counted":counting,"wall_ns":wall.as_nanos(),
                "thread_cpu_100ns":ticks,"heap":heap,"operations":&calls[..ops.len()]}));
        }
        let output = json!({"workload":name,"frames":FRAMES,"warmup":WARMUP,"simulated_hz":60,
            "operation_names":ops,"passes":totals});
        println!("NATIVE_METRICS {output}");
    }
}
