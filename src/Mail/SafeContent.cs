using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace LockedIn;

public sealed record SafeNode(string Tag, string Value = "", string Style = "", List<SafeNode>? Children = null);
public sealed record SafeBody(List<SafeNode> Nodes, string Text, int BlockedImages, int DisabledLinks, bool Truncated);

public static class SafeContent
{
    const int MaxMarkup = 2_000_000, MaxNodes = 18000;
    static readonly HashSet<string> Ignore = new(StringComparer.OrdinalIgnoreCase){
        "script","style","noscript","link","base","meta","iframe","frame","embed","object","applet","canvas",
        "form","button","input","textarea","select","option","audio","video","source","svg","math","template","title","head"
    };
    static readonly HashSet<string> Keep = new(StringComparer.OrdinalIgnoreCase){
        "p","div","b","strong","i","em","u","s","span","code","pre","blockquote","br","hr","a","li","ol","ul",
        "h1","h2","h3","h4","h5","h6","table","tbody","thead","tfoot","tr","td","th","small","sup","sub"
    };
    static readonly Regex Hidden = new(@"(?:display\s*:\s*none|visibility\s*:\s*hidden|font-size\s*:\s*0(?:px|pt)?\s*(?:;|$))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex Spaces = new(@"[\r\n\t ]+", RegexOptions.NonBacktracking);
    public static bool Link(string? value, out Uri url)
    {
        url = null!;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 || value.Any(c => char.IsControl(c) || IsDirectionControl(c) || c == '\\'))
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
    public static SafeBody Parse(string? html, string? fallback = null)
    {
        if (string.IsNullOrWhiteSpace(html))
            return Plain(fallback);
        if (html.Length > MaxMarkup || html.AsSpan().Count('<') > 50000)
            return Plain(fallback ?? L("This message is too large to display safely. Use View original.", "الرسالة كبيرة جدًا. استخدم عرض الأصل.")) with
            {
                Truncated = true
            };
        // Parser-only configuration. No resource loader, CSS engine, script engine or browsing controls.
        var parser = new HtmlParser(new HtmlParserOptions { IsScripting = false });
        using var doc = parser.ParseDocument(html);
        if (doc.Body == null)
            return Plain(fallback);
        var text = new StringBuilder();
        int blocked = 0, disabled = 0, count = 0;
        bool limited = false;
        void Break()
        {
            if (text.Length > 0 && text[^1] != '\n')
                text.Append('\n');
        }
        List<SafeNode> Visit(INode parent, int depth, bool pre)
        {
            List<SafeNode> result = [];
            if (depth > 42)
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
                var style = el.GetAttribute("style") ?? "";
                if (Ignore.Contains(tag) || el.HasAttribute("hidden") || Hidden.IsMatch(style))
                    continue;
                if (tag == "img")
                {
                    string src = el.GetAttribute("src") ?? "";
                    if (src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && src.Length < 260)
                        result.Add(new("img", src[4..], Clean(el.GetAttribute("alt"), 120)));
                    else
                        blocked++;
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
                if (!Keep.Contains(tag))
                    tag = "span";
                bool block = tag is "p" or "div" or "blockquote" or "pre" or "br" or "hr" or "li" or "tr" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
                if (block)
                    Break();
                var child = Visit(el, depth + 1, pre || tag == "pre");
                // Preserve only typography from our allowlist. Never carry arbitrary styles into WPF.
                var safeStyle = Typography(style);
                result.Add(new(tag, val, safeStyle, child));
                if (block)
                    Break();
                else if (tag is "td" or "th")
                    text.Append(' ');
            }
            return result;
        }
        var nodes = Visit(doc.Body, 0, false);
        return new(nodes, text.ToString().Trim(), blocked, disabled, limited);
    }
    internal static readonly string[] Fonts = ["Segoe UI", "Arial", "Calibri", "Cambria", "Consolas", "Georgia", "Tahoma", "Times New Roman", "Verdana"];
    internal static string Typography(string css)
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
                case "font-weight" when v is "bold" or "600" or "700" or "800" or "900":
                    result.Add("font-weight:bold");
                    break;
                case "text-decoration" when v is "underline" or "line-through":
                    result.Add("text-decoration:" + v);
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
        data.AsSpan().StartsWith("GIF89a"u8) || data.AsSpan().StartsWith("GIF87a"u8));
    public static BitmapSource? Decode(byte[] data, int width = 1000)
    {
        if (!ImageType(data))
            return null;
        try
        {
            using var ms = new MemoryStream(data, false);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            if (frame.PixelHeight > 10000 || frame.PixelWidth > 10000 || (long)frame.PixelHeight * frame.PixelWidth > 16_000_000)
                return null;
            var bitmap = new BitmapImage();
            ms.Position = 0;
            bitmap.BeginInit();
            bitmap.StreamSource = ms;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = Math.Min(width, frame.PixelWidth);
            bitmap.EndInit();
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
