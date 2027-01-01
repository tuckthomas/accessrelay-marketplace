//! Standalone display providers. The controller policy, its settings and its
//! history are never opened by this entry point.
use super::{
    checked,
    live_v3::{INVALID, STALE},
    motion_v1::*,
};
use std::ffi::c_void;

pub trait Provider: Default + Send {
    const ID: &'static str;
    const LAYERS: &'static [&'static str];
    fn measure(&mut self, input: &GuideInput, bgra: &[u8], output: &mut GuideDrawing);
}

struct Observer<P> {
    provider: P,
    capture: i64,
}

unsafe extern "C" fn open<P: Provider>(slot: *mut *mut c_void) -> i32 {
    checked(|| {
        if slot.is_null() || !slot.is_aligned() {
            return Err(INVALID);
        }
        let instance = Box::new(Observer {
            provider: P::default(),
            capture: 0,
        });
        unsafe { slot.write(Box::into_raw(instance).cast()) };
        Ok(())
    })
}

unsafe extern "C" fn measure<P: Provider>(
    handle: *mut c_void,
    input: *const GuideInput,
    output: *mut GuideDrawing,
) -> i32 {
    checked(|| {
        let handle = handle.cast::<Observer<P>>();
        if handle.is_null()
            || !handle.is_aligned()
            || input.is_null()
            || !input.is_aligned()
            || output.is_null()
            || !output.is_aligned()
        {
            return Err(INVALID);
        }
        let instance = unsafe { &mut *handle };
        let q = unsafe { &*input };
        let bgra = unsafe { q.bgra()? };
        if q.mask >> P::LAYERS.len() != 0 {
            return Err(INVALID);
        }
        if q.capture <= instance.capture {
            return Err(STALE);
        }
        instance.capture = q.capture;
        let mut drawing = GuideDrawing::default();
        instance.provider.measure(q, bgra, &mut drawing);
        if !drawing.valid() {
            return Err(INVALID);
        }
        unsafe { output.write(drawing) };
        Ok(())
    })
}

unsafe extern "C" fn close<P: Provider>(handle: *mut c_void) {
    let _ = checked(|| {
        let ptr = handle.cast::<Observer<P>>();
        if !ptr.is_null() && ptr.is_aligned() {
            drop(unsafe { Box::from_raw(ptr) });
        }
        Ok(())
    });
}

/// # Safety
/// The host supplies an aligned, writable table of the declared size.
pub unsafe fn resolve<P: Provider>(version: u32, bytes: usize, api: *mut GuideApi) -> i32 {
    checked(|| {
        if version != GUIDE_VERSION
            || bytes != size_of::<GuideApi>()
            || api.is_null()
            || !api.is_aligned()
            || !(1..=8).contains(&P::LAYERS.len())
            || P::ID.is_empty()
        {
            return Err(INVALID);
        }
        let mut table = GuideApi {
            version,
            input_size: size_of::<GuideInput>() as u32,
            output_size: size_of::<GuideDrawing>() as u32,
            layer_count: P::LAYERS.len() as u32,
            open: Some(open::<P>),
            measure: Some(measure::<P>),
            close: Some(close::<P>),
            ..Default::default()
        };
        table.identity.put(P::ID)?;
        for (index, key) in P::LAYERS.iter().enumerate() {
            if key.is_empty() || P::LAYERS[..index].contains(key) {
                return Err(INVALID);
            }
            table.layers[index].put(key)?;
        }
        unsafe { api.write(table) };
        Ok(())
    })
}

#[macro_export]
macro_rules! export_guides {
    ($ty:ty) => {
        /// # Safety
        /// Called by Studio with a writable, aligned guides table.
        #[unsafe(no_mangle)]
        pub unsafe extern "C" fn ar_guides_v1(
            version: u32,
            bytes: usize,
            api: *mut $crate::motion_v1::GuideApi,
        ) -> i32 {
            unsafe { $crate::guides::resolve::<$ty>(version, bytes, api) }
        }
    };
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::live_v3::Span;

    #[derive(Default)]
    struct TestObserver;
    impl Provider for TestObserver {
        const ID: &'static str = "sample";
        const LAYERS: &'static [&'static str] = &["line"];
        fn measure(&mut self, _: &GuideInput, pixels: &[u8], d: &mut GuideDrawing) {
            d.count = 1;
            d.paths[0].end = if pixels[0] == 0 { 2 } else { 129 };
        }
    }

    #[test]
    fn read_only_contract_rejects_stale_malformed_and_unknown_layers() {
        let mut api = GuideApi::default();
        let bytes = size_of::<GuideApi>();
        unsafe {
            assert_eq!(
                resolve::<TestObserver>(GUIDE_VERSION, bytes - 1, &mut api),
                INVALID
            );
            assert_eq!(resolve::<TestObserver>(GUIDE_VERSION, bytes, &mut api), 0);
            let mut session = std::ptr::null_mut();
            assert_eq!(api.open.unwrap()(&mut session), 0);
            let measure = api.measure.unwrap();
            let mut d = GuideDrawing::default();
            let bgra = [0u8; 16];
            let mut q = GuideInput {
                pixels: Span::of(&bgra),
                capture: 10,
                now: 20,
                frequency: 1000,
                width: 2,
                height: 2,
                stride: 8,
                mask: 1,
            };
            assert_eq!(measure(session, &q, &mut d), 0);
            assert_eq!(d.count, 1);
            assert_eq!(measure(session, &q, &mut d), STALE);
            q.capture = 11;
            q.mask = 2;
            assert_eq!(measure(session, &q, &mut d), INVALID);
            q.mask = 1;
            q.stride = 7;
            assert_eq!(measure(session, &q, &mut d), INVALID);
            q.stride = 8;
            let bad = [1u8; 16];
            q.pixels = Span::of(&bad);
            assert_eq!(measure(session, &q, &mut d), INVALID);
            api.close.unwrap()(session);
        }
    }
}
