//! Narrow, synchronous C ABI for LockedIn. No callback, I/O, global mutable state
//! or ownership transfer. Only this module may construct slices from caller data.
#![deny(unsafe_op_in_unsafe_fn)]
mod imap;
mod text;

use std::{panic::catch_unwind, slice};
use text::{Mode, normalize};

#[unsafe(no_mangle)]
pub extern "C" fn lockedin_abi() -> u32 {
    1
}

/// Return a UTF-16 length, or -1 for invalid arguments or panic.
///
/// # Safety
/// Nonempty source and output must be pinned, initialized, disjoint and valid
/// for the given counts of u16 elements until return. No pointers are retained.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lockedin_text(
    mode: u32,
    src: *const u16,
    len: usize,
    dst: *mut u16,
    capacity: usize,
) -> i32 {
    if len == 0 {
        return 0;
    }
    if len > 2_000_000
        || capacity < len
        || src.is_null()
        || dst.is_null()
        || !src.is_aligned()
        || !dst.is_aligned()
        || mode > 3
    {
        return -1;
    }
    catch_unwind(|| {
        // SAFETY: nonzero lengths bounded above, pinned by the managed bridge.
        let input = unsafe { slice::from_raw_parts(src, len) };
        let out = unsafe { slice::from_raw_parts_mut(dst, len) };
        let n = match mode {
            0 => normalize(input, out, Mode::Header),
            1 => normalize(input, out, Mode::Preview),
            2 => normalize(input, out, Mode::Html),
            _ => normalize(input, out, Mode::Literal),
        };
        n as i32
    })
    .unwrap_or(-1)
}

/// Return 1 for a valid plan, 0 for invalid arguments or panic.
///
/// # Safety
/// Both buffers must be pinned, initialized, disjoint and writable for the stated
/// element counts. Input is temporary scratch space and is reordered in place.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lockedin_inventory(
    pairs: *mut u64,
    count: usize,
    local: usize,
    server: usize,
    unread: usize,
    dst: *mut u8,
    capacity: usize,
) -> i32 {
    if count > 16_000_000
        || local > count
        || server > count - local
        || unread > count - local - server
        || capacity != local + server
        || capacity == 0
        || pairs.is_null()
        || !pairs.is_aligned()
        || dst.is_null()
    {
        return 0;
    }
    catch_unwind(|| {
        // SAFETY: bounds validated above. The C# caller pins separate typed arrays.
        let input = unsafe { slice::from_raw_parts_mut(pairs, count) };
        let output = unsafe { slice::from_raw_parts_mut(dst, capacity) };
        i32::from(imap::inventory(input, local, server, unread, output))
    })
    .unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr::{null, null_mut};

    #[test]
    fn refuses_invalid_buffers() {
        let mut dst = [42u16; 1];
        // SAFETY: invalid sizes and nulls are rejected before dereferencing.
        unsafe {
            assert_eq!(lockedin_text(0, null(), 1, dst.as_mut_ptr(), 1), -1);
            assert_eq!(
                lockedin_text(0, [1u16, 2].as_ptr(), 2, dst.as_mut_ptr(), 1),
                -1
            );
            assert_eq!(
                lockedin_text(4, [1u16].as_ptr(), 1, dst.as_mut_ptr(), 1),
                -1
            );
            assert_eq!(
                lockedin_inventory(null_mut(), 1, usize::MAX, 1, 1, null_mut(), 0),
                0
            );
            assert_eq!(lockedin_inventory(null_mut(), 1, 1, 1, 1, null_mut(), 2), 0);
        }
        assert_eq!(dst, [42]);
    }
}
