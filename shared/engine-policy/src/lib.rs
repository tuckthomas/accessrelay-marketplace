//! SDK used only by the native companions of managed setup/UI packs.
pub mod goals;
pub mod guides;
pub mod live_v3;
pub mod motion_v1;
pub use serde_json;
pub mod prelude {
    pub use super::{
        Config, Policy, export_policy,
        live_v3::{Detection, INVALID, Line, Person, Point, Region, View},
        motion_v1::*,
    };
    pub use serde_json::Value;
}
use live_v3::{FAULT, INVALID, STALE, View};
use motion_v1::*;
use std::ffi::c_void;

pub struct Config {
    pub role: u32,
    pub settings: serde_json::Value,
    pub actions: Vec<String>,
}
impl Config {
    pub fn action(&self, key: &str) -> Option<u32> {
        self.actions
            .iter()
            .position(|s| s == key)
            .map(|i| i as u32 + 1)
    }
}
pub trait Policy: Send + Sized {
    const ID: &'static str;
    fn open(config: &Config, info: &mut Info) -> Result<Self, i32>;
    fn reset(&mut self);
    fn observe(&mut self, q: &Input, v: &View<'_>, d: &mut Decision) -> Result<(), i32>;
}
struct Session<P> {
    policy: P,
    info: Info,
    generation: i64,
    epoch: u64,
    revision: u64,
    owner: u64,
    capture: i64,
    sequence: i64,
    failed: bool,
}
fn checked(f: impl FnOnce() -> Result<(), i32>) -> i32 {
    match std::panic::catch_unwind(std::panic::AssertUnwindSafe(f)) {
        Ok(Ok(())) => 0,
        Ok(Err(e)) if e < 0 => e,
        _ => FAULT,
    }
}
unsafe extern "C" fn open<P: Policy>(
    bytes: *const u8,
    len: usize,
    info: *mut Info,
    slot: *mut *mut c_void,
) -> i32 {
    checked(|| {
        if bytes.is_null()
            || !(1..=1_048_576).contains(&len)
            || info.is_null()
            || !info.is_aligned()
            || slot.is_null()
            || !slot.is_aligned()
        {
            return Err(INVALID);
        }
        unsafe { slot.write(std::ptr::null_mut()) };
        let mut json: serde_json::Value =
            serde_json::from_slice(unsafe { std::slice::from_raw_parts(bytes, len) })
                .map_err(|_| INVALID)?;
        let role = json["role"]
            .as_u64()
            .and_then(|v| u32::try_from(v).ok())
            .ok_or(INVALID)?;
        if json["id"].as_str() != Some(P::ID) || !json["settings"].is_object() {
            return Err(INVALID);
        }
        let actions: Vec<String> =
            serde_json::from_value(json["actions"].take()).map_err(|_| INVALID)?;
        if actions.len() > 128
            || actions
                .iter()
                .enumerate()
                .any(|(i, s)| s.is_empty() || s.len() > 128 || actions[..i].contains(s))
        {
            return Err(INVALID);
        }
        let config = Config {
            role,
            actions,
            settings: json["settings"].take(),
        };
        let mut details = Info {
            area: live_v3::Region::FULL,
            ..Default::default()
        };
        details.identity.put(P::ID)?;
        let policy = P::open(&config, &mut details)?;
        if !details.valid(role) {
            return Err(INVALID);
        }
        let p = Box::new(Session {
            policy,
            info: details,
            generation: 0,
            epoch: 0,
            revision: 0,
            owner: 0,
            capture: 0,
            sequence: -1,
            failed: false,
        });
        unsafe {
            info.write(details);
            slot.write(Box::into_raw(p).cast());
        }
        Ok(())
    })
}
unsafe extern "C" fn observe<P: Policy>(
    p: *mut c_void,
    input: *const Input,
    output: *mut Decision,
) -> i32 {
    checked(|| {
        let ptr = p.cast::<Session<P>>();
        if ptr.is_null()
            || !ptr.is_aligned()
            || input.is_null()
            || !input.is_aligned()
            || output.is_null()
            || !output.is_aligned()
        {
            return Err(INVALID);
        }
        let s = unsafe { &mut *ptr };
        let q = unsafe { &*input };
        let v = unsafe { q.validate(&s.info)? };
        if s.failed {
            return Err(FAULT);
        }
        if (s.generation != 0 && s.generation != q.frame.generation)
            || q.epoch < s.epoch
            || q.revision < s.revision
            || (q.epoch == s.epoch && q.owner.id < s.owner)
            || (q.epoch == s.epoch
                && q.revision == s.revision
                && (q.frame.capture <= s.capture || q.frame.sequence <= s.sequence))
        {
            return Err(STALE);
        }
        s.failed = true;
        if s.owner != q.owner.id || s.epoch != q.epoch || s.revision != q.revision {
            s.policy.reset();
        }
        s.generation = q.frame.generation;
        s.epoch = q.epoch;
        s.owner = q.owner.id;
        s.revision = q.revision;
        s.capture = q.frame.capture;
        s.sequence = q.frame.sequence;
        let mut result = Decision::default();
        s.policy.observe(q, &v, &mut result)?;
        result.stamp(q);
        if !result.valid(q, &s.info) {
            return Err(INVALID);
        }
        unsafe {
            output.write(result);
        }
        s.failed = false;
        Ok(())
    })
}
unsafe extern "C" fn close<P: Policy>(ptr: *mut c_void) {
    let _ = checked(|| {
        if !ptr.is_null() {
            drop(unsafe { Box::from_raw(ptr.cast::<Session<P>>()) });
        }
        Ok(())
    });
}
/// # Safety
/// The host supplies writable, aligned space for the entire versioned table.
pub unsafe fn resolve<P: Policy>(version: u32, bytes: usize, api: *mut Api) -> i32 {
    if version != VERSION || bytes != size_of::<Api>() || api.is_null() || !api.is_aligned() {
        return INVALID;
    }
    unsafe {
        api.write(Api {
            version,
            request_size: size_of::<Input>() as u32,
            response_size: size_of::<Decision>() as u32,
            info_size: size_of::<Info>() as u32,
            open: Some(open::<P>),
            observe: Some(observe::<P>),
            close: Some(close::<P>),
        })
    }
    0
}
#[macro_export]
macro_rules! export_policy {
    ($ty:ty) => {
        /// # Safety
        /// Call only from the Studio host with a valid table destination.
        #[unsafe(no_mangle)]
        pub unsafe extern "C" fn ar_policy_v1(
            version: u32,
            len: usize,
            api: *mut $crate::motion_v1::Api,
        ) -> i32 {
            unsafe { $crate::resolve::<$ty>(version, len, api) }
        }

        // Every exporting companion must negotiate the same response layout,
        // including those which have no optional display record of their own.
        #[cfg(test)]
        mod exported_policy_layout {
            use $crate::motion_v1::{Api, Decision, VERSION};
            #[test]
            fn rejects_older_decisions_before_opening_the_plugin() {
                let mut table = Api::default();
                let bytes = size_of::<Api>();
                assert_ne!(
                    unsafe { super::ar_policy_v1(VERSION - 1, bytes, &mut table) },
                    0
                );
                assert_eq!(
                    unsafe { super::ar_policy_v1(VERSION, bytes, &mut table) },
                    0
                );
                assert_eq!(table.response_size as usize, size_of::<Decision>());
            }
        }
    };
}
