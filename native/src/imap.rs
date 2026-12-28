//! One in-place sorted merge of the cache, server, unread and flagged UID lists.
//! No message data, storage access or heap allocation. The caller owns every buffer.

fn uid(pair: u64) -> u32 {
    (pair >> 32) as u32
}

// Indexed pairs keep output in the original order even if the provider returned
// unsorted or repeated UIDs. The high word contains a UID, the low word its index.
fn marked(list: &[u64], cursor: &mut usize, id: u32) -> bool {
    while *cursor < list.len() && uid(list[*cursor]) < id {
        *cursor += 1;
    }
    *cursor < list.len() && uid(list[*cursor]) == id
}

pub(crate) fn inventory(
    pairs: &mut [u64],
    local_count: usize,
    server_count: usize,
    unread_count: usize,
    output: &mut [u8],
) -> bool {
    let (local, rest) = pairs.split_at_mut(local_count);
    let (server, rest) = rest.split_at_mut(server_count);
    let (unread, flagged) = rest.split_at_mut(unread_count);
    let (state, missing) = output.split_at_mut(local_count);
    if server.iter().any(|&p| uid(p) == 0) {
        return false;
    }
    for list in [&mut *local, &mut *server, &mut *unread, &mut *flagged] {
        list.sort_unstable();
    }
    let (mut s, mut u, mut f) = (0, 0, 0);
    for &pair in local.iter() {
        let id = uid(pair);
        let Some(slot) = state.get_mut(pair as u32 as usize) else {
            return false;
        };
        *slot = if id == 0 || !marked(server, &mut s, id) {
            0
        } else {
            1 | (u8::from(marked(unread, &mut u, id)) << 1)
                | (u8::from(marked(flagged, &mut f, id)) << 2)
        };
    }
    let mut l = 0;
    for &pair in server.iter() {
        let Some(slot) = missing.get_mut(pair as u32 as usize) else {
            return false;
        };
        *slot = u8::from(!marked(local, &mut l, uid(pair)));
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;
    fn pack(ids: &[u32]) -> Vec<u64> {
        ids.iter()
            .enumerate()
            .map(|(i, id)| ((*id as u64) << 32) | i as u64)
            .collect()
    }

    #[test]
    fn merge_in_original_order() {
        let mut input = [
            pack(&[9, 5, 0, 1, u32::MAX]),
            pack(&[7, 9, 5, 7, u32::MAX]),
            pack(&[5, 9]),
            pack(&[9]),
        ]
        .concat();
        let mut out = [0; 10];
        assert!(inventory(&mut input, 5, 5, 2, &mut out));
        assert_eq!(out, [7, 3, 0, 0, 1, 1, 0, 0, 1, 0]);
    }
    #[test]
    fn reject_invalid_server_key_and_out_of_bounds_index() {
        assert!(!inventory(&mut [0], 0, 1, 0, &mut [0]));
        assert!(!inventory(&mut [(1 << 32) | 2], 1, 0, 0, &mut [0]));
        assert!(inventory(&mut [], 0, 0, 0, &mut []));
    }
}
