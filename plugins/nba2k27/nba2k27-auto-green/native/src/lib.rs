#![recursion_limit = "512"]
use serde_json::Value;
use std::sync::{Arc, Mutex};
pub type Evidence = Arc<Mutex<Value>>;
/// Native contract 38. Field order follows VisionBandAnalysis in the Studio SDK.
#[derive(Default)]
pub struct BandSettings {
    pub filter: [f32; 7],
    pub border: Option<[f32; 11]>,
    pub contrast: Option<[f32; 10]>,
    pub fill: Option<[f32; 9]>,
    pub edges: Option<[f32; 4]>,
}
type Measure = extern "C" fn(*const f64, i32, *const f32, i32, *const f32, i32, *mut i32) -> i32;
#[cfg(test)]
type MockBands = fn(&[[f64; 6]], &[f32], &BandSettings, &mut [[i32; 4]]) -> bool;
pub struct Frame<'a> {
    pub width: usize,
    pub height: usize,
    pub stride: usize,
    pub pixels: &'a [u8],
    pub mask: &'a [u32],
    // Tile pixels are populated lazily by Studio. No shared Rust slice may
    // alias that changing storage, and no pointer survives the observation.
    storage: *const u8,
    tiles: *const u8,
    ensure: Option<extern "C" fn(i32) -> i32>,
    queue_region: Option<extern "C" fn(i32, i32, i32, i32)>,
    measure: Option<Measure>,
    #[cfg(test)]
    pub mock_bands: Option<MockBands>,
}
impl Frame<'_> {
    pub fn queue(&self, left: i32, top: i32, right: i32, bottom: i32) {
        if let Some(queue) = self.queue_region {
            queue(left, top, right, bottom)
        }
    }
    #[inline]
    pub fn pixel(&self, x: usize, y: usize) -> u32 {
        if x >= self.width || y >= self.height {
            return 0;
        }
        let offset = y * self.stride + 4 * x;
        if let Some(ensure) = self.ensure {
            let index = (y >> 6) * self.width.div_ceil(64) + (x >> 6);
            // SAFETY: Image::view checks both lengths. Studio pins these
            // buffers until return and updates them on this thread only.
            unsafe {
                let state = self.tiles.add(index);
                if state.read() != 3 && (ensure(index as i32) != 1 || state.read() != 3) {
                    return 0;
                }
                return self
                    .storage
                    .add(offset)
                    .cast::<u32>()
                    .read_unaligned()
                    .to_le();
            }
        }
        u32::from_le_bytes(self.pixels[offset..offset + 4].try_into().unwrap())
    }

    pub fn has_bands(&self) -> bool {
        #[cfg(test)]
        if self.mock_bands.is_some() {
            return true;
        }
        self.measure.is_some()
    }

    pub fn bands(
        &self,
        curves: &[[f64; 6]],
        samples: &[f32],
        rules: &BandSettings,
        results: &mut [[i32; 4]],
    ) -> bool {
        if curves.is_empty()
            || curves.len() > 4096
            || results.len() < curves.len()
            || samples.len() > 32
        {
            return false;
        }
        #[cfg(test)]
        if let Some(mock) = self.mock_bands {
            return mock(curves, samples, rules, results);
        }
        let Some(measure) = self.measure else {
            return false;
        };
        let mut p = [0f32; 41];
        p[..7].copy_from_slice(&rules.filter);
        let mut flags = 0;
        if let Some(border) = rules.border {
            p[7..18].copy_from_slice(&border);
            flags |= 1;
        }
        if let Some(contrast) = rules.contrast {
            p[18..28].copy_from_slice(&contrast);
            flags |= 2;
        }
        if let Some(fill) = rules.fill {
            p[28..37].copy_from_slice(&fill);
            flags |= 4;
        }
        if let Some(edges) = rules.edges {
            p[37..41].copy_from_slice(&edges);
            flags |= 8;
        }
        measure(
            curves.as_ptr().cast(),
            curves.len() as i32,
            samples.as_ptr(),
            samples.len() as i32,
            p.as_ptr(),
            flags,
            results.as_mut_ptr().cast(),
        ) == 1
    }
    pub fn bgra(width: usize, height: usize, stride: usize, pixels: &[u8]) -> Frame<'_> {
        Frame {
            width,
            height,
            stride,
            pixels,
            mask: &[],
            storage: std::ptr::null(),
            tiles: std::ptr::null(),
            ensure: None,
            queue_region: None,
            measure: None,
            #[cfg(test)]
            mock_bands: None,
        }
    }
}

mod abi;
mod live_v3;
mod signal;
mod feedback;
mod predictor;
mod profiles;
