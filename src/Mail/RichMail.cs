using System.Diagnostics;
using System.Windows.Media.Imaging;
using System.Windows.Documents;
using ListBlock = System.Windows.Documents.List;

namespace LockedIn;

public static class RichMail
{
    static bool IsBlock(string tag) => tag is "p" or "div" or "table" or "ul" or "ol" or "blockquote" or "pre" or "hr"
        or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
    public static void OpenLink(Window owner, Uri url)
    {
        if (!SafeContent.Link(url.AbsoluteUri, out var allowed))
            return;
        var s = new Sheet(owner, L("Open an external website?", "فتح موقع خارجي؟"), 555, L("Open browser", "فتح المتصفح"));
        var address = Box(allowed.AbsoluteUri, true, true);
        address.IsReadOnly = true;
        address.Height = 82;
        s.Add(Txt(allowed.IdnHost, 19, "AccentText", true, true), Note(L("Check the address. This site can see your IP address and any identifying information in the link.",
            "تحقق من العنوان. يمكن لهذا الموقع معرفة عنوان IP وأي معلومات تعريفية في الرابط.")), address);
        if (s.ShowDialog() == true)
            Dialogs.Guard(owner, () => Process.Start(new ProcessStartInfo(allowed.AbsoluteUri) { UseShellExecute = true }));
    }
    internal static Hyperlink Anchor(Uri u, Window owner)
    {
        // No NavigateUri. Only the confirmed, validated absolute address can be handed to the OS.
        var a = new Hyperlink { Tag = u.AbsoluteUri, ToolTip = u.AbsoluteUri, Foreground = B("AccentText"), TextDecorations = TextDecorations.Underline };
        a.Click += (_, e) => { e.Handled = true; OpenLink(owner, u); };
        return a;
    }
    public static FlowDirection TextDirection(string s)
    {
        foreach (char c in s.Take(1024))
        {
            if (c is >= '\u0590' and <= '\u08FF')
                return FlowDirection.RightToLeft;
            if (char.IsLetter(c))
                return FlowDirection.LeftToRight;
        }
        return Direction;
    }
    public static FlowDocument Render(Window owner, SafeBody body, IReadOnlyCollection<FilePart> parts, string font = "Segoe UI", double size = 15, bool editor = false) =>
        Build(owner, body, parts, font, size, editor, null);

    internal static FlowDocument Reader(Window owner, SafeBody body, ReaderGraphics graphics) =>
        Build(owner, body, [], "Segoe UI", 15, false, graphics);

    static FlowDocument Build(Window owner, SafeBody body, IReadOnlyCollection<FilePart> parts, string font, double size, bool editor, ReaderGraphics? graphics)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = new FontFamily(SafeContent.Fonts.Contains(font) ? font : "Segoe UI"),
            FontSize = size,
            Foreground = B("Text"),
            Background = Brushes.Transparent,
            LineHeight = double.NaN,
            FlowDirection = body.Text.Trim().Length > 0 ? TextDirection(body.Text) : Direction,
            TextAlignment = TextAlignment.Left
        };
        // WPF mirrors block alignment for RTL documents. CSS left and right
        // are physical edges, so convert them once when crossing that boundary.
        void ApplyStyle(TextElement element, string style, MailArea area) =>
            FormatElement(element, style, area, graphics, doc.FlowDirection);
        int images = 0;
        var imageCache = new Dictionary<string, BitmapSource?>(StringComparer.OrdinalIgnoreCase);
        var map = parts.Where(p => p.ContentId.Length > 0).GroupBy(x => x.ContentId, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        if (body.Nodes is [{ Tag: "#" } single])
        {
            var raw = single.Value.Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = raw.Split('\n');
            if (lines.Length > 5000)
            {
                doc.Blocks.Add(Para(raw));
                return doc;
            }
            int links = 0;
            foreach (var line in lines)
            {
                if (editor || links >= 128 || !line.Contains("https://", StringComparison.OrdinalIgnoreCase))
                {
                    doc.Blocks.Add(Para(line, editor ? 4 : 3));
                    continue;
                }
                var paragraph = Para("", 3);
                int cursor = 0;
                foreach (Match candidate in Regex.Matches(line, @"\bhttps://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
                {
                    if (links >= 128)
                        break;
                    string value = candidate.Value.TrimEnd('.', ',', ')', ']', ';', '!', '?', '،', '؛', '؟');
                    if (!SafeContent.Link(value, out var url))
                        continue;
                    if (candidate.Index > cursor)
                        paragraph.Inlines.Add(new Run(line[cursor..candidate.Index]));
                    var link = Anchor(url, owner);
                    link.Inlines.Add(new Run(value));
                    paragraph.Inlines.Add(link);
                    cursor = candidate.Index + value.Length;
                    links++;
                }
                if (cursor < line.Length)
                    paragraph.Inlines.Add(new Run(line[cursor..]));
                doc.Blocks.Add(paragraph);
            }
            return doc;
        }
        void AddInline(InlineCollection lines, SafeNode n, MailArea area, bool inLink = false)
        {
            if (graphics != null && n is { Tag: "label", Layout: { } box, Children: { Count: > 0 } label })
            {
                var text = new TextBlock { FontFamily = UiFont, FontSize = 14, TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                bool accent = n.Value.Length > 0;
                var paper = box.Gradient is { } blend ? Blend(Parse(blend.From), Parse(blend.To), .5) :
                    box.Fill == null ? (MediaColor?)null : Parse(box.Fill);
                bool neutral = box.Gradient == null && paper.HasValue && ReaderGraphics.Paper(paper.Value);
                bool dim = paper is { } fill ? neutral || .2126 * fill.ScR + .7152 * fill.ScG + .0722 * fill.ScB < .18 : area.Dark;
                var inner = area with { Dark = dim, Adapted = neutral || !paper.HasValue && area.Adapted };
                var border = new Border
                {
                    Child = text, CornerRadius = new CornerRadius(box.Radius), Padding = box.Padding ?? default,
                    BorderThickness = new Thickness(box.Outline), SnapsToDevicePixels = true
                };
                graphics.SizeLabel(border, box, area);
                void Colors(bool original)
                {
                    bool dark = inner.Adapted ? !original : dim;
                    border.Background = box.Gradient is { } gradient
                        ? new LinearGradientBrush(Parse(gradient.From), Parse(gradient.To), gradient.Angle)
                        : paper is { } bg ? Solid(neutral && !original ? ReaderGraphics.Shade(bg) : bg) : Brushes.Transparent;
                    text.Foreground = dark ? Brushes.White : Solid("#202632");
                    if (box.Outline > 0)
                        border.BorderBrush = box.Stroke == null ? text.Foreground :
                            Solid(dark && !box.Painted ? Readable(Parse(box.Stroke), true) : Parse(box.Stroke));
                }
                if (inner.Adapted) graphics.ColorsFor(Colors);
                else Colors(false);
                double line = 0;
                string title = "";
                foreach (var itemPart in label)
                {
                    if (itemPart.Tag is "picture" or "img")
                    {
                        AddInline(text.Inlines, itemPart, inner);
                        text.Inlines.Add(new Run(" "));
                        continue;
                    }
                    title += itemPart.Value;
                    var caption = new Run(itemPart.Value);
                    text.Inlines.Add(caption);
                    var tokens = itemPart.Style.Length > 0 ? n.Style + ";" + itemPart.Style : n.Style;
                    ApplyStyle(caption, tokens, inner);
                    var leading = tokens.Split(';').LastOrDefault(part => part.StartsWith("line-height:", StringComparison.Ordinal));
                    if (leading != null) line = Math.Max(line, LineSize(leading[12..], caption.FontSize));
                }
                // A tall line box is often the entire height of a rounded
                // link. Center its text without multiplying wrapped lines.
                border.MinHeight = Math.Min(144, Math.Max(box.Height, line + border.Padding.Top + border.Padding.Bottom));
                FrameworkElement item = border;
                if (accent && !inLink && SafeContent.Link(n.Value, out var target))
                {
                    var button = new Button
                    {
                        Template = (ControlTemplate)owner.FindResource("ReaderAction"),
                        Content = border, Padding = default, MinHeight = 0, BorderThickness = default,
                        Cursor = Cursors.Hand, ToolTip = target.AbsoluteUri
                    }.Named(title.Trim());
                    button.Click += (_, e) => { e.Handled = true; OpenLink(owner, target); };
                    item = button;
                }
                item.Margin = box.Margin;
                lines.Add(new InlineUIContainer(item) { BaselineAlignment = BaselineAlignment.Center });
                return;
            }
            if (n.Tag == "#")
            {
                lines.Add(new Run(n.Value));
                return;
            }
            if (n.Tag == "br")
            {
                lines.Add(new LineBreak());
                return;
            }
            if (n.Tag == "picture")
            {
                if (editor || graphics == null || !int.TryParse(n.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int i)
                    || i < 0 || i >= body.Pictures.Count) return;
                lines.Add(graphics.Inline(n, new(i, ""), area));
                return;
            }
            if (n.Tag == "img")
            {
                if (graphics != null)
                {
                    lines.Add(graphics.Inline(n, new(-1, n.Value), area));
                    return;
                }
                if (++images > 16 || !map.TryGetValue(n.Value, out var file))
                    return;
                if (!imageCache.TryGetValue(file.ContentId, out var source))
                {
                    source = FileSafety.Decode(file.Data, 820);
                    imageCache[file.ContentId] = source;
                }
                if (source != null)
                    lines.Add(InlinePicture(file, source, editor ? 540 : 410));
                else if (n.Style.Length > 0)
                    lines.Add(new Run("[" + n.Style + "]"));
                return;
            }
            Span span = n.Tag switch
            {
                "b" or "strong" => new Bold(),
                "i" or "em" => new Italic(),
                "u" => new Underline(),
                "a" when !inLink && SafeContent.Link(n.Value, out var url) => Anchor(url, owner),
                _ => new Span()
            };
            if (n.Tag == "s")
                span.TextDecorations = TextDecorations.Strikethrough;
            if (n.Tag == "code")
                span.FontFamily = new FontFamily("Consolas");
            if (n.Tag == "small")
                span.FontSize = 12;
            if (n.Tag == "sup")
                span.BaselineAlignment = BaselineAlignment.Superscript;
            if (n.Tag == "sub")
                span.BaselineAlignment = BaselineAlignment.Subscript;
            if (graphics != null) area = graphics.Paint(span, n.Layout, area);
            if (span is Hyperlink && area.Dark != Dark)
                span.Foreground = area.Dark ? Solid("#9BD3FF") : Solid("#0F62A7");
            ApplyStyle(span, n.Style, area);
            foreach (var child in n.Children ?? [])
            {
                if (IsBlock(child.Tag) && span.Inlines.Count > 0)
                    span.Inlines.Add(new LineBreak());
                AddInline(span.Inlines, child, area, inLink || span is Hyperlink);
            }
            if (span.Inlines.Count > 0)
                lines.Add(span);
        }
        static bool MediaOnly(SafeNode n) => n.Tag is "picture" or "img" ||
            (n.Tag == "#" ? string.IsNullOrWhiteSpace(n.Value) :
            n.Tag is "span" or "a" or "b" or "strong" && n.Children is { Count: > 0 } children && children.All(MediaOnly));
        void Blocks(BlockCollection dest, List<SafeNode> nodes, MailArea area, string kind = "div", string style = "")
        {
            bool mediaRow = graphics != null && nodes.Count > 0 && nodes.All(MediaOnly);
            Paragraph? p = null;
            void NewParagraph()
            {
                p = Para("", area.Table || mediaRow ? 0 : editor ? 4 : 9);
                if (kind is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
                {
                    p.FontSize = kind switch
                    {
                        "h1" => 24,
                        "h2" => 21,
                        _ => 17
                    };
                    p.FontWeight = FontWeights.SemiBold;
                }
                ApplyStyle(p, style, area);
                if (graphics != null && nodes.Count == 1 && nodes[0] is { Tag: "label", Layout.Align: { } alignment })
                    p.TextAlignment = CssAlignment(alignment, doc.FlowDirection);
                if (mediaRow || nodes.Count == 0 && area.Table) p.FontSize = 1;
                if (kind == "pre")
                    p.FontFamily = new FontFamily("Consolas");
                if (kind == "blockquote")
                {
                    p.Margin = new Thickness(12, 4, 0, 9);
                    p.BorderBrush = B("Border");
                    p.BorderThickness = new Thickness(3, 0, 0, 0);
                    p.Padding = new Thickness(11, 0, 0, 0);
                }
                dest.Add(p);
            }
            if (nodes.Count == 0 && kind == "p")
                NewParagraph();
            foreach (var n in nodes)
            {
                if (n.Tag == "#" && string.IsNullOrWhiteSpace(n.Value) && (p == null || mediaRow))
                    continue;
                if (!IsBlock(n.Tag))
                {
                    if (p == null)
                        NewParagraph();
                    AddInline(p!.Inlines, n, area);
                    continue;
                }
                p = null;
                switch (n.Tag)
                {
                    case "hr":
                        dest.Add(new Paragraph
                        {
                            BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = B("Border"),
                            Margin = graphics != null && n.Layout is { } rule && rule.Margin != default
                                ? rule.Margin : new Thickness(0, 5, 0, 6), FontSize = 2
                        });
                        break;
                    case "table":
                        var table = new Table { CellSpacing = 0, Margin = graphics == null ? new Thickness(0, 5, 0, 9) : n.Layout?.Margin ?? default };
                        var tableArea = area;
                        if (graphics != null)
                        {
                            tableArea = graphics.Paint(table, n.Layout, area.Inside(table.Margin));
                            if (area.Share >= .99) graphics.TemplateWidth(n.Layout?.Width ?? 0, tableArea.Gutter);
                            table.TextAlignment = TextAlignment.Left;
                            ApplyStyle(table, n.Style, tableArea);
                        }
                        var group = new TableRowGroup();
                        table.RowGroups.Add(group);
                        var rows = ReaderLayout.Rows(n).ToArray();
                        var cells = rows.Select(ReaderLayout.Cells).ToArray();
                        var plan = graphics == null ? null : new ReaderLayout.Columns(table, cells, n.Layout?.CellPadding ?? 0);
                        for (int r = 0; r < rows.Length; ++r)
                        {
                            var row = rows[r];
                            var tr = new TableRow();
                            var rowArea = graphics?.Paint(tr, row.Layout, tableArea) ?? tableArea;
                            if (graphics != null) ApplyStyle(tr, row.Style, rowArea);
                            int position = 0;
                            foreach (var cell in cells[r])
                            {
                                var td = graphics == null ? NewCell() : new TableCell();
                                var cellArea = rowArea;
                                if (graphics != null)
                                {
                                    td.ColumnSpan = cell.Layout?.Span ?? 1;
                                    var padding = ReaderGraphics.Insets(cell.Layout, n.Layout?.CellPadding ?? 0,
                                        cell.Children?.Any(x => x.Tag != "#" || !string.IsNullOrWhiteSpace(x.Value)) == true);
                                    td.Padding = padding;
                                    if (n.Layout?.Border is > 0 and var border)
                                    {
                                        td.BorderBrush = B("Border");
                                        td.BorderThickness = new Thickness(border);
                                    }
                                    cellArea = graphics.Paint(td, cell.Layout, plan!.Area(rowArea, position, td.ColumnSpan).Inside(padding));
                                    position += td.ColumnSpan;
                                    ApplyStyle(td, cell.Style, cellArea);
                                }
                                Blocks(td.Blocks, cell.Children ?? [], cellArea, "p", cell.Style);
                                if (td.Blocks.Count == 0)
                                    td.Blocks.Add(graphics == null ? Para("") : new Paragraph { Margin = new Thickness(), FontSize = 1 });
                                if (cell.Tag == "th")
                                    td.FontWeight = FontWeights.SemiBold;
                                tr.Cells.Add(td);
                            }
                            if (tr.Cells.Count > 0)
                                group.Rows.Add(tr);
                        }
                        if (group.Rows.Count > 0)
                            dest.Add(table);
                        break;
                    case "ol":
                    case "ul":
                        var list = new ListBlock { MarkerStyle = n.Tag == "ol" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(9, 0, 0, 6), Padding = new Thickness(18, 0, 0, 0) };
                        foreach (var child in (n.Children ?? []).Where(x => x.Tag == "li"))
                        {
                            var li = new ListItem();
                            Blocks(li.Blocks, child.Children ?? [], area, "p", child.Style);
                            if (li.Blocks.Count > 0)
                                list.ListItems.Add(li);
                        }
                        if (list.ListItems.Count > 0)
                            dest.Add(list);
                        break;
                    default:
                        if (graphics != null && n.Layout is { } box && (box.Painted || box.Padding != null || box.Margin != default || n.Style.Length > 0))
                        {
                            var padding = ReaderGraphics.Insets(box, 0, n.Children?.Count > 0);
                            var section = new Section { Margin = box.Margin, Padding = padding };
                            var nested = graphics.Paint(section, box, area.Inside(padding).Inside(box.Margin));
                            ApplyStyle(section, n.Style, nested);
                            Blocks(section.Blocks, n.Children ?? [], nested, n.Tag, n.Style);
                            if (section.Blocks.Count == 0 && box.Painted)
                                section.Blocks.Add(new Paragraph { Margin = new Thickness(), FontSize = 1 });
                            if (section.Blocks.Count > 0) dest.Add(section);
                        }
                        else Blocks(dest, n.Children ?? [], area, n.Tag, n.Style);
                        break;
                }
            }
        }
        Blocks(doc.Blocks, graphics == null ? body.Nodes : ReaderLayout.Prepare(body.Nodes), new MailArea(1, 0, Dark));
        if (doc.Blocks.Count == 0)
            doc.Blocks.Add(Para(body.Text));
        return doc;
    }
    static double LineSize(string value, double font)
    {
        bool points = value.EndsWith("pt", StringComparison.Ordinal);
        bool units = points || value.EndsWith("px", StringComparison.Ordinal);
        return double.TryParse(units ? value[..^2] : value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var spacing)
            ? spacing * (units ? points ? 96d / 72 : 1 : font) : 0;
    }

    static TextAlignment MirrorAlignment(TextAlignment value, FlowDirection flow) =>
        flow == FlowDirection.LeftToRight ? value : value switch
        {
            TextAlignment.Left => TextAlignment.Right,
            TextAlignment.Right => TextAlignment.Left,
            _ => value
        };

    static TextAlignment CssAlignment(string value, FlowDirection flow) => MirrorAlignment(value switch
    {
        "center" => TextAlignment.Center,
        "right" => TextAlignment.Right,
        _ => TextAlignment.Left
    }, flow);

    static void FormatElement(TextElement el, string style, MailArea area, ReaderGraphics? graphics, FlowDirection flow)
    {
        if (style.Length == 0) return;
        string? leading = null;
        foreach (var token in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = token.Split(':', 2);
            if (split.Length != 2)
                continue;
            var v = split[1];
            switch (split[0])
            {
                case "font-family" when SafeContent.Fonts.Contains(v, StringComparer.OrdinalIgnoreCase):
                    el.FontFamily = new FontFamily(v);
                    break;
                case "color":
                    if (graphics != null) graphics.Ink(el, Parse(v), area);
                    else el.Foreground = Solid(Readable(Parse(v), area.Dark));
                    break;
                case "font-size" when v.Length > 2 && double.TryParse(v[..^2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double size):
                    el.FontSize = Math.Clamp(size * (v.EndsWith("pt", StringComparison.Ordinal) ? 96 / 72d : 1), 11, 42);
                    break;
                case "font-weight":
                    el.FontWeight = v switch { "400" or "normal" => FontWeights.Normal, "500" => FontWeights.Medium, "600" => FontWeights.SemiBold, _ => FontWeights.Bold };
                    break;
                case "line-height" when el is Paragraph:
                    leading = v;
                    break;
                case "font-style":
                    el.FontStyle = FontStyles.Italic;
                    break;
                case "text-decoration" when el is Inline inline:
                    inline.TextDecorations = v switch
                    {
                        "underline" => TextDecorations.Underline, "none" => null, _ => TextDecorations.Strikethrough
                    };
                    break;
                case "text-align" when el is Block or TableCell or TableRow:
                    el.SetValue(Block.TextAlignmentProperty, CssAlignment(v, flow));
                    break;
            }
        }
        if (leading != null && el is Paragraph paragraph)
        {
            double line = LineSize(leading, el.FontSize);
            if (line > 0) paragraph.LineHeight = Math.Clamp(line, el.FontSize, el.FontSize * 2.4);
        }
    }
    public static InlineUIContainer InlinePicture(FilePart file, BitmapSource source, int maxWidth = 520)
    {
        var i = new Image
        {
            Source = source,
            Width = Math.Min(maxWidth, source.PixelWidth),
            MaxHeight = 600,
            Stretch = Stretch.Uniform,
            Tag = file.ContentId,
            ToolTip = file.Name,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        return new InlineUIContainer(i) { BaselineAlignment = BaselineAlignment.Center };
    }
    public static Paragraph Para(string value, double bottom = 5)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, bottom) };
        if (value.Length > 0)
            p.Inlines.Add(new Run(value));
        return p;
    }
    static TableCell NewCell() => new() { BorderBrush = B("Border"), BorderThickness = new Thickness(.6), Padding = new Thickness(6, 4, 6, 4) };
    public static Table NewTable(int rows, int cols)
    {
        var t = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 9) };
        var group = new TableRowGroup();
        t.RowGroups.Add(group);
        for (int r = 0; r < rows; r++)
        {
            var row = new TableRow();
            for (int c = 0; c < cols; c++)
            {
                var cell = NewCell();
                cell.Blocks.Add(Para("", 2));
                row.Cells.Add(cell);
            }
            group.Rows.Add(row);
        }
        return t;
    }
    public static string Text(FlowDocument d) => new TextRange(d.ContentStart, d.ContentEnd).Text.TrimEnd('\r', '\n');
    // Serialize typed WPF objects. Never capture XAML or paste untrusted rich object graphs.
    public static string Html(FlowDocument d)
    {
        var s = new StringBuilder("<html><body dir=\"" + (d.FlowDirection == FlowDirection.RightToLeft ? "rtl" : "ltr") + "\">");
        string Encode(string input) => WebUtility.HtmlEncode(input);
        string Style(TextElement e)
        {
            var styles = new List<string>();
            if (SafeContent.Fonts.Contains(e.FontFamily.Source))
                styles.Add("font-family:" + e.FontFamily.Source);
            styles.Add("font-size:" + e.FontSize.ToString("0.##", CultureInfo.InvariantCulture) + "px");
            if (e.FontWeight.ToOpenTypeWeight() >= 600)
                styles.Add("font-weight:bold");
            if (e.FontStyle == FontStyles.Italic)
                styles.Add("font-style:italic");
            if (e is Inline i)
            {
                if (i.TextDecorations?.Any(x => x.Location == TextDecorationLocation.Underline) == true)
                    styles.Add("text-decoration:underline");
                if (i.TextDecorations?.Any(x => x.Location == TextDecorationLocation.Strikethrough) == true)
                    styles.Add("text-decoration:line-through");
            }
            if (e.Foreground is SolidColorBrush b && b.Color != ((SolidColorBrush)B("Text")).Color)
                styles.Add("color:#" + b.Color.ToString()[3..]);
            return Encode(string.Join(";", styles));
        }
        void Inlines(InlineCollection lines)
        {
            foreach (Inline inline in lines)
            {
                switch (inline)
                {
                    case Run r:
                        s.Append("<span style=\"").Append(Style(r)).Append("\">").Append(Encode(r.Text).Replace("\n", "<br>")).Append("</span>");
                        break;
                    case LineBreak:
                        s.Append("<br>");
                        break;
                    case Hyperlink link when link.Tag is string value && SafeContent.Link(value, out var url):
                        s.Append("<a href=\"").Append(Encode(url.AbsoluteUri)).Append("\">");
                        Inlines(link.Inlines);
                        s.Append("</a>");
                        break;
                    case Span span:
                        s.Append("<span style=\"").Append(Style(span)).Append("\">");
                        Inlines(span.Inlines);
                        s.Append("</span>");
                        break;
                    case InlineUIContainer { Child: Image { Tag: string cid } }:
                        s.Append("<img alt=\"\" src=\"cid:").Append(Encode(cid)).Append("\" style=\"max-width:100%\">");
                        break;
                }
            }
        }
        void Blocks(BlockCollection blocks)
        {
            foreach (Block block in blocks)
            {
                switch (block)
                {
                    case Paragraph p:
                        s.Append("<p style=\"margin:0 0 6px;text-align:").Append(MirrorAlignment(p.TextAlignment, p.FlowDirection).ToString().ToLowerInvariant()).Append("\">");
                        if (p.Inlines.Count == 0)
                            s.Append("<br>");
                        else
                            Inlines(p.Inlines);
                        s.Append("</p>");
                        break;
                    case Section section:
                        Blocks(section.Blocks);
                        break;
                    case ListBlock list:
                        string tag = list.MarkerStyle == TextMarkerStyle.Decimal ? "ol" : "ul";
                        s.Append('<').Append(tag).Append('>');
                        foreach (var i in list.ListItems)
                        {
                            s.Append("<li>");
                            Blocks(i.Blocks);
                            s.Append("</li>");
                        }
                        s.Append("</").Append(tag).Append('>');
                        break;
                    case Table table:
                        s.Append("<table style=\"border-collapse:collapse\">");
                        foreach (var group in table.RowGroups)
                        foreach (var row in group.Rows)
                        {
                            s.Append("<tr>");
                            foreach (var cell in row.Cells)
                            {
                                s.Append("<td style=\"border:1px solid #aaa;padding:5px\">");
                                Blocks(cell.Blocks);
                                s.Append("</td>");
                            }
                            s.Append("</tr>");
                        }
                        s.Append("</table>");
                        break;
                }
            }
        }
        Blocks(d.Blocks);
        s.Append("</body></html>");
        return s.ToString();
    }
}
