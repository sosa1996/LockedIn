using AngleSharp.Dom;
using MimeKit;

namespace LockedIn;

internal readonly record struct PictureReference(int Index, string Key)
{
    internal bool External => Index >= 0;
}

// Per-message resolver. A name which already belongs to a MIME part stays local,
// even when that part's Content-Location looks like an external web address.
internal sealed class MailPictures
{
    readonly Dictionary<string, (int Index, string Key)> locations = new(StringComparer.Ordinal);
    readonly Dictionary<string, (int Index, string Key)> ids = new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<Uri> Sources = [];
    internal readonly Dictionary<int, string> ReferencedParts = [];
    internal readonly Dictionary<string, byte[]> Embedded = [];
    internal int Unsupported;
    int slots, inlineBytes;

    internal MailPictures(IReadOnlyList<MimeEntity> parts)
    {
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (part is not MimePart || !(part.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase) ||
                part.ContentType.IsMimeType("application", "octet-stream"))) continue;
            var id = Clean(part.ContentId, 255);
            var key = id.Length > 0 ? id : "local-part:" + i.ToString(CultureInfo.InvariantCulture);
            if (id.Length > 0) ids.TryAdd(id, (i, key));
            if (part.ContentLocation?.OriginalString is { Length: > 0 and <= 8192 } location)
                locations.TryAdd(location, (i, key));
        }
    }

    internal static string? Cid(string src)
    {
        if (!src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) || src.Length > 782) return null;
        var id = Uri.UnescapeDataString(src[4..]).Trim().Trim('<', '>');
        return id.Length is > 0 and <= 255 && !id.Any(char.IsControl) ? id : null;
    }

    IEnumerable<string> Options(IElement img)
    {
        var src = img.GetAttribute("src")?.Trim();
        // Resolve an existing local MIME reference before considering a lazy
        // template's alternative. Data URIs may be one-pixel placeholders.
        bool local = src is { Length: > 0 and <= 8192 } && (Cid(src) != null || locations.ContainsKey(src));
        if (local) yield return src!;
        foreach (var key in new[] { "data-src", "data-original", "data-lazy-src" })
            if (img.GetAttribute(key) is { Length: > 0 } lazy) yield return lazy;
        if (!local && src is { Length: > 0 } && !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) yield return src;
        if ((img.GetAttribute("srcset") ?? img.GetAttribute("data-srcset")) is { Length: > 0 and <= 16_384 } set &&
            !set.Contains("data:", StringComparison.OrdinalIgnoreCase))
            foreach (var option in set.Split(',', 10, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                yield return option.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0];
        if (src != null && src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) yield return src;
    }

    internal PictureReference? Image(IElement img, bool allowRemote, MailLayout? layout)
    {
        foreach (var src in Options(img))
            if (Resolve(img, src, allowRemote) is { } item) return item;
        // Legacy newsletters sometimes still spell the address of a linked
        // product image with http. Try its HTTPS equivalent only, through the
        // same validation, display, sender and download gates as every image.
        // Never convert links, CSS resources, spacers or unmarked sources.
        if (allowRemote && layout is { Width: >= 64, Height: 0 or >= 64 } &&
            img.ParentElement is { LocalName: "a" } link && SafeContent.Link(link.GetAttribute("href"), out _) &&
            img.GetAttribute("src")?.Trim() is { Length: > 7 and <= 8191 } raw &&
            raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(raw, UriKind.Absolute, out var original) && original.IsDefaultPort && original.UserInfo.Length == 0)
            return Resolve(img, "https:" + raw[5..], true);
        return null;
    }

    internal PictureReference? Resolve(IElement el, string raw, bool allowRemote)
    {
        if (slots >= 80) return null;
        string src = raw.Trim();
        if (src.Length == 0) return null;
        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = src.IndexOf(',');
            if (comma is < 0 or > 40 || src.Length > 720_000 || inlineBytes + src.Length > 1_500_000 ||
                src[..comma].ToLowerInvariant() is not ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/gif;base64" or "data:image/webp;base64"))
                return null;
            inlineBytes += src.Length;
            byte[] payload;
            try { payload = Convert.FromBase64String(src[(comma + 1)..]); }
            catch (FormatException) { return null; }
            if (!FileSafety.ImageType(payload)) return null;
            var key = "local-data:" + Embedded.Count.ToString(CultureInfo.InvariantCulture);
            Embedded.Add(key, payload);
            slots++;
            return new(-1, key);
        }
        if (src.Length > 8192) return null;
        var id = Cid(src);
        if (id != null ? ids.TryGetValue(id, out var part) : locations.TryGetValue(src, out part))
        {
            ReferencedParts[part.Index] = part.Key;
            slots++;
            return new(-1, part.Key);
        }
        if (!allowRemote || !RemotePictures.Candidate(el, src, out var address)) return null;
        int index = Sources.IndexOf(address);
        if (index < 0)
        {
            if (Sources.Count >= RemotePictures.MaxImages) return null;
            index = Sources.Count;
            Sources.Add(address);
        }
        slots++;
        return new(index, "");
    }
}
