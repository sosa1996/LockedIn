//! The input and limits count UTF-16 code units, just like the original WPF client.
//! Do not reinterpret unpaired surrogates as Unicode replacement characters.

#[derive(Clone, Copy, PartialEq)]
pub(crate) enum Mode {
    Header,
    Preview,
    Html,
    Literal,
}

#[inline]
fn directional(c: u16) -> bool {
    matches!(c, 0x202a..=0x202e | 0x2066..=0x2069 | 0x200e | 0x200f)
}

// Unicode White_Space, matching .NET's default regex \s class.
#[inline]
fn whitespace(c: u16) -> bool {
    matches!(c, 9..=13 | 32 | 0x85 | 0xa0 | 0x1680 | 0x2000..=0x200a |
        0x2028 | 0x2029 | 0x202f | 0x205f | 0x3000)
}

// Space collapsing happens before bidi removal and before the preview cut-off.
// Each variant specializes separately so the hot loop has no mode switch.
#[inline]
pub(crate) fn normalize(input: &[u16], output: &mut [u16], mode: Mode) -> usize {
    let mut space = false;
    let mut length = 0;
    let mut remaining = 285;
    for &c in input {
        let is_space = match mode {
            Mode::Preview => whitespace(c),
            Mode::Html => matches!(c, 9 | 10 | 13 | 32),
            _ => false,
        };
        if is_space && space {
            continue;
        }
        space = is_space;
        let value = if space { 32 } else { c };
        if mode == Mode::Preview {
            if remaining == 0 {
                break;
            }
            remaining -= 1;
        }
        if directional(value)
            || (matches!(mode, Mode::Header | Mode::Preview) && matches!(value, 0..=31 | 127..=159))
        {
            continue;
        }
        output[length] = value;
        length += 1;
    }
    length
}

#[cfg(test)]
mod tests {
    use super::*;

    fn apply(s: &str, mode: Mode) -> String {
        let input: Vec<_> = s.encode_utf16().collect();
        let mut out = vec![0; input.len()];
        let n = normalize(&input, &mut out, mode);
        String::from_utf16(&out[..n]).unwrap()
    }

    #[test]
    fn multilingual_text() {
        let text = "🧭\t \nأهلا\u{202e}\u{00a0}世界";
        assert_eq!(apply(text, Mode::Header), "🧭 أهلا\u{00a0}世界");
        assert_eq!(apply(text, Mode::Preview), "🧭 أهلا 世界");
        assert_eq!(apply(text, Mode::Html), "🧭 أهلا\u{00a0}世界");
        assert_eq!(apply(text, Mode::Literal), "🧭\t \nأهلا\u{00a0}世界");
    }
    #[test]
    fn preview_limit_before_strip() {
        let input = format!("{}\u{200e}Y", "x".repeat(284));
        assert_eq!(apply(&input, Mode::Preview), "x".repeat(284));
        assert_eq!(apply(" \u{200e} ", Mode::Html), "  ");
    }
    #[test]
    fn preserve_utf16_units() {
        let mut out = [0; 2];
        assert_eq!(normalize(&[0xd800, 0x2069], &mut out, Mode::Literal), 1);
        assert_eq!(out[0], 0xd800);
    }
}
