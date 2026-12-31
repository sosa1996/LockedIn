//! Validate one still image, then decode it into an already-sized preview.
//! Profiles, camera metadata and animation frames are never requested.
#![forbid(unsafe_code)]
use image_webp::WebPDecoder;
use std::io::Cursor;

pub(crate) const MAX_BYTES: usize = 10_000_000;
pub(crate) const MAX_OUTPUT: usize = 1_600_000 * 4;

fn u32_at(bytes: &[u8], i: usize) -> Option<usize> {
    Some(u32::from_le_bytes(bytes.get(i..i + 4)?.try_into().ok()?) as usize)
}

fn size(w: usize, h: usize) -> Option<(usize, usize)> {
    (w > 0 && h > 0 && w <= 10_000 && h <= 10_000 && w * h <= 4_000_000).then_some((w, h))
}

// Inspect both the optional canvas and the actual image chunk before allowing
// the decoder to reserve a frame. RIFF lengths exclude their even-byte padding.
pub(crate) fn dimensions(data: &[u8]) -> Option<(usize, usize)> {
    if data.len() > MAX_BYTES
        || data.get(..4)? != b"RIFF"
        || data.get(8..12)? != b"WEBP"
        || u32_at(data, 4)? + 8 != data.len()
    {
        return None;
    }
    let (mut frame, mut canvas) = (None, None);
    let mut offset = 12;
    for _ in 0..64 {
        if offset == data.len() {
            break;
        }
        let name = data.get(offset..offset + 4)?;
        let len = u32_at(data, offset + 4)?;
        let start = offset + 8;
        let block = data.get(start..start + len)?;
        match name {
            b"VP8X" => {
                if offset != 12 || len != 10 || block[0] & 2 != 0 {
                    return None;
                }
                let w = 1 + (u32_at(block, 4)? & 0xff_ffff);
                let h = 1 + (u32_at(block, 6)? >> 8);
                canvas = Some(size(w, h)?);
            }
            b"VP8 " => {
                if frame.is_some() || block.get(3..6)? != [0x9d, 1, 0x2a] || block[0] & 1 != 0 {
                    return None;
                }
                let header = u32_at(block, 6)?;
                frame = Some(size(header & 0x3fff, (header >> 16) & 0x3fff)?);
            }
            b"VP8L" => {
                if frame.is_some() || *block.first()? != 0x2f {
                    return None;
                }
                let header = u32_at(block, 1)?;
                if header >> 29 != 0 {
                    return None;
                }
                frame = Some(size(1 + (header & 0x3fff), 1 + ((header >> 14) & 0x3fff))?);
            }
            b"ANIM" | b"ANMF" => return None,
            _ if offset == 12 => return None,
            _ => {}
        }
        offset = start + len + (len & 1);
    }
    if offset != data.len() || (canvas.is_some() && frame != canvas) {
        return None;
    }
    frame
}

pub(crate) fn render(data: &[u8], width: usize, height: usize, out: &mut [u8]) -> Option<()> {
    let (w, h) = dimensions(data)?;
    if width == 0
        || height == 0
        || width > w
        || height > h
        || width * height * 4 != out.len()
        || out.len() > MAX_OUTPUT
    {
        return None;
    }
    let mut decoder = WebPDecoder::new(Cursor::new(data)).ok()?;
    if decoder.is_animated() || decoder.dimensions() != (w as u32, h as u32) {
        return None;
    }
    decoder.set_memory_limit(32 * 1024 * 1024);
    let channels = if decoder.has_alpha() { 4 } else { 3 };
    let len = decoder.output_buffer_size()?;
    if len != w * h * channels {
        return None;
    }
    let mut raw = vec![0; len];
    decoder.read_image(&mut raw).ok()?;

    // Convert RGB(A) to WPF BGRA. When reducing an image, average the source
    // samples in each cell, weighting colors by alpha to avoid dark fringes.
    for (i, pixel) in out.chunks_exact_mut(4).enumerate() {
        let (x, y) = (i % width, i / width);
        let (x0, x1) = (x * w / width, (x + 1) * w / width);
        let (y0, y1) = (y * h / height, (y + 1) * h / height);
        let (mut r, mut g, mut b, mut a) = (0u64, 0u64, 0u64, 0u64);
        for row in y0..y1 {
            let span = &raw[(row * w + x0) * channels..(row * w + x1) * channels];
            for sample in span.chunks_exact(channels) {
                let alpha = if channels == 4 {
                    u64::from(sample[3])
                } else {
                    255
                };
                r += alpha * u64::from(sample[0]);
                g += alpha * u64::from(sample[1]);
                b += alpha * u64::from(sample[2]);
                a += alpha;
            }
        }
        if a == 0 {
            pixel.fill(0);
        } else {
            let count = ((x1 - x0) * (y1 - y0)) as u64;
            pixel.copy_from_slice(&[
                ((b + a / 2) / a) as u8,
                ((g + a / 2) / a) as u8,
                ((r + a / 2) / a) as u8,
                ((a + count / 2) / count) as u8,
            ]);
        }
    }
    Some(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use image_webp::{ColorType, EncoderParams, WebPEncoder};

    fn fixture(lossy: bool, extended: bool) -> Vec<u8> {
        let mut bytes = Vec::new();
        let mut enc = WebPEncoder::new(&mut bytes);
        let mut parameters = EncoderParams::default();
        parameters.use_lossy = lossy;
        enc.set_params(parameters);
        if extended {
            enc.set_exif_metadata(vec![1, 2, 3]);
        }
        enc.encode(
            &[21, 108, 179, 124].repeat(32 * 16),
            32,
            16,
            ColorType::Rgba8,
        )
        .unwrap();
        bytes
    }

    #[test]
    fn still_images_and_transparency() {
        for lossy in [false, true] {
            for metadata in [false, true] {
                let data = fixture(lossy, metadata);
                assert_eq!(dimensions(&data), Some((32, 16)));
                let mut output = [0u8; 64];
                assert!(render(&data, 8, 2, &mut output).is_some());
                assert!(
                    output
                        .chunks_exact(4)
                        .all(|p| p[3] == 124 && p[0] > p[1] && p[1] > p[2])
                );
                assert!(render(&data, 8, 3, &mut output).is_none());
                assert!(render(&data, 8, 17, &mut output).is_none());
            }
        }
    }

    #[test]
    fn reject_incomplete_or_animated_images_and_disagreeing_dimensions() {
        let original = fixture(false, true);
        for i in 0..original.len() {
            assert!(dimensions(&original[..i]).is_none());
        }
        let mut animation = original.clone();
        animation[20] |= 2;
        assert!(dimensions(&animation).is_none());
        let mut changed = original;
        changed[24] = 32;
        assert!(dimensions(&changed).is_none());
        assert_eq!(size(2_000, 2_000), Some((2_000, 2_000)));
        assert!(size(2_001, 2_000).is_none());
        assert!(size(10_001, 1).is_none());
    }
}
