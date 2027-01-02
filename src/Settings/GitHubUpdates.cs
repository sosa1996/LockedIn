using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace LockedIn;

internal sealed record GitHubPackage(ReleaseInfo Info, Uri Installer, long Size);

internal static class GitHubUpdates
{
    internal const string Feed = "https://api.github.com/repos/sosa1996/LockedIn/releases/latest";
    const string Downloads = "https://github.com/sosa1996/LockedIn/releases/download/";
    const int Prefix = 8192;
    const int MaxMetadata = 512 * 1024;
    internal const long MaxPackage = 512L * 1024 * 1024;
    // The client is separate from all mail and sign-in transports. No account
    // identifiers, authorization, cookies or credentials go to the update feed.
    public static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        CheckCertificateRevocationList = true,
        UseDefaultCredentials = false
    }) { Timeout = TimeSpan.FromSeconds(35) };

    internal static bool ReleaseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (text == null || text.Length is < 5 or > 17 ||
            !Version.TryParse(text, out var parsed) || parsed.Build < 0 || parsed.Revision != -1 ||
            parsed.Major > 65534 || parsed.Minor > 65534 || parsed.Build > 65534 ||
            parsed.ToString(3) != text)
            return false;
        version = parsed;
        return true;
    }

    static UserProblem InvalidRelease() => new(L(
        "This release could not be verified. Your current version is unchanged.",
        "تعذّر التحقق من هذا الإصدار. لم يتغير الإصدار الحالي."));

    static HttpRequestMessage Request(Uri uri, bool prefix, bool metadata = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("LockedIn-Windows");
        request.Headers.Accept.ParseAdd(metadata ? "application/vnd.github+json" : "application/octet-stream");
        if (prefix) request.Headers.Range = new RangeHeaderValue(0, Prefix - 1);
        return request;
    }

    // The first hop is a repository asset URL we constructed, never an
    // arbitrary URL supplied by a release. Only GitHub's HTTPS CDN may follow.
    static async Task<HttpResponseMessage> Asset(HttpClient client, Uri origin, bool prefix, CancellationToken ct)
    {
        if (!origin.AbsoluteUri.StartsWith(Downloads, StringComparison.Ordinal) || origin.Query != "" || origin.Fragment != "")
            throw InvalidRelease();
        for (int hop = 0; hop < 2; hop++)
        {
            using var request = Request(origin, prefix);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK || prefix && response.StatusCode == HttpStatusCode.PartialContent)
                return response;
            using (response)
            {
                if (hop != 0 || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { IsAbsoluteUri: true } redirect ||
                    redirect.Scheme != Uri.UriSchemeHttps || !redirect.IsDefaultPort ||
                    redirect.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com") ||
                    redirect.UserInfo.Length != 0 || redirect.Fragment.Length != 0)
                    throw InvalidRelease();
                origin = redirect;
            }
        }
        throw InvalidRelease();
    }

    sealed record AssetInfo(Uri Url, long Size, string? Digest);
    static AssetInfo Pick(JsonElement assets, string tag, string name, string alternate)
    {
        AssetInfo? found = null;
        foreach (var a in assets.EnumerateArray())
        {
            string? file = a.GetProperty("name").GetString();
            if (file != name && file != alternate) continue;
            string expected = Downloads + tag + "/" + file;
            if (found != null || a.GetProperty("state").GetString() != "uploaded" ||
                a.GetProperty("browser_download_url").GetString() != expected ||
                !a.GetProperty("size").TryGetInt64(out long size) || size is <= 0 or > MaxPackage)
                throw InvalidRelease();
            found = new(new Uri(expected), size, a.TryGetProperty("digest", out var digest) ? digest.GetString() : null);
        }
        return found ?? throw InvalidRelease();
    }

    internal static async Task<GitHubPackage?> Latest(HttpClient client, Version current, RSA key, CancellationToken ct)
    {
        using var request = Request(new Uri(Feed), false, true);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new UserProblem(L("GitHub is limiting update checks. Try again later.", "يحدّ GitHub من طلبات التحديث. حاول لاحقًا."));
        if (response.StatusCode != HttpStatusCode.OK)
            throw new UserProblem(L("Couldn’t reach the latest release. Try again later.", "تعذّر الوصول إلى أحدث إصدار. حاول لاحقًا."));
        using var doc = JsonDocument.Parse(await Network.Read(response, MaxMetadata, ct).ConfigureAwait(false));
        var release = doc.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            return null;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!ReleaseVersion(tag.StartsWith('v') ? tag[1..] : tag, out var version))
            throw InvalidRelease();
        if (version <= current) return null;

        var assets = release.GetProperty("assets");
        var portable = Pick(assets, tag, "LockedIn.Portable.zip", "LockedIn-win-x64.zip");
        var setup = Pick(assets, tag, "LockedIn.Installer.exe", DesktopIntegration.FileName);
        using var part = await Asset(client, portable.Url, true, ct).ConfigureAwait(false);
        if (part.StatusCode == HttpStatusCode.PartialContent &&
            (part.Content.Headers.ContentRange is not { Unit: "bytes", From: 0, To: <= Prefix - 1 } range ||
             range.Length != portable.Size))
            throw InvalidRelease();
        // Some proxies ignore Range. Never buffer a full ZIP or extract its contents.
        await using var bytes = await part.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var info = await ReadManifest(bytes, key, ct).ConfigureAwait(false);
        if (info.Version != version.ToString(3) || setup.Digest is { } hash &&
            !string.Equals(hash, "sha256:" + info.Sha256, StringComparison.OrdinalIgnoreCase))
            throw InvalidRelease();
        return new(info, setup.Url, setup.Size);
    }

    // Our portable ZIP starts with one small, stored entry. Reject compression,
    // encryption, data descriptors, extra fields and names other than this one.
    internal static async Task<ReleaseInfo> ReadManifest(Stream input, RSA key, CancellationToken ct)
    {
        var header = new byte[30];
        await input.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(18));
        byte[] name = Encoding.ASCII.GetBytes(DesktopIntegration.ReleaseFile);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x04034b50 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)) is not (0 or 0x800) ||
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8)) != 0 ||
            size == 0 || size > Prefix - header.Length - name.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22)) != size ||
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26)) != name.Length ||
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28)) != 0)
            throw InvalidRelease();
        var actual = new byte[name.Length];
        await input.ReadExactlyAsync(actual, ct).ConfigureAwait(false);
        if (!actual.AsSpan().SequenceEqual(name)) throw InvalidRelease();
        var manifest = new byte[size];
        await input.ReadExactlyAsync(manifest, ct).ConfigureAwait(false);
        return DesktopIntegration.ParseSigned(manifest, key);
    }

    internal static async Task<string> Download(HttpClient client, GitHubPackage package, string directory, CancellationToken ct,
        IProgress<int>? progress = null)
    {
        if (DesktopIntegration.Cached(directory, package.Info) is { } cached) return cached;
        using var response = await Asset(client, package.Installer, false, ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long size && size != package.Size)
            throw InvalidRelease();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await DesktopIntegration.Stage(stream, directory, package.Info, package.Size, ct, progress).ConfigureAwait(false);
    }
}
