use image::ColorType;
use image::codecs::jpeg::JpegEncoder;
use std::fs::File;
use std::io::Read;
use std::path::Path;
use zip::ZipArchive;

const NPY_MAGIC: &[u8; 6] = b"\x93NUMPY";

/// Parses a NumPy `.npy` v1/v2/v3 header and returns `(descr, shape, data_slice)`.
pub fn parse_npy_header(bytes: &[u8]) -> Result<(String, Vec<usize>, &[u8]), String> {
    if bytes.len() < 10 || &bytes[0..6] != NPY_MAGIC {
        return Err("Invalid .npy magic header.".into());
    }
    let major = bytes[6];
    let (header_len, data_start) = match major {
        1 => {
            let len = u16::from_le_bytes([bytes[8], bytes[9]]) as usize;
            (len, 10usize)
        }
        2 | 3 => {
            if bytes.len() < 12 {
                return Err("Truncated .npy v2/v3 header.".into());
            }
            let len = u32::from_le_bytes([bytes[8], bytes[9], bytes[10], bytes[11]]) as usize;
            (len, 12usize)
        }
        other => return Err(format!("Unsupported .npy version {other}.")),
    };
    let header_end = data_start
        .checked_add(header_len)
        .filter(|&end| end <= bytes.len())
        .ok_or_else(|| "Truncated .npy header dictionary.".to_string())?;
    let header = std::str::from_utf8(&bytes[data_start..header_end])
        .map_err(|_| "Invalid UTF-8 in .npy header.".to_string())?;

    if header.contains("'fortran_order': True") || header.contains("\"fortran_order\": True") {
        return Err("Fortran-ordered .npy arrays are not supported.".into());
    }

    let descr = extract_descr(header)?;
    let shape = extract_shape(header)?;
    Ok((descr, shape, &bytes[header_end..]))
}

fn extract_descr(header: &str) -> Result<String, String> {
    let key_idx = header
        .find("'descr'")
        .or_else(|| header.find("\"descr\""))
        .ok_or_else(|| "Missing 'descr' in .npy header.".to_string())?;
    let after_colon = header[key_idx..]
        .find(':')
        .map(|i| &header[key_idx + i + 1..])
        .ok_or_else(|| "Malformed 'descr' in .npy header.".to_string())?
        .trim_start();
    let quote = after_colon
        .chars()
        .next()
        .filter(|&c| c == '\'' || c == '"')
        .ok_or_else(|| "Missing quote for 'descr' in .npy header.".to_string())?;
    let rest = &after_colon[1..];
    let end = rest
        .find(quote)
        .ok_or_else(|| "Unterminated 'descr' in .npy header.".to_string())?;
    Ok(rest[..end].to_string())
}

fn extract_shape(header: &str) -> Result<Vec<usize>, String> {
    let key_idx = header
        .find("'shape'")
        .or_else(|| header.find("\"shape\""))
        .ok_or_else(|| "Missing 'shape' in .npy header.".to_string())?;
    let open = header[key_idx..]
        .find('(')
        .map(|i| key_idx + i + 1)
        .ok_or_else(|| "Missing '(' for 'shape' in .npy header.".to_string())?;
    let close = header[open..]
        .find(')')
        .map(|i| open + i)
        .ok_or_else(|| "Missing ')' for 'shape' in .npy header.".to_string())?;
    let inner = header[open..close].trim();
    if inner.is_empty() {
        return Ok(Vec::new());
    }
    let mut dims = Vec::new();
    for part in inner.split(',') {
        let p = part.trim();
        if p.is_empty() {
            continue;
        }
        let d = p
            .parse::<usize>()
            .map_err(|_| format!("Invalid shape dimension '{p}' in .npy header."))?;
        dims.push(d);
    }
    Ok(dims)
}

fn read_zip_entry(archive: &mut ZipArchive<File>, name: &str) -> Result<Vec<u8>, String> {
    let mut entry = archive
        .by_name(name)
        .map_err(|_| format!("frames.npz is missing '{name}'."))?;
    let mut buf = Vec::with_capacity(entry.size() as usize);
    entry
        .read_to_end(&mut buf)
        .map_err(|e| format!("Failed reading '{name}' from frames.npz: {e}"))?;
    Ok(buf)
}

fn parse_index_npy(bytes: &[u8]) -> Result<Vec<i64>, String> {
    let (descr, shape, data) = parse_npy_header(bytes)?;
    if shape.len() != 1 {
        return Err(format!("Expected 1D index.npy, got shape {shape:?}."));
    }
    let count = shape[0];
    match descr.as_str() {
        "<i8" | "i8" => {
            let need = count.checked_mul(8).ok_or("index.npy overflow")?;
            if data.len() < need {
                return Err("Truncated index.npy data.".into());
            }
            let mut out = Vec::with_capacity(count);
            for chunk in data[..need].chunks_exact(8) {
                out.push(i64::from_le_bytes(chunk.try_into().unwrap()));
            }
            Ok(out)
        }
        "<i4" | "i4" => {
            let need = count.checked_mul(4).ok_or("index.npy overflow")?;
            if data.len() < need {
                return Err("Truncated index.npy data.".into());
            }
            let mut out = Vec::with_capacity(count);
            for chunk in data[..need].chunks_exact(4) {
                out.push(i32::from_le_bytes(chunk.try_into().unwrap()) as i64);
            }
            Ok(out)
        }
        other => Err(format!("Unsupported index.npy dtype '{other}'.")),
    }
}

fn read_frames_header_from_zip(archive: &mut ZipArchive<File>) -> Result<(String, Vec<usize>), String> {
    let mut entry = archive
        .by_name("frames.npy")
        .map_err(|_| "frames.npz is missing 'frames.npy'.".to_string())?;
    let mut head = [0u8; 4096];
    let mut total = 0usize;
    while total < head.len() {
        let n = entry
            .read(&mut head[total..])
            .map_err(|e| format!("Failed reading frames.npy header: {e}"))?;
        if n == 0 {
            break;
        }
        total += n;
        if total >= 12 {
            let major = head[6];
            let need = match major {
                1 => 10usize.saturating_add(u16::from_le_bytes([head[8], head[9]]) as usize),
                2 | 3 => 12usize.saturating_add(
                    u32::from_le_bytes([head[8], head[9], head[10], head[11]]) as usize,
                ),
                _ => return Err(format!("Unsupported frames.npy version {major}.")),
            };
            if total >= need {
                let (descr, shape, _) = parse_npy_header(&head[..need])?;
                return Ok((descr, shape));
            }
        }
    }
    Err("Truncated or oversized frames.npy header.".into())
}

pub fn available_npz_offsets(npz_path: &Path, item_id: &str) -> Result<Vec<i32>, String> {
    let target_id = item_id
        .parse::<i64>()
        .map_err(|_| format!("Invalid numeric frame id '{item_id}'."))?;
    let file = File::open(npz_path).map_err(|e| format!("Failed opening frames.npz: {e}"))?;
    let mut archive = ZipArchive::new(file).map_err(|e| format!("Invalid frames.npz zip: {e}"))?;
    let index_bytes = read_zip_entry(&mut archive, "index.npy")?;
    let indices = parse_index_npy(&index_bytes)?;
    if !indices.contains(&target_id) {
        return Ok(Vec::new());
    }
    let (descr, shape) = read_frames_header_from_zip(&mut archive)?;
    if !matches!(descr.as_str(), "|u1" | "u1") {
        return Err(format!("Unsupported frames.npy dtype '{descr}'."));
    }
    match shape.as_slice() {
        [_n, t, _h, _w, 3] if *t >= 1 => Ok((-(*t as i32 - 1)..=0).collect()),
        [_n, _h, _w, 3] => Ok(vec![0]),
        other => Err(format!("Unsupported frames.npy shape {other:?}.")),
    }
}

pub fn extract_npz_frame_jpeg(
    npz_path: &Path,
    item_id: &str,
    offset: i32,
) -> Result<(Vec<u8>, u32, u32), String> {
    let target_id = item_id
        .parse::<i64>()
        .map_err(|_| format!("Invalid numeric frame id '{item_id}'."))?;
    let file = File::open(npz_path).map_err(|e| format!("Failed opening frames.npz: {e}"))?;
    let mut archive = ZipArchive::new(file).map_err(|e| format!("Invalid frames.npz zip: {e}"))?;

    let index_bytes = read_zip_entry(&mut archive, "index.npy")?;
    let indices = parse_index_npy(&index_bytes)?;
    let sample_idx = indices
        .iter()
        .position(|&x| x == target_id)
        .ok_or_else(|| format!("Frame '{item_id}' not found in frames.npz index."))?;

    let frames_bytes = read_zip_entry(&mut archive, "frames.npy")?;
    let (descr, shape, data) = parse_npy_header(&frames_bytes)?;
    if !matches!(descr.as_str(), "|u1" | "u1") {
        return Err(format!("Unsupported frames.npy dtype '{descr}'."));
    }

    let (n_samples, t_frames, height, width) = match shape.as_slice() {
        [n, t, h, w, 3] => (*n, *t, *h, *w),
        [n, h, w, 3] => (*n, 1usize, *h, *w),
        other => return Err(format!("Unsupported frames.npy shape {other:?}.")),
    };
    if sample_idx >= n_samples {
        return Err("Frame index out of bounds for frames.npy.".into());
    }
    if offset > 0 {
        return Err(format!("Unsupported positive frame offset {offset}."));
    }
    let back = offset.unsigned_abs() as usize;
    if back >= t_frames {
        return Err(format!(
            "Offset {offset} out of range for {t_frames}-frame sample."
        ));
    }
    let t_idx = t_frames - 1 - back;

    let frame_bytes = height
        .checked_mul(width)
        .and_then(|px| px.checked_mul(3))
        .ok_or("Frame byte size overflow")?;
    let sample_stride = t_frames
        .checked_mul(frame_bytes)
        .ok_or("Sample stride overflow")?;
    let start = sample_idx
        .checked_mul(sample_stride)
        .and_then(|s| s.checked_add(t_idx.checked_mul(frame_bytes)?))
        .ok_or("Frame slice offset overflow")?;
    let end = start.checked_add(frame_bytes).ok_or("Frame slice end overflow")?;
    if end > data.len() {
        return Err("Truncated frames.npy pixel data.".into());
    }
    let rgb = &data[start..end];

    let mut jpeg_buf = Vec::new();
    let mut encoder = JpegEncoder::new_with_quality(&mut jpeg_buf, 88);
    encoder
        .encode(rgb, width as u32, height as u32, ColorType::Rgb8.into())
        .map_err(|e| format!("JPEG encode failed: {e}"))?;
    Ok((jpeg_buf, width as u32, height as u32))
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::ImageFormat;
    use std::io::Write;
    use std::time::{SystemTime, UNIX_EPOCH};
    use zip::write::SimpleFileOptions;
    use zip::ZipWriter;

    fn build_npy_v1(descr: &str, shape: &[usize], payload: &[u8]) -> Vec<u8> {
        let shape_str = if shape.len() == 1 {
            format!("({},)", shape[0])
        } else {
            format!(
                "({})",
                shape
                    .iter()
                    .map(|d| d.to_string())
                    .collect::<Vec<_>>()
                    .join(", ")
            )
        };
        let mut dict = format!("{{'descr': '{descr}', 'fortran_order': False, 'shape': {shape_str}, }}");
        let pad = (16 - ((10 + dict.len() + 1) % 16)) % 16;
        dict.push_str(&" ".repeat(pad));
        dict.push('\n');
        let mut out = Vec::with_capacity(10 + dict.len() + payload.len());
        out.extend_from_slice(NPY_MAGIC);
        out.push(1);
        out.push(0);
        out.extend_from_slice(&(dict.len() as u16).to_le_bytes());
        out.extend_from_slice(dict.as_bytes());
        out.extend_from_slice(payload);
        out
    }

    #[test]
    fn extracts_temporal_rgb_frames_from_synthetic_npz() {
        let ts = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos();
        let path = std::env::temp_dir().join(format!("ar-npz-test-{ts}.npz"));

        // 2 samples x 3 frames x 8 x 8 x 3 RGB
        let mut idx_bytes = Vec::new();
        idx_bytes.extend_from_slice(&78i64.to_le_bytes());
        idx_bytes.extend_from_slice(&234i64.to_le_bytes());
        let index_npy = build_npy_v1("<i8", &[2], &idx_bytes);

        let colors: [[[u8; 3]; 3]; 2] = [
            [[250, 10, 10], [10, 250, 10], [10, 10, 250]],   // sample 78: -2=red, -1=green, 0=blue
            [[250, 250, 10], [10, 250, 250], [250, 10, 250]], // sample 234: -2=yellow, -1=cyan, 0=magenta
        ];
        let mut pixels = Vec::with_capacity(2 * 3 * 8 * 8 * 3);
        for s in &colors {
            for c in s {
                for _ in 0..(8 * 8) {
                    pixels.extend_from_slice(c);
                }
            }
        }
        let frames_npy = build_npy_v1("|u1", &[2, 3, 8, 8, 3], &pixels);

        {
            let f = File::create(&path).unwrap();
            let mut zw = ZipWriter::new(f);
            let opts = SimpleFileOptions::default().compression_method(zip::CompressionMethod::Deflated);
            zw.start_file("index.npy", opts).unwrap();
            zw.write_all(&index_npy).unwrap();
            zw.start_file("frames.npy", opts).unwrap();
            zw.write_all(&frames_npy).unwrap();
            zw.finish().unwrap();
        }

        assert_eq!(available_npz_offsets(&path, "78").unwrap(), vec![-2, -1, 0]);
        assert!(available_npz_offsets(&path, "999").unwrap().is_empty());

        for (offset, expected) in [(-2, [250u8, 10, 10]), (-1, [10, 250, 10]), (0, [10, 10, 250])] {
            let (jpeg, w, h) = extract_npz_frame_jpeg(&path, "78", offset).unwrap();
            assert_eq!((w, h), (8, 8));
            let decoded = image::load_from_memory_with_format(&jpeg, ImageFormat::Jpeg)
                .unwrap()
                .to_rgb8();
            let px = decoded.get_pixel(4, 4).0;
            for ch in 0..3 {
                assert!(
                    (px[ch] as i32 - expected[ch] as i32).abs() < 25,
                    "offset {offset} ch {ch}: got {px:?}, expected {expected:?}"
                );
            }
        }

        let _ = std::fs::remove_file(&path);
    }
}
