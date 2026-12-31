using AngleSharp.Dom;

namespace LockedIn;

// Only typed values survive parsing. The reader never gives a CSS value to
// a URI-loading WPF converter, a browser or a XAML parser.
internal sealed record MailLayout
{
    internal string? Fill { get; set; }
    internal PictureReference? Backdrop { get; set; }
    internal Stretch Fit { get; set; } = Stretch.UniformToFill;
    internal AlignmentX X { get; set; } = AlignmentX.Center;
    internal AlignmentY Y { get; set; } = AlignmentY.Center;
    internal Thickness? Padding { get; set; }
    internal Thickness Margin { get; set; }
    internal int Radius { get; set; }
    internal int Outline { get; set; }
    internal string? Stroke { get; set; }
    internal bool InlineBox { get; set; }
    internal bool DisplayBlock { get; set; }
    internal bool Page { get; set; }
    internal string? Align { get; set; }
    internal int Height { get; set; }
    internal int Width { get; set; }
    internal int Percent { get; set; }
    internal int Span { get; set; } = 1;
    internal int CellPadding { get; set; }
    internal int Border { get; set; }
    internal bool HasText { get; set; }
    internal bool HasGraphics { get; set; }
    internal (string From, string To, double Angle)? Gradient { get; set; }
    internal bool Painted => Fill != null || Backdrop != null || Gradient.HasValue;
}

// Restricted, size-limited CSS for common email templates. Rules are inert
// unless they match a simple selector on an actual element. Ignore @import,
// media queries, pseudo classes, attribute selectors and descendant selectors.
internal sealed partial class MailStyles
{
    const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^(?:[a-z][a-z0-9-]{0,23})?(?:[.#][\w-]{1,64})?$", Flags)]
    private static partial Regex Selector { get; }
    static readonly Regex Comments = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.NonBacktracking);
    [GeneratedRegex(@"(?:^|\s)(#[0-9a-f]{3,8}|rgba?\([0-9.,% /]+\)|[a-z]+)(?=\s|$)", Flags)]
    private static partial Regex ColorsInValue { get; }
    [GeneratedRegex(@"^0(?:\.0+)?(?:px|pt|em|rem|%)?$", Flags)]
    private static partial Regex SizeZero { get; }
    readonly Dictionary<string, string> rules = new(StringComparer.Ordinal);
    int remaining = 500_000;

    internal MailStyles(IDocument document)
    {
        int available = 96_000, count = 0;
        foreach (var element in document.GetElementsByTagName("style").Take(20))
        {
            if (element.GetAttribute("media") is { Length: > 0 } media && media.Trim().ToLowerInvariant() is not ("all" or "screen")) continue;
            string css = element.TextContent;
            if (css.Length > available) continue;
            available -= css.Length;
            css = Comments.Replace(css, "");
            int start = 0, depth = 0, opening = 0;
            for (int i = 0; i < css.Length; i++)
            {
                if (css[i] == ';' && depth == 0) start = i + 1;
                if (css[i] == '{' && depth++ == 0) opening = i;
                if (css[i] != '}' || depth <= 0 || --depth > 0) continue;
                if (i - opening <= 3001 && opening - start <= 512)
                {
                    var fields = css[(opening + 1)..i];
                    if (!fields.Contains('{') && !fields.Contains('@'))
                        foreach (var key in css[start..opening].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (!Selector.IsMatch(key)) continue;
                            if (++count > 512) return;
                            string id = key[0] is '#' or '.' ? key : key.ToLowerInvariant();
                            rules.TryGetValue(id, out string? previous);
                            if ((previous?.Length ?? 0) + fields.Length < 3000)
                                rules[id] = previous + ";" + fields;
                        }
                }
                start = i + 1;
            }
        }
    }

    internal string Resolve(IElement el, string inline)
    {
        if (rules.Count == 0 || remaining <= 0) return inline;
        var tag = el.LocalName;
        string? match = null;
        void Add(string key)
        {
            if (!rules.TryGetValue(key, out var css) || css.Length > remaining || (match?.Length ?? 0) + css.Length > 4096) return;
            remaining -= css.Length;
            match += css + ";";
        }
        Add(tag);
        if (el.GetAttribute("class") is { Length: > 0 and <= 512 } names)
            foreach (var name in names.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(12))
            {
                Add("." + name);
                Add(tag + "." + name.ToLowerInvariant());
            }
        if (el.Id is { Length: > 0 and <= 64 } id)
        {
            Add("#" + id);
            Add(tag + "#" + id.ToLowerInvariant());
        }
        return match == null ? inline : match + inline;
    }

    static IEnumerable<(string Key, string Value)> Fields(string css)
    {
        int start = 0, nested = 0, count = 0;
        char quote = '\0';
        for (int i = 0; i <= css.Length; ++i)
        {
            char ch = i < css.Length ? css[i] : ';';
            if (quote != 0) { if (ch == quote) quote = '\0'; continue; }
            if (ch is '"' or '\'') { quote = ch; continue; }
            if (ch == '(') ++nested;
            if (ch == ')' && nested > 0) --nested;
            if (ch != ';' || nested != 0) continue;
            var field = css[start..i];
            start = i + 1;
            var colon = field.IndexOf(':');
            if (colon is < 1 or > 64) continue;
            var value = field[(colon + 1)..].Trim();
            if (value.EndsWith("!important", StringComparison.OrdinalIgnoreCase)) value = value[..^10].Trim();
            if (value.Length != 0) yield return (field[..colon].Trim().ToLowerInvariant(), value);
            if (++count >= 64) yield break;
        }
    }

    internal static string? Color(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 60) return null;
        string v = value.Trim().ToLowerInvariant();
        if (v.StartsWith('#')) v = v[1..];
        if (v.Length is 3 or 6 && v.All(char.IsAsciiHexDigit))
            return v.Length == 3 ? $"#{v[0]}{v[0]}{v[1]}{v[1]}{v[2]}{v[2]}" : "#" + v;
        if ((v.StartsWith("rgb(") || v.StartsWith("rgba(")) && v.EndsWith(')'))
        {
            var parts = v[(v.IndexOf('(') + 1)..^1].Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (3 or 4) || parts.Length == 4 && parts[3] is not ("1" or "1.0" or "100%")) return null;
            if (byte.TryParse(parts[0], out var r) && byte.TryParse(parts[1], out var g) && byte.TryParse(parts[2], out var b))
                return $"#{r:x2}{g:x2}{b:x2}";
        }
        if (v.All(char.IsAsciiLetter) && Enum.TryParse<System.Drawing.KnownColor>(v, true, out var named))
        {
            var c = System.Drawing.Color.FromKnownColor(named);
            if (!c.IsSystemColor && c.A == 255) return $"#{c.R:x2}{c.G:x2}{c.B:x2}";
        }
        return null;
    }

    static int Pixels(string? s, int limit)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 20) return 0;
        s = s.Trim();
        if (s.EndsWith("px", StringComparison.OrdinalIgnoreCase)) s = s[..^2];
        return double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n)
            ? (int)Math.Round(Math.Clamp(n, 0, limit)) : 0;
    }

    static Thickness Spacing(string key, string value, Thickness current)
    {
        var sides = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (sides.Length is 0 or > 4) return current;
        int first = Pixels(sides[0], 60);
        if (key.EndsWith("-left")) current.Left = first;
        else if (key.EndsWith("-right")) current.Right = first;
        else if (key.EndsWith("-top")) current.Top = first;
        else if (key.EndsWith("-bottom")) current.Bottom = first;
        else
        {
            int right = sides.Length > 1 ? Pixels(sides[1], 60) : first;
            return new Thickness(sides.Length > 3 ? Pixels(sides[3], 60) : right, first,
                right, sides.Length > 2 ? Pixels(sides[2], 60) : first);
        }
        return current;
    }

    static void Width(MailLayout box, string? value, bool maximum = false)
    {
        if (value == null || value.Length > 20) return;
        if (value.EndsWith('%'))
        {
            if (!maximum) box.Percent = Pixels(value[..^1], 100);
        }
        else if (Pixels(value, 1200) is > 0 and var w)
            box.Width = maximum && box.Width > 0 ? Math.Min(box.Width, w) : w;
    }

    static void Position(MailLayout box, string value)
    {
        foreach (var piece in value.ToLowerInvariant().Split([' ', '\t', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            switch (piece)
            {
                case "cover": box.Fit = Stretch.UniformToFill; break;
                case "contain": box.Fit = Stretch.Uniform; break;
                case "left": box.X = AlignmentX.Left; break;
                case "right": box.X = AlignmentX.Right; break;
                case "top": box.Y = AlignmentY.Top; break;
                case "bottom": box.Y = AlignmentY.Bottom; break;
            }
        }
    }

    static void Background(MailLayout box, string value, ref string? source)
    {
        // Each declaration replaces the previous image, including "none"
        // and a shorthand which specifies only a fallback color.
        box.Gradient = null;
        source = null;
        if (value.StartsWith("linear-gradient(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
        {
            string[] pieces = value[16..^1].ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries);
            if (pieces.Length is 2 or 3 && Color(pieces[^2].Split(' ')[0]) is { } from && Color(pieces[^1].Split(' ')[0]) is { } to)
            {
                var direction = pieces.Length == 3 ? pieces[0] : "to bottom";
                double angle = direction switch
                {
                    "to right" => 0,
                    "to left" => 180,
                    "to top" => 270,
                    "to bottom right" => 45,
                    "to bottom left" => 135,
                    "to top left" => 225,
                    "to top right" => 315,
                    _ when direction.EndsWith("deg") && int.TryParse(direction[..^3], out var n) => n % 360 - 90,
                    _ => 90
                };
                box.Gradient = (from, to, angle);
                source = null;
            }
            return;
        }
        var url = value.IndexOf("url(", StringComparison.OrdinalIgnoreCase);
        if (url >= 0)
        {
            int start = url + 4;
            while (start < value.Length && char.IsWhiteSpace(value[start])) start++;
            if (start >= value.Length) return;
            int end;
            if (value[start] is '\'' or '"')
            {
                var quote = value[start++];
                int close = value.IndexOf(quote, start);
                if (close < 0) return;
                end = close + 1;
                while (end < value.Length && char.IsWhiteSpace(value[end])) end++;
                if (end == value.Length || value[end] != ')') return;
                source = value[start..close].Trim();
            }
            else
            {
                end = value.IndexOf(')', start);
                if (end < 0) return;
                source = value[start..end].Trim();
            }
            value = value[..url] + " " + value[(end + 1)..];
        }
        Position(box, value);
        foreach (Match match in ColorsInValue.Matches(value))
            if (Color(match.Groups[1].Value) is { } fill) { box.Fill = fill; break; }
    }

    internal static (MailLayout Box, string Text, string? Source, bool Zero) Read(IElement el, string css, bool zero)
    {
        var box = new MailLayout
        {
            Page = el.LocalName == "body",
            Fill = Color(el.GetAttribute("bgcolor")),
            Span = Math.Max(1, Pixels(el.GetAttribute("colspan"), 16)),
            Border = Pixels(el.GetAttribute("border"), 4),
            CellPadding = Pixels(el.GetAttribute("cellpadding"), 32),
            Height = Pixels(el.GetAttribute("height"), 600)
        };
        Width(box, el.GetAttribute("width"));
        var text = new StringBuilder();
        if (el.GetAttribute("align")?.ToLowerInvariant() is { } align && align is "left" or "center" or "right")
        {
            // Legacy table alignment positions the box, not the paragraphs
            // or cells in every nested table.
            if (el.LocalName == "table") box.Align = align;
            else text.Append("text-align:").Append(align).Append(';');
        }
        if (Color(el.GetAttribute("color")) is { } color)
            text.Append("color:").Append(color).Append(';');
        string? image = el.GetAttribute("background");
        foreach (var (key, v) in Fields(css))
        {
            switch (key)
            {
                case "background":
                case "background-image": Background(box, v, ref image); break;
                case "background-color": box.Fill = Color(v); break;
                case "background-size":
                case "background-position": Position(box, v); break;
                case "width": Width(box, v); break;
                case "max-width": Width(box, v, true); break;
                case "height":
                case "min-height": box.Height = Math.Max(box.Height, Pixels(v, 600)); break;
                case "padding" or "padding-left" or "padding-top" or "padding-right" or "padding-bottom":
                    box.Padding = Spacing(key, v, box.Padding ?? default);
                    break;
                case "margin" or "margin-left" or "margin-top" or "margin-right" or "margin-bottom":
                    box.Margin = Spacing(key, v, box.Margin);
                    break;
                case "display":
                    box.InlineBox = v.Equals("inline-block", StringComparison.OrdinalIgnoreCase) || v.Equals("inline-table", StringComparison.OrdinalIgnoreCase);
                    box.DisplayBlock = v.Equals("block", StringComparison.OrdinalIgnoreCase);
                    break;
                case "border-radius":
                    box.Radius = v is "50%" or "100%" ? 600 : Pixels(v, 600);
                    break;
                case "border-width": box.Outline = Pixels(v, 4); break;
                case "border-color": box.Stroke = Color(v); break;
                case "border":
                    box.Outline = 0;
                    foreach (var part in v.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (Pixels(part, 4) is > 0 and var line) box.Outline = line;
                        if (Color(part) is { } stroke) box.Stroke = stroke;
                    }
                    break;
                case "color":
                    if (Color(v) is { } foreground) text.Append("color:").Append(foreground).Append(';');
                    break;
                case "font-size":
                    zero = SizeZero.IsMatch(v);
                    if (!zero && v.Length < 20) text.Append("font-size:").Append(v.ToLowerInvariant()).Append(';');
                    break;
                case "font-family":
                    text.Append("font-family:").Append(v.Split(',', 2)[0].Trim()).Append(';');
                    break;
                case "font-weight" or "font-style" or "text-decoration" or "text-align" or "line-height":
                    if (v.Length < 40) text.Append(key).Append(':').Append(v.ToLowerInvariant()).Append(';');
                    break;
            }
        }
        return (box, SafeContent.Typography(text.ToString(), reader: true), image, zero);
    }
}

