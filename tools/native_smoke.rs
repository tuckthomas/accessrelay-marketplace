//! Invoke via tools/native_smoke.py. The driver supplies the paired Studio
//! interfaces and exact verified copies of the local native DLLs. This
//! process never opens a Studio runtime, game, network connection or device.
#![allow(dead_code)]
mod live_v3;
mod motion_v1;
use live_v3 as v;
use motion_v1 as p;
use std::{
    env,
    ffi::{CStr, c_char, c_void},
    fs,
    os::windows::ffi::OsStrExt,
    ptr::{null, null_mut},
};

#[link(name = "kernel32")]
unsafe extern "system" {
    fn LoadLibraryExW(name: *const u16, file: isize, flags: u32) -> isize;
    fn GetProcAddress(module: isize, name: *const c_char) -> *const c_void;
    fn GetModuleHandleW(name: *const u16) -> isize;
    fn GetModuleHandleExW(flags: u32, address: *const u16, module: *mut isize) -> i32;
    fn FreeLibrary(module: isize) -> i32;
}
struct Library(isize);
impl Library {
    fn mapped(id: &str) -> isize {
        let path = env::current_dir().unwrap().join(format!("{id}.dll"));
        let name: Vec<u16> = path.as_os_str().encode_wide().chain([0]).collect();
        unsafe { GetModuleHandleW(name.as_ptr()) }
    }
    fn load(id: &str) -> Self {
        let path = env::current_dir().unwrap().join(format!("{id}.dll"));
        let bytes = fs::metadata(&path).unwrap().len();
        assert!((1..=16 * 1024 * 1024).contains(&bytes));
        let utf16: Vec<u16> = path.as_os_str().encode_wide().chain([0]).collect();
        let module = unsafe { LoadLibraryExW(utf16.as_ptr(), 0, 0x900) };
        assert_ne!(module, 0, "{id} {}", std::io::Error::last_os_error());
        assert_eq!(Self::mapped(id), module);
        println!("LOADED {id} {bytes} bytes");
        Self(module)
    }
    /// # Safety
    /// T must be the ABI of the named export. Keep the library loaded until
    /// every returned pointer and session has been retired.
    unsafe fn symbol<T: Copy>(&self, name: &CStr) -> T {
        let pointer = unsafe { GetProcAddress(self.0, name.as_ptr()) };
        assert!(!pointer.is_null(), "missing export {name:?}");
        assert_eq!(size_of::<T>(), size_of::<usize>());
        unsafe { std::mem::transmute_copy(&pointer) }
    }
}
impl Drop for Library {
    fn drop(&mut self) {
        assert_ne!(unsafe { FreeLibrary(self.0) }, 0);
    }
}
const W: u32 = 640;
const H: u32 = 360;
fn sample(pixels: &[u8]) -> v::Request {
    v::Request {
        generation: 1,
        sequence: 1,
        capture: 1000,
        op: v::SCENE,
        width: W,
        height: H,
        source_width: W,
        source_height: H,
        stride: W * 4,
        pixels: v::Span::of(pixels),
        region: v::Region::FULL,
        pose_capture: 1000,
        context: v::Context {
            flags: v::HAS_POSE,
            ..Default::default()
        },
        ..Default::default()
    }
}
fn guides(lib: &Library, pixels: Option<&[u8]>) {
    let get: p::ResolveGuides = unsafe { lib.symbol(c"ar_guides_v1") };
    let mut api = p::GuideApi::default();
    let size = size_of::<p::GuideApi>();
    assert_ne!(unsafe { get(p::GUIDE_VERSION - 1, size, &mut api) }, 0);
    assert_ne!(unsafe { get(p::GUIDE_VERSION, size - 1, &mut api) }, 0);
    assert!(api.open.is_none());
    assert_eq!(unsafe { get(p::GUIDE_VERSION, size, &mut api) }, 0);
    assert_eq!(api.version, p::GUIDE_VERSION);
    assert_eq!(api.input_size as usize, size_of::<p::GuideInput>());
    assert_eq!(api.output_size as usize, size_of::<p::GuideDrawing>());
    assert_eq!(api.identity.read(), Ok("nba2k27-autopilot"));
    assert_eq!(api.layer_count, 3);
    for (i, key) in ["showPaint", "showThreePoint", "showMidRange"]
        .iter()
        .enumerate()
    {
        assert_eq!(api.layers[i].read(), Ok(*key));
    }
    let mut handle = null_mut();
    assert_eq!(unsafe { api.open.unwrap()(&mut handle) }, 0);
    assert!(!handle.is_null());
    let Some(pixels) = pixels else {
        assert!(api.measure.is_some());
        unsafe { api.close.unwrap()(handle) };
        println!("PASS display ABI, layers, open and close");
        return;
    };
    let input = p::GuideInput {
        pixels: v::Span::of(pixels),
        capture: 1000,
        now: 1001,
        frequency: 1000,
        width: W,
        height: H,
        stride: W * 4,
        mask: 7,
    };
    let mut output = p::GuideDrawing::default();
    assert_eq!(
        unsafe { api.measure.unwrap()(handle, &input, &mut output) },
        0
    );
    assert!(output.valid());
    assert_eq!(output.count, 0);
    assert_eq!(
        unsafe { api.measure.unwrap()(handle, &input, &mut output) },
        v::STALE
    );
    unsafe { api.close.unwrap()(handle) };
    println!(
        "PASS guide v{:08x} layout, layers, blank image, duplicate rejected, close",
        api.version
    );
}
fn assert_idle(result: &p::Decision) {
    assert_eq!(
        result.flags & (p::ACTIVE | p::TRIGGER | p::HAS_SIGNAL | p::SPRINT),
        0
    );
    assert_eq!(
        (result.x, result.y, result.right_x, result.right_y),
        (0., 0., 0, 0)
    );
    assert_eq!(
        (
            result.button,
            result.action.index,
            result.pulse,
            result.left_trigger
        ),
        (0, 0, 0, 0)
    );
}

fn policy(id: &str, role: u32, settings: &str, pixels: Option<&[u8]>) {
    let lib = Library::load(id);
    let get: p::Resolve = unsafe { lib.symbol(c"ar_policy_v1") };
    let mut api = p::Api::default();
    let size = size_of::<p::Api>();
    assert_ne!(unsafe { get(p::VERSION - 1, size, &mut api) }, 0);
    assert_ne!(unsafe { get(p::VERSION, size - 1, &mut api) }, 0);
    assert!(api.open.is_none());
    assert_eq!(unsafe { get(p::VERSION, size, &mut api) }, 0);
    assert_eq!(api.version, p::VERSION);
    assert_eq!(api.request_size as usize, size_of::<p::Input>());
    assert_eq!(api.response_size as usize, size_of::<p::Decision>());
    assert_eq!(api.info_size as usize, size_of::<p::Info>());
    let mut info = p::Info::default();
    let mut handle = null_mut();
    let open = api.open.unwrap();
    let config = format!(r#"{{"id":"{id}","settings":{settings},"role":{role},"actions":[]}}"#);
    let bad = config.replace(id, "wrong-policy");
    assert_ne!(
        unsafe { open(bad.as_ptr(), bad.len(), &mut info, &mut handle) },
        0
    );
    assert!(handle.is_null());
    assert_eq!(
        unsafe { open(config.as_ptr(), config.len(), &mut info, &mut handle) },
        0
    );
    assert!(!handle.is_null());
    assert_eq!(info.identity.read(), Ok(id));
    assert!(info.valid(role));
    let Some(pixels) = pixels else {
        assert!(api.observe.is_some());
        unsafe { api.close.unwrap()(handle) };
        if role == p::PILOT {
            guides(&lib, None);
        }
        println!(
            "PASS {id} motion v{:08x} role={role}, identity, open and close",
            api.version
        );
        return;
    };
    // A black picture without HUD evidence or poses must not send an action.
    let mut req = p::Input {
        frame: sample(pixels),
        epoch: 1,
        revision: 1,
        frequency: 1000,
        owner: p::Owner {
            id: 1,
            since: 900,
            role,
            ..Default::default()
        },
        ..Default::default()
    };
    let observe = api.observe.unwrap();
    let mut result = p::Decision::default();
    assert_eq!(unsafe { observe(handle, &req, &mut result) }, 0);
    assert!(result.valid(&req, &info));
    assert_idle(&result);
    assert_eq!(unsafe { observe(handle, &req, &mut result) }, v::STALE);
    req.frame.sequence += 1;
    req.frame.capture += 33;
    req.frame.pose_capture = req.frame.capture;
    assert_eq!(unsafe { observe(handle, &req, &mut result) }, 0);
    assert!(result.valid(&req, &info));
    assert_idle(&result);
    if role == p::PILOT {
        assert_eq!(result.progress, [4, 2, 12, 8]);
        assert_ne!(result.flags & p::PROGRESS, 0);
        // Delayed evidence of an online mode must still stop a pilot.
        let mut line = v::Line {
            bounds: v::Region::FULL,
            confidence: 0.95,
            ..Default::default()
        };
        line.text.put("THE REC").unwrap();
        let lines = [line];
        req.frame.sequence += 1;
        req.frame.capture = 3001;
        req.frame.pose_capture = 3001;
        req.frame.context.flags |= v::HAS_TEXT;
        req.frame.lines = v::Span::of(&lines);
        req.hud_capture = 1000;
        req.line_ends[..info.hud_count as usize].fill(1);
        assert_eq!(unsafe { observe(handle, &req, &mut result) }, 0);
        assert!(result.valid(&req, &info));
        assert_ne!(result.flags & p::STOP, 0);
        assert_idle(&result);
        assert_eq!(result.flags & p::OFFLINE, 0);
        assert!(result.message.read().unwrap().contains("Online mode"));
        assert_eq!(result.progress, [4, 2, 12, 8]);
        println!("PASS synthetic online marker veto with retained progress");
    }
    unsafe { api.close.unwrap()(handle) };
    println!(
        "PASS {id} motion v{:08x} size={}/{}/{} role={} identity, two ticks, duplicate rejected, close",
        api.version, api.info_size, api.request_size, api.response_size, role
    );
    if role == p::PILOT {
        guides(&lib, Some(pixels));
    }
}

#[repr(C)]
struct Response {
    session: *mut c_void,
    data: *mut u8,
    len: usize,
}
type Call = unsafe extern "C" fn(
    *mut c_void,
    *const c_char,
    *const u8,
    usize,
    *const c_void,
    *mut Response,
) -> i32;
type Free = unsafe extern "C" fn(*mut u8, usize);
type Close = unsafe extern "C" fn(*mut c_void);
fn vision(pixels: Option<&[u8]>, pass: usize) {
    let lib = Library::load("nba2k27-auto-green");
    let get: v::Resolve = unsafe { lib.symbol(c"ar_vision_provider_v3") };
    let mut api = v::Api::default();
    let size = size_of::<v::Layout>();
    let mut layout = v::Layout::CURRENT;
    layout.version -= 1;
    assert_eq!(unsafe { get(&layout, size, &mut api) }, v::INCOMPATIBLE);
    assert_eq!(
        unsafe { get(&v::Layout::CURRENT, size - 1, &mut api) },
        v::INCOMPATIBLE
    );
    assert!(api.call.is_none());
    assert_eq!(unsafe { get(&v::Layout::CURRENT, size, &mut api) }, 0);
    assert_eq!(api.layout, v::Layout::CURRENT);
    assert_eq!(
        api.capabilities,
        v::PREDICT | v::GAP | v::TRACK | v::PLAN | v::SEARCH | v::SCENE | v::RESET | v::POLICY
    );
    assert!(api.policy.is_some() && api.call.is_some() && api.close.is_some());
    assert_eq!(api.reserved, 0);
    let call: Call = unsafe { lib.symbol(c"ar_vision_call_v2") };
    let free: Free = unsafe { lib.symbol(c"ar_vision_free_v2") };
    let close: Close = unsafe { lib.symbol(c"ar_vision_close_v2") };
    let request = |root: *mut c_void, op: &CStr, args: &str| {
        let mut r = Response {
            session: null_mut(),
            data: null_mut(),
            len: 0,
        };
        let rc = unsafe { call(root, op.as_ptr(), args.as_ptr(), args.len(), null(), &mut r) };
        let body = if r.data.is_null() {
            String::new()
        } else {
            assert!(r.len < 16 * 1024 * 1024);
            let body =
                String::from_utf8_lossy(unsafe { std::slice::from_raw_parts(r.data, r.len) })
                    .into_owned();
            unsafe { free(r.data, r.len) };
            body
        };
        assert_eq!(rc, 0, "operation {:?} failed: {body}", op);
        (r.session, body)
    };
    let root = env::current_dir()
        .unwrap()
        .join(format!("synthetic-profile-{pass}"));
    fs::create_dir(&root).unwrap();
    let base = root.to_str().unwrap().replace('\\', "/");
    let ctx = format!(
        r#"{{"packageDirectory":"{base}","appDirectory":"{base}","profileDirectory":"{base}","defaultProfileDirectory":"{base}","dataDirectory":"{base}","ticksPerSecond":1000}}"#
    );
    let (root, _) = request(null_mut(), c"$open", &ctx);
    assert!(!root.is_null());
    let (_, info) = request(root, c"info", "{}");
    assert!(info.contains(r#""id":"nba2k27-auto-green""#));
    let (_, saved) = request(
        root,
        c"saveProfile",
        r#"{"profile":{"heightInches":78,"wingspanInches":82,"shotSpeed":3,"release1Percent":60,"usesShotMeter":true,"threePointRating":85,"nickname":"Fixture","position":"PG","gamertag":"Synthetic","meterReleaseType":"Push","base":"A","upperRelease1":"B","upperRelease2":"C"}}"#,
    );
    let id = saved
        .split(r#""selectedId":""#)
        .nth(1)
        .unwrap()
        .split('"')
        .next()
        .unwrap();
    assert_eq!(id.len(), 36);
    let cfg = format!(r#"{{"id":"{id}","settings":{{}}}}"#);
    let mut scene = null_mut();
    assert_eq!(
        unsafe { api.open.unwrap()(root, cfg.as_ptr(), cfg.len(), 1, v::SCENE, &mut scene) },
        0
    );
    assert!(!scene.is_null());
    let Some(pixels) = pixels else {
        // Mirror Studio's native worker. The checked resolver supplies a
        // separate module reference, so V2 may close before the V3 child.
        let mut module = 0;
        const FROM_ADDRESS: u32 = 4;
        assert_ne!(
            unsafe {
                GetModuleHandleExW(FROM_ADDRESS, get as *const () as *const u16, &mut module)
            },
            0
        );
        assert_eq!(module, lib.0);
        let worker = Library(module);
        unsafe { close(root) };
        drop(lib);
        assert_eq!(Library::mapped("nba2k27-auto-green"), worker.0);
        unsafe { api.close.unwrap()(scene) };
        drop(worker);
        println!("PASS Auto-Green V2 root release, V3 export pin, child close and unpin");
        return;
    };
    let mut tracks = [v::Tracked::default(); v::MAX_TRACKS];
    let mut polygon = [v::Point::default(); v::MAX_POLYGON];
    let buffers = v::Buffers {
        tracks: tracks.as_mut_ptr(),
        track_capacity: tracks.len(),
        polygon: polygon.as_mut_ptr(),
        polygon_capacity: polygon.len(),
    };
    let mut input = sample(pixels);
    let mut reply = v::Reply::default();
    let tick = api.call.unwrap();
    assert_eq!(unsafe { tick(scene, &input, &mut reply, &buffers) }, 0);
    reply.validate(&input, &tracks, &polygon).unwrap();
    assert_eq!(
        unsafe { tick(scene, &input, &mut reply, &buffers) },
        v::STALE
    );
    input.capture += 33;
    input.pose_capture += 33;
    input.sequence += 1;
    assert_eq!(unsafe { tick(scene, &input, &mut reply, &buffers) }, 0);
    reply.validate(&input, &tracks, &polygon).unwrap();
    input.op = v::RESET;
    input.pixels = v::Span::default();
    assert_eq!(unsafe { tick(scene, &input, &mut reply, &buffers) }, 0);
    reply.validate(&input, &tracks, &polygon).unwrap();
    unsafe {
        api.close.unwrap()(scene);
        close(root)
    };
    println!(
        "PASS Auto-Green v2 isolated profile, live v{:08x} layout, two scene ticks, duplicate rejected, reset, close",
        api.layout.version
    );
}
fn main() {
    let args: Vec<_> = env::args().skip(1).collect();
    let abi_only = match args.as_slice() {
        [] => false,
        [flag] if flag == "--abi-only" => true,
        _ => panic!("expected no arguments or --abi-only"),
    };
    let pixels = (!abi_only).then(|| vec![0u8; (W * H * 4) as usize]);
    for pass in 1..=if abi_only { 2 } else { 1 } {
        for (id, role, settings) in [
            ("gta-vi-deadeye", p::HOLD, r#"{"control":"LeftTrigger"}"#),
            (
                "gta-vi-legwork",
                p::HOLD,
                r#"{"control":"LeftTrigger","strength":65,"radius":16,"shotsPerTarget":2}"#,
            ),
            ("nba2k27-dribble-moves", p::SIGNAL, "{}"),
            ("nba2k27-lockdown-defender", p::HOLD, "{}"),
            (
                "nba2k27-autopilot",
                p::PILOT,
                r#"{"creation":{},"movementSettings":{},"gameMode":"street-kings","shotSelection":"sequential","midRangeDone":4,"threePointDone":2,"midRangeTarget":12,"threePointTarget":8}"#,
            ),
        ] {
            policy(id, role, settings, pixels.as_deref());
            assert_eq!(Library::mapped(id), 0, "{id} still mapped");
        }
        vision(pixels.as_deref(), pass);
        assert_eq!(Library::mapped("nba2k27-auto-green"), 0, "V3 still mapped");
        println!("PASS all six modules unloaded after pass {pass}");
    }
    println!("PASS all six release DLLs");
}
