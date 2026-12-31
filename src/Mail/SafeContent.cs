using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace LockedIn;

public sealed record SafeNode(string Tag, string Value = "", string Style = "", List<SafeNode>? Children = null)
{
    internal MailLayout? Layout { get; init; }
}
public sealed record SafeBody(List<SafeNode> Nodes, string Text, int BlockedImages, int DisabledLinks, bool Truncated)
{
    // URLs live only in a preview, never in the search index or quoted HTML.
    internal IReadOnlyList<Uri> Pictures { get; init; } = [];
    internal IReadOnlyDictionary<string, byte[]>? Embedded { get; init; }
    internal IReadOnlyDictionary<int, string>? ReferencedParts { get; init; }
    internal int UnsupportedPictures { get; init; }
}

public static partial class SafeContent
{
    // Small badges in ordinary responsive mail can sit inside fourteen
    // presentation tables. Keep depth, total nodes and markup independently bounded.
    const int MaxMarkup = 2_000_000, MaxNodes = 18000, MaxDepth = 64;
    static readonly HashSet<string> Ignore = new(StringComparer.OrdinalIgnoreCase){
        "script","style","noscript","link","base","meta","iframe","frame","embed","object","applet","canvas",
        "form","button","input","textarea","select","option","audio","video","source","svg","math","template","title","head"
    };
    static readonly HashSet<string> Keep = new(StringComparer.OrdinalIgnoreCase){
        "p","div","b","strong","i","em","u","s","span","code","pre","blockquote","br","hr","a","li","ol","ul",
        "h1","h2","h3","h4","h5","h6","table","tbody","thead","tfoot","tr","td","th","small","sup","sub"
    };
    [GeneratedRegex(@"(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*(?:hidden|collapse)|opacity\s*:\s*0(?:\.0+)?|max-height\s*:\s*0(?:px|pt)?)(?:\s*!\s*important)?\s*(?:;|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Hidden { get; }
    [GeneratedRegex(@"(?:^|;)\s*font-size\s*:\s*0(?:px|pt)?(?:\s*!\s*important)?\s*(?:;|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZeroText { get; }
    static readonly Regex Spaces = new(@"[\r\n\t ]+", RegexOptions.NonBacktracking);
    public static bool Link(string? value, out Uri url) => Https(value, out url, 2048);
    internal static bool Https(string? value, out Uri url, int limit)
    {
        url = null!;
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit || value.Any(c => char.IsControl(c) || IsDirectionControl(c) || c == '\\'))
            return false;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo.Length != 0 ||
            u.IsLoopback || u.HostNameType != UriHostNameType.Dns || !u.IsDefaultPort || !u.Host.Contains('.'))
            return false;
        try
        {
            var ascii = u.IdnHost.TrimEnd('.');
            if (!ascii.Contains('.') || ascii.Length > 253 || ascii.Split('.').Any(label => label.Length is 0 or > 63))
                return false;
            if (ascii.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || ascii.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
                return false;
            url = new UriBuilder(u) { Host = ascii }.Uri;
            return true;
        }
        catch (UriFormatException) { return false; }
    }
    internal static string NormalizeText(string text, bool literal) =>
        RustCore.Text(text, text.Length, literal ? RustCore.TextMode.Literal : RustCore.TextMode.Html)
        ?? new string((literal ? text : Spaces.Replace(text, " ")).Where(c => !IsDirectionControl(c)).ToArray());

    public static SafeBody Plain(string? body)
    {
        string s = body ?? "";
        var bounded = s[..Math.Min(s.Length, MaxMarkup)];
        bounded = RustCore.Text(bounded, bounded.Length, RustCore.TextMode.Literal)
            ?? (bounded.Any(IsDirectionControl)
                ? new string(bounded.Where(c => !IsDirectionControl(c)).ToArray())
                : bounded);
        return new([new("#", bounded)], bounded, 0, 0, s.Length > MaxMarkup);
    }
    public static SafeBody Parse(string? html, string? fallback = null) => ParseCore(html, fallback, null);
    internal static SafeBody ParseMessage(string? html, MimeKit.MimeMessage message, IReadOnlyList<MimeKit.MimeEntity>? parts) =>
        ParseCore(html, null, message, parts);
    static SafeBody ParseCore(string? html, string? fallback, MimeKit.MimeMessage? message, IReadOnlyList<MimeKit.MimeEntity>? parts = null)
    {
        if (string.IsNullOrWhiteSpace(html))
            return Plain(fallback ?? message?.TextBody);
        if (html.Length > MaxMarkup || html.AsSpan().Count('<') > 50000)
            return Plain(fallback ?? message?.TextBody ?? L("This message is too large to display safely. Use View original.", "الرسالة كبيرة جدًا. استخدم عرض الأصل.")) with
            {
                Truncated = true
            };
        // Parser-only configuration. No resource loader, CSS engine, script engine or browsing controls.
        var parser = new HtmlParser(new HtmlParserOptions { IsScripting = false });
        using var doc = parser.ParseDocument(html);
        if (doc.Body == null)
            return Plain(fallback ?? message?.TextBody);
        var text = new StringBuilder();
        int blocked = 0, disabled = 0, count = 0;
        var media = parts == null ? null : new MailPictures(parts);
        var rules = parts != null && html.Contains("<style", StringComparison.OrdinalIgnoreCase) ? new MailStyles(doc) : null;
        bool limited = false;
        static bool HasText(SafeNode n) => n.Tag == "#" ? !string.IsNullOrWhiteSpace(n.Value) :
            n.Layout?.HasText ?? n.Children?.Any(HasText) == true;
        static bool HasVisual(SafeNode n) => n.Tag is "picture" or "img" || (n.Layout is { } box
            ? box.HasGraphics || box.Painted && box.Height > 2 : n.Children?.Any(HasVisual) == true);
        void FinishLayout(IElement element, string tag, MailLayout box, List<SafeNode> children, string? source, bool eligible)
        {
            box.HasText = children.Any(HasText);
            box.HasGraphics = children.Any(HasVisual);
            if (!eligible || source is not { Length: > 0 } || media == null) return;
            // An empty inline wrapper produces no visual in the flow document.
            // A block or cell can still be a genuine, explicitly sized banner.
            if (!box.HasText && !box.HasGraphics &&
                (!(tag is "div" or "p" or "td" or "th" or "body") ||
                 box.Height <= 2 && !(box.Padding is { } p && p.Top + p.Bottom > 2))) return;
            if (tag is "hr" or "br" or "ul" or "ol" or "li" or "tbody" or "thead" or "tfoot") return;
            box.Backdrop = media.Resolve(element, source, true);
            if (box.Backdrop == null && !RemotePictures.BeaconLike(source)) media.Unsupported++;
        }
        void Break()
        {
            if (text.Length > 0 && text[^1] != '\n')
                text.Append('\n');
        }
        List<SafeNode> Visit(INode parent, int depth, bool pre, bool zero = false, bool allowRemote = true)
        {
            List<SafeNode> result = [];
            if (depth > MaxDepth)
            {
                limited = true;
                return result;
            }
            foreach (var n in parent.ChildNodes)
            {
                if (++count > MaxNodes)
                {
                    limited = true;
                    break;
                }
                if (n is IText leaf)
                {
                    if (zero) continue;
                    string v = NormalizeText(leaf.Data, pre);
                    if (v.Length > 0)
                    {
                        result.Add(new("#", v));
                        text.Append(v);
                    }
                    continue;
                }
                if (n is not IElement el)
                    continue;
                var tag = el.LocalName.ToLowerInvariant();
                if (Ignore.Contains(tag) || el.HasAttribute("hidden")) continue;
                var inline = el.GetAttribute("style") ?? "";
                var style = rules?.Resolve(el, inline) ?? inline;
                if (style.Length > 0 && Hidden.IsMatch(style))
                    continue;
                bool shaped = style.Length > 0 || el.Attributes.Length != 0;
                bool eligible = media != null && allowRemote && (!shaped || RemotePictures.Visible(el, style));
                MailLayout? layout = null;
                string? backdrop = null;
                string safeStyle;
                bool childZero;
                if (media != null && shaped)
                {
                    var info = MailStyles.Read(el, style, zero);
                    layout = info.Box;
                    safeStyle = info.Text;
                    childZero = info.Zero;
                    backdrop = info.Source;
                }
                else
                {
                    safeStyle = Typography(style);
                    childZero = style.Length > 0 && ZeroText.IsMatch(style) || zero && !safeStyle.Contains("font-size:");
                }
                if (tag == "img")
                {
                    var alt = Clean(el.GetAttribute("alt"), 120);
                    var src = el.GetAttribute("src")?.Trim() ?? "";
                    if (media == null && MailPictures.Cid(src) is { } id)
                        result.Add(new("img", id, alt));
                    else if (media?.Image(el, eligible, layout) is { } picture)
                    {
                        result.Add(new(picture.External ? "picture" : "img",
                            picture.External ? picture.Index.ToString(CultureInfo.InvariantCulture) : picture.Key, alt) { Layout = layout });
                    }
                    else if (media != null && alt.Length == 0 && parent is IElement { LocalName: "td", ChildElementCount: 1 } &&
                        layout is { Width: > 0, Height: > 0 and <= 80 } && (layout.Height > 2 || layout.Width > 2) &&
                        (RemotePictures.BeaconLike(src) || src.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                    {
                        // Older presentation tables rely on a stretched transparent
                        // image to size a cell. Keep only two bounded numbers.
                        blocked++;
                        result.Add(new("gap") { Layout = new MailLayout { Width = layout.Width, Height = layout.Height } });
                    }
                    else
                    {
                        blocked++;
                        if (media != null && eligible && src.Length > 0 && !RemotePictures.BeaconLike(src))
                        {
                            media.Unsupported++;
                            if (alt.Length > 0) result.Add(new("#", "[" + alt + "]"));
                        }
                    }
                    continue;
                }
                string val = "";
                if (tag == "a")
                {
                    if (Link(el.GetAttribute("href"), out var u))
                        val = u.AbsoluteUri;
                    else
                    {
                        disabled++;
                        tag = "span";
                    }
                }
                if (tag == "center") safeStyle = "text-align:center;" + safeStyle;
                if (tag is "center" or "section" or "article" or "header" or "footer" or "main" or "figure")
                    tag = "div";
                if (!Keep.Contains(tag))
                    tag = "span";
                bool block = tag is "p" or "div" or "blockquote" or "pre" or "br" or "hr" or "li" or "tr" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
                if (block)
                    Break();
                var child = Visit(el, depth + 1, pre || tag == "pre", childZero, eligible);
                if (layout != null) FinishLayout(el, tag, layout, child, backdrop, eligible);
                result.Add(new(tag, val, safeStyle, child) { Layout = layout });
                if (block)
                    Break();
                else if (tag is "td" or "th")
                    text.Append(' ');
            }
            return result;
        }
        List<SafeNode> nodes;
        if (media != null && (doc.Body.Attributes.Length > 0 || rules != null))
        {
            var inline = doc.Body.GetAttribute("style") ?? "";
            var css = rules?.Resolve(doc.Body, inline) ?? inline;
            var root = MailStyles.Read(doc.Body, css, false);
            bool eligible = !doc.Body.HasAttribute("hidden") && (css.Length == 0 || !Hidden.IsMatch(css)) && RemotePictures.Visible(doc.Body, css);
            nodes = Visit(doc.Body, 0, false, root.Zero, eligible);
            FinishLayout(doc.Body, "body", root.Box, nodes, root.Source, eligible);
            if (root.Box.Painted || root.Text != "" || root.Box.Padding.HasValue)
                nodes = [new("div", Style: root.Text, Children: nodes) { Layout = root.Box }];
        }
        else nodes = Visit(doc.Body, 0, false);
        return new(nodes, text.ToString().Trim(), blocked, disabled, limited)
        {
            Pictures = media?.Sources ?? [],
            ReferencedParts = media?.ReferencedParts,
            Embedded = media?.Embedded,
            UnsupportedPictures = media?.Unsupported ?? 0
        };
    }
    internal static readonly string[] Fonts = ["Segoe UI", "Arial", "Calibri", "Cambria", "Consolas", "Georgia", "Tahoma", "Times New Roman", "Verdana"];
    internal static string Typography(string css, bool reader = false)
    {
        if (css.Length == 0 || css.Length > 3000)
            return "";
        var result = new List<string>();
        foreach (var piece in css.Split(';').Take(32))
        {
            var pair = piece.Split(':', 2);
            if (pair.Length != 2)
                continue;
            var v = pair[1].Trim().Trim('\'', '"');
            switch (pair[0].Trim().ToLowerInvariant())
            {
                case "font-family" when Fonts.Contains(v, StringComparer.OrdinalIgnoreCase):
                    result.Add("font-family:" + v);
                    break;
                case "font-size" when Regex.IsMatch(v, @"^\d{1,2}(?:\.\d{1,2})?(?:px|pt)$"):
                    result.Add("font-size:" + v);
                    break;
                case "color" when Regex.IsMatch(v, "^#[0-9a-fA-F]{6}$"):
                    result.Add("color:" + v);
                    break;
                case "font-style" when v == "italic":
                    result.Add("font-style:italic");
                    break;
                case "font-weight" when reader && v is "400" or "500" or "normal" or "600":
                    result.Add("font-weight:" + v);
                    break;
                case "font-weight" when v is "bold" or "600" or "700" or "800" or "900":
                    result.Add("font-weight:bold");
                    break;
                case "text-decoration" when v is "underline" or "line-through":
                case "text-decoration" when reader && v == "none":
                    result.Add("text-decoration:" + v);
                    break;
                case "line-height" when reader && Regex.IsMatch(v, @"^\d{1,2}(?:\.\d{1,3})?(?:px|pt)?$"):
                    result.Add("line-height:" + v);
                    break;
                case "text-align" when v is "center" or "right" or "left":
                    result.Add("text-align:" + v);
                    break;
            }
        }
        return string.Join(";", result);
    }
}

public static class FileSafety
{
    public const int MaxMessage = 48 * 1024 * 1024, MaxCompose = 25 * 1024 * 1024;
    static readonly HashSet<string> Risks = new(("exe dll scr pif cmd bat js jse vbs vbe ws wsf wsh msi msp mst ps1 ps1xml ps2 psm1 psd1 reg com " +
        "jar lnk url scf cpl diagcab hta htm html mht mhtml shtml svg svgz chm hlp iso img vhd vhdx gadget application appref-ms appx msix msixbundle " +
        "inf ins isp job jnlp library-ms msc msu rar sct sh shb shs wab xll xlsm docm pptm dotm xlam ppam slk settingcontent-ms search-ms " +
        "asp aspx php py pyw pl rb ahk xml xsl xslt xaml xbap webloc desktop theme themepack crt cer pfx vhdx unsafe " +
        "ade adp appinstaller bas cab chm cnt deskthemepack diagcfg diagpkg dllref docb exe1 fxp grp hpj htaccess htc ida idc " +
        "ins isp its jse ksh lnk mda mdb mde mdt mdw mdz msc msh msh1 msh2 mshxml msixbundle msixupload ms-settings ops " +
        "paf partial plg prf prg printerexport ps1xml psc1 psc2 pyc pyo regtrans-ms rgs scf script searchconnector-ms " +
        "shb shs sldm sys tmp url vb vba vbe vbp vsmacros vsw webpnp website ws wsdl wsc xla xlb xll xltm xnk").Split(' '), StringComparer.OrdinalIgnoreCase);
    public static string FileName(string? raw, string fallback = "attachment.bin")
    {
        string s = Clean(raw, 235);
        var bad = IOPath.GetInvalidFileNameChars();
        s = string.Concat(s.Select(c => bad.Contains(c) ? '_' : c)).Trim(' ', '.');
        if (s.Length == 0)
            s = fallback;
        if (Regex.IsMatch(s, @"^(?:con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³])(?:\s*\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            s = "_" + s;
        return s;
    }
    public static bool Blocked(string name, byte[]? bytes = null)
    {
        var n = name.TrimEnd(' ', '.');
        if (n.Any(c => IsDirectionControl(c) || char.IsControl(c)) || n.IndexOfAny([':', '/', '\\']) >= 0)
            return true;
        if (n.Split('.').Skip(1).Any(e => Risks.Contains(e.Trim())))
            return true;
        return bytes is { Length: >= 2 } && (bytes.AsSpan().StartsWith("MZ"u8) || bytes.AsSpan().StartsWith("#!"u8));
    }
    public static bool ImageType(byte[] data) => data.Length is >= 12 and <= 10000000 &&
        (data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) || data.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ||
        data.AsSpan().StartsWith("GIF89a"u8) || data.AsSpan().StartsWith("GIF87a"u8) ||
        data.Length >= 20 && data.AsSpan().StartsWith("RIFF"u8) && data.AsSpan(8).StartsWith("WEBPVP8"u8));
    public static BitmapSource? Decode(byte[] data, int width = 1000, bool external = false, int maxPixels = 1_600_000)
    {
        if (!ImageType(data) || width < 1 || maxPixels < 1)
            return null;
        int PreviewWidth(int w, int h)
        {
            if (w is < 1 or > 10000 || h is < 1 or > 10000 || (long)w * h > 16_000_000 ||
                external && (w <= 2 || h <= 2 || (long)w * h > 8_000_000)) return 0;
            int best = Math.Min(width, Math.Min(w, (int)Math.Sqrt((double)maxPixels * w / h)));
            while (best > 0 && (long)best * (int)Math.Ceiling((double)best * h / w) > maxPixels) best--;
            return best;
        }
        try
        {
            // WebP is optional in Windows. The bundled Rust path decodes
            // stills directly and returns only the scaled preview to WPF.
            if (data.AsSpan().StartsWith("RIFF"u8) && RustCore.Enabled)
            {
                var (w, h) = RustCore.WebPSize(data);
                int target = PreviewWidth(w, h);
                if (target == 0) return null;
                int rows = (int)Math.Ceiling((double)target * h / w);
                var pixels = RustCore.WebPPixels(data, target, rows);
                if (pixels == null) return null;
                var result = BitmapSource.Create(target, rows, 96, 96, PixelFormats.Bgra32, null, pixels, target * 4);
                result.Freeze();
                return result;
            }
            using var ms = new MemoryStream(data, false);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            int best = PreviewWidth(frame.PixelWidth, frame.PixelHeight);
            if (best < 1) return null;
            var bitmap = new BitmapImage();
            ms.Position = 0;
            bitmap.BeginInit();
            bitmap.StreamSource = ms;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = best;
            bitmap.EndInit();
            if ((long)bitmap.PixelWidth * bitmap.PixelHeight > maxPixels) return null;
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
    public static void Download(string path, byte[] data, bool isAttachment = true)
    {
        if (isAttachment && Blocked(IOPath.GetFileName(path), data))
            throw new UserProblem(L("This file type is blocked for safety.", "نوع الملف هذا محظور لأسباب أمنية."));
        path = RequireLocal(path);
        var dir = IOPath.GetDirectoryName(path)!;
        SaveMarked(path, data, dir);
    }
    internal static string RequireLocal(string path)
    {
        var locationError = new UserProblem(L("Choose a local folder without redirects.", "اختر مجلدًا محليًا من دون إعادة توجيه."));
        if (path.Length < 4 || !IOPath.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.AsSpan(2).Contains(':'))
            throw locationError;
        path = IOPath.GetFullPath(path);
        var dir = IOPath.GetDirectoryName(path) ?? throw locationError;
        if (new DriveInfo(IOPath.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw locationError;
        var ancestors = new Stack<DirectoryInfo>();
        for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            ancestors.Push(d);
        foreach (var d in ancestors)
            if ((d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw locationError;
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw locationError;
        return path;
    }
    static void SaveMarked(string path, byte[] data, string dir)
    {
        // Mark an empty file first, then put bytes in its primary stream. Publish by a
        // same-directory rename only after the mark has been read back successfully.
        string stage = IOPath.Combine(dir, ".LockedIn-" + Ids.New() + ".part");
        using (File.Open(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
        }
        try
        {
            const string zone = "[ZoneTransfer]\r\nZoneId=3\r\n";
            try
            {
                File.WriteAllText(stage + ":Zone.Identifier", zone, Encoding.ASCII);
                if (File.ReadAllText(stage + ":Zone.Identifier", Encoding.ASCII) != zone)
                    throw new IOException();
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException)
            {
                throw new UserProblem(L("Could not apply Windows download protection. Save to a local NTFS folder.", "تعذّر تطبيق حماية تنزيلات Windows. احفظ الملف على مجلد NTFS محلي."));
            }
            using (var f = new FileStream(stage, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                f.Write(data);
                f.Flush(true);
            }
            File.Move(stage, path, true);
        }
        finally
        {
            if (File.Exists(stage))
                File.Delete(stage);
        }
    }
}
