namespace LockedIn;

// A FlowDocument cannot put a Table inside a Hyperlink. Retain the block
// tree and apply the already-validated destination to inline leaves instead.
// Work only with sanitized, bounded nodes. Never reparse the original HTML.
internal static class ReaderLayout
{
    static bool Visible(SafeNode node) => node.Tag != "#" || !string.IsNullOrWhiteSpace(node.Value);
    static SafeNode? Only(SafeNode node)
    {
        SafeNode? result = null;
        if (node.Children == null) return null;
        foreach (var child in node.Children)
        {
            if (!Visible(child)) continue;
            if (result != null) return null;
            result = child;
        }
        return result;
    }

    internal static IEnumerable<SafeNode> Rows(SafeNode table) =>
        (table.Children ?? []).SelectMany(x => x.Tag == "tr" ? new[] { x } : x.Children?.AsEnumerable() ?? [])
            .Where(x => x.Tag == "tr").Take(80);
    internal static SafeNode[] Cells(SafeNode row) =>
        (row.Children ?? []).Where(x => x.Tag is "td" or "th").Take(16).ToArray();

    static bool WrapsBlock(SafeNode node) => node.Children?.Any(c => c.Tag switch
    {
        "table" or "p" or "div" or "ul" or "ol" or "blockquote" or "pre" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => true,
        "a" or "span" or "strong" or "b" or "i" or "em" => WrapsBlock(c),
        _ => false
    }) == true;

    // A WPF Hyperlink paints only the glyph run. Promote only short,
    // decorated inline boxes to native controls. Normal prose, linked photos
    // and complex content still use the ordinary rich-text renderer.
    static SafeNode? InlineAction(SafeNode node, SafeNode? enclosing)
    {
        static bool Decorated(MailLayout? style) => style is { Backdrop: null } &&
            (style.Painted || style.Outline > 0) &&
            (style.Radius > 0 || style.Padding != null || style.InlineBox || style.DisplayBlock);
        if (node.Tag is not ("a" or "span")) return null;
        string destination = node.Tag == "a" ? node.Value : enclosing?.Value ?? "";
        var style = node.Style;
        if (!Decorated(node.Layout))
        {
            if (node.Tag != "a" || node.Layout?.Painted == true || Only(node) is not { Tag: "span" } wrapper ||
                !Decorated(wrapper.Layout)) return null;
            node = wrapper;
            style += ";" + node.Style;
        }
        // A wrapper may have a single link inside it. Never merge different
        // links, add a destination to adjacent text or move a linked image.
        if (node.Tag == "span" && destination.Length == 0 && Only(node) is { Tag: "a" } link)
        {
            if (link.Layout?.Painted == true) return null;
            destination = link.Value;
            style += ";" + link.Style;
            node = node with { Children = link.Children };
        }
        int count = 0, length = 0;
        var runs = new List<SafeNode>();
        bool Collect(SafeNode n, string inherited, int depth)
        {
            if (++count > 24 || depth > 8 || n.Layout is { Painted: true } or { Outline: > 0 }) return false;
            if (n.Tag == "#")
            {
                if ((length += n.Value.Length) > 160) return false;
                runs.Add(n with { Style = inherited });
                return true;
            }
            if (n.Tag is not ("span" or "strong" or "b" or "i" or "em" or "u") || n.Children == null) return false;
            inherited += n.Tag switch
            {
                "b" or "strong" => ";font-weight:bold",
                "i" or "em" => ";font-style:italic",
                "u" => ";text-decoration:underline",
                _ => ""
            };
            inherited += ";" + n.Style;
            if (inherited.Length > 1024) return false;
            foreach (var child in n.Children)
                if (!Collect(child, inherited, depth + 1)) return false;
            return true;
        }
        if (node.Children == null || style.Length > 1024) return null;
        foreach (var child in node.Children)
            if (!Collect(child, "", 1)) return null;
        if (runs.Count == 0 || runs.All(r => string.IsNullOrWhiteSpace(r.Value))) return null;
        // Normal spaces at the edges collapse. Non-breaking spaces may be
        // deliberate side insets, even when split across several runs.
        runs[0] = runs[0] with { Value = runs[0].Value.TrimStart(' ') };
        runs[^1] = runs[^1] with { Value = runs[^1].Value.TrimEnd(' ') };
        return new SafeNode("label", destination, style, runs) { Layout = node.Layout };
    }

    // Some email clients require a miniature layout table around each
    // rounded button or badge. Treat only a short, single-line label and
    // at most one small icon as one inline object. Richer cells stay tables.
    static SafeNode? Compact(SafeNode table, SafeNode? link)
    {
        var row = Only(table);
        if (row?.Tag is "tbody" or "thead" or "tfoot") row = Only(row);
        if (row?.Tag != "tr" || Only(row) is not { Tag: "td", Layout: { } box } cell ||
            table.Layout?.Painted == true || box.Backdrop != null || box.Gradient != null ||
            box.Radius == 0 || box.Padding == null) return null;
        bool badge = table.Layout?.InlineBox == true || box.InlineBox;
        int count = 0;
        SafeNode? icon = null, text = null;
        string style = cell.Style;
        string destination = link?.Value ?? "";
        bool Collect(SafeNode n)
        {
            if (++count > 28 || n.Layout?.Backdrop != null) return false;
            if (n.Tag == "#")
            {
                if (text != null || n.Value.Length > 96) return false;
                text = n with { Value = n.Value.Trim() };
                return true;
            }
            if (n.Tag is "picture" or "img")
            {
                if (!badge || icon != null || n.Layout is not { Width: > 0 and <= 32 }) return false;
                icon = n;
                return true;
            }
            if (n.Tag is not ("a" or "p" or "span" or "strong" or "b" or "table" or "tbody" or "tr" or "td")) return false;
            if (n.Tag == "a")
            {
                if (destination.Length > 0 && destination != n.Value) return false;
                destination = n.Value;
            }
            if (n.Tag is "p" or "span") style += ";" + n.Style;
            if (style.Length > 512) return false;
            return n.Children?.Where(Visible).All(Collect) == true;
        }
        if (cell.Children?.Where(Visible).All(Collect) != true || text == null ||
            (!badge && destination.Length == 0 && box.Stroke == null)) return null;
        // A filtered link can retain its visual outline but never becomes
        // clickable. Preserve the position of a centered layout table too.
        return new SafeNode("label", destination, style, icon == null ? [text] : [icon, text])
            { Layout = box with { Align = table.Layout?.Align } };
    }

    // Lay out neighboring short actions at their intrinsic widths. They can
    // wrap in a narrow reading pane instead of splitting each label in half.
    static SafeNode? ActionRow(SafeNode table)
    {
        if (table.Layout?.Painted == true) return null;
        var row = Only(table);
        if (row?.Tag == "tbody") row = Only(row);
        if (row?.Tag != "tr" || row.Layout?.Painted == true) return null;
        var cells = Cells(row);
        if (cells.Length is < 2 or > 4) return null;
        List<SafeNode> actions = [];
        foreach (var cell in cells)
        {
            SafeNode? current = cell;
            for (int i = 0; i < 12 && current != null && current.Tag != "label"; ++i)
            {
                if (current.Layout?.Painted == true) return null;
                current = Only(current);
            }
            if (current is not { Tag: "label", Value.Length: > 0, Layout: { } box }) return null;
            var margin = box.Margin;
            if (actions.Count > 0) margin.Left = Math.Max(8, cell.Layout?.Padding?.Left ?? 0);
            actions.Add(current with { Layout = box with { Margin = margin } });
        }
        return new SafeNode("p", Style: "text-align:" + (table.Layout?.Align ?? "left"), Children: actions);
    }

    static SafeNode Prepare(SafeNode node, SafeNode? link, ref int remaining)
    {
        if (node.Tag == "td" && Only(node) is { Tag: "gap", Layout: { } gap })
        {
            var cell = node.Layout ?? new MailLayout();
            return node with { Children = [], Layout = cell with {
                Width = cell.Width > 0 || gap.Width > 64 ? cell.Width : gap.Width,
                Height = Math.Max(cell.Height, gap.Height)
            } };
        }
        if (node.Tag is "#" or "img" or "picture")
            return link != null && Visible(node) ? link with { Children = [node] } : node;
        if (node.Children is not { Count: > 0 } children) return node;
        if (remaining > 0)
        {
            var action = node.Tag == "table" ? Compact(node, link) : InlineAction(node, link);
            if (action != null) { --remaining; return action; }
        }
        if (node.Tag is "a" or "span" or "b" or "strong" or "i" or "em" && WrapsBlock(node))
        {
            if (node.Tag == "a") link = node with { Layout = null, Children = null };
            node = node with { Tag = "div", Value = "" };
        }
        else if (node.Tag == "a") link = null;
        if (link != null && node.Style.Length > 0 && node.Tag is "p" or "span" or "td")
            link = link with { Style = link.Style.Length + node.Style.Length < 1024 ? link.Style + ";" + node.Style : node.Style };
        List<SafeNode>? updated = null;
        for (int i = 0; i < children.Count; ++i)
        {
            var child = Prepare(children[i], link, ref remaining);
            if (ReferenceEquals(children[i], child)) continue;
            updated ??= new(children);
            updated[i] = child;
        }
        if (updated != null) node = node with { Children = updated };
        if (node.Tag == "div" && Only(node) is { Tag: "label" } single &&
            (node.Layout is not { } wrapper || !wrapper.Painted && wrapper.Padding == null && wrapper.Margin == default) &&
            node.Style.Length == 0) return single;
        return node.Tag == "table" ? ActionRow(node) ?? node : node;
    }

    internal static List<SafeNode> Prepare(List<SafeNode> nodes)
    {
        // Rich inline controls have a higher cost than ordinary text spans.
        // Beyond this budget keep the content as ordinary rich text.
        int remaining = 128;
        return nodes.ConvertAll(node => Prepare(node, null, ref remaining));
    }

    // Pixel columns for icons, remaining space for prose. If every cell
    // supplies a preferred width use proportional columns so artwork scales.
    internal sealed class Columns
    {
        readonly double[] fixedSize, ratio;
        readonly double taken;
        internal Columns(Table table, SafeNode[][] rows, int cellPadding)
        {
            int count = rows.Length == 0 ? 0 : rows.Max(cells => cells.Sum(c => c.Layout?.Span ?? 1));
            if (count is < 2 or > 32) { fixedSize = ratio = []; return; }
            fixedSize = new double[count];
            ratio = new double[count];
            foreach (var cells in rows)
            {
                int start = 0;
                foreach (var cell in cells)
                {
                    var box = cell.Layout;
                    if (box is { Span: 1 })
                    {
                        if (box.Percent > 0) ratio[start] = Math.Max(ratio[start], box.Percent);
                        else if (box.Width > 0)
                        {
                            var inset = box.Padding ?? new Thickness(cellPadding);
                            fixedSize[start] = Math.Max(fixedSize[start], box.Width + inset.Left + inset.Right);
                        }
                    }
                    start += box?.Span ?? 1;
                }
            }
            if (fixedSize.All(x => x > 0) || fixedSize.Sum() > 158)
            {
                double total = Math.Max(1, fixedSize.Sum());
                for (int i = 0; i < count; i++)
                    if (fixedSize[i] > 0) ratio[i] = fixedSize[i] / Math.Max(480, total) * 100;
                Array.Clear(fixedSize);
            }
            taken = fixedSize.Sum();
            int free = Enumerable.Range(0, count).Count(i => fixedSize[i] == 0 && ratio[i] == 0);
            double normal = Math.Max(1, 100 - ratio.Sum()) / Math.Max(1, free);
            for (int i = 0; i < count; ++i)
            {
                if (fixedSize[i] > 0) ratio[i] = 0;
                else if (ratio[i] == 0) ratio[i] = normal;
                table.Columns.Add(new TableColumn { Width = fixedSize[i] > 0
                    ? new GridLength(fixedSize[i]) : new GridLength(ratio[i], GridUnitType.Star) });
            }
            double sum = ratio.Sum();
            for (int i = 0; i < count; ++i) ratio[i] /= sum;
        }
        internal MailArea Area(MailArea parent, int position, int span)
        {
            if (ratio.Length == 0) return parent.Column(1);
            double pixels = 0, part = 0;
            for (int i = position; i < position + span; ++i) { pixels += fixedSize[i]; part += ratio[i]; }
            if (part == 0) return parent.Fixed(pixels);
            return parent.Column(part) with { Gutter = (parent.Gutter + taken) * part - pixels };
        }
    }
}
