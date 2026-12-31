using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using AngleSharp.Dom;

namespace LockedIn;

// No web browser, cookie jar, mail credentials, system proxy or automatic redirects.
// Only reader-created image slots can request a raster image.
internal static partial class RemotePictures
{
    internal const int MaxImages = 32, MaxBytes = 2 * 1024 * 1024, MessageBudget = 6 * 1024 * 1024;
    const RegexOptions Rules = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"(?:^|;)\s*(?:(?:max-)?(?:height|width)\s*:\s*(?:0*(?:[0-2](?:\.\d+)?|\.\d+)\s*(?:px|pt)?|0+(?:\.0+)?(?:%|em|rem))|opacity\s*:\s*(?:0+(?:\.0+)?|\.0+)%?|visibility\s*:\s*collapse)(?:\s*!\s*important)?\s*(?:;|$)", Rules)]
    private static partial Regex TinyStyle { get; }
    [GeneratedRegex(@"(?:^|[./_?&=-])(?:pixel|pixels|pxl|tracking|tracker|track|beacon|open|opened|clear|spacer|transparent|1x1|impression|emailopen|doubleclick|analytics|adservice|adclick|adsystem|googlesyndication)(?:$|[./_?&=-])", Rules)]
    private static partial Regex Beacon { get; }
    [GeneratedRegex(@"(?:^|;)\s*dmarc\s*=\s*pass\b[^;]*?\bheader\.from\s*=\s*([a-z0-9.-]+)(?:\s|;|$)", Rules)]
    private static partial Regex Dmarc { get; }
    [GeneratedRegex(@"(?:^|;)\s*compauth\s*=\s*pass(?:\s|;|$)", Rules)]
    private static partial Regex MicrosoftPass { get; }
    [GeneratedRegex(@"(?:^|;)\s*compauth\s*=", Rules)]
    private static partial Regex MicrosoftField { get; }
    [GeneratedRegex(@"\bheader\.from\s*=", Rules)]
    private static partial Regex FromField { get; }
    [GeneratedRegex(@"(?:^|;)\s*dmarc\s*=", Rules)]
    private static partial Regex DmarcField { get; }
    [GeneratedRegex(@"(?:^|;)\s*(?:SCL:\s*[5-9]|CAT:\s*(?:SPM|HSPM|PHSH|HPHSH|MALW|SPOOF|DIMP|UIMP|GIMP))\s*(?:;|$)", Rules)]
    private static partial Regex SpamFlag { get; }
    static bool Tiny(string? value) => value != null && double.TryParse(value.Trim().Replace("px", "", StringComparison.OrdinalIgnoreCase),
        NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && n <= 2;

    internal static bool Visible(IElement element, string css) =>
        !(Tiny(element.GetAttribute("width")) || Tiny(element.GetAttribute("height")) ||
          element.GetAttribute("aria-hidden")?.Equals("true", StringComparison.OrdinalIgnoreCase) == true ||
          css.Length > 8192 || css.Length > 0 && TinyStyle.IsMatch(css));
    internal static bool BeaconLike(string raw) => raw.Length <= 8192 && Beacon.IsMatch(Uri.UnescapeDataString(raw));
    internal static bool Candidate(IElement image, string value, out Uri url)
    {
        url = null!;
        if (value.StartsWith("//", StringComparison.Ordinal)) value = "https:" + value;
        if (!Visible(image, image.GetAttribute("style") ?? "") || !SafeContent.Https(value, out var source, 8192) ||
            !Allowed(source)) return false;
        url = source;
        return true;
    }
    internal static bool Allowed(Uri address)
    {
        if (!address.IsAbsoluteUri || !SafeContent.Https(address.AbsoluteUri, out var normal, 8192) ||
            normal.Fragment.Length != 0 || Uri.CheckHostName(normal.IdnHost) != UriHostNameType.Dns) return false;
        string host = normal.IdnHost.ToLowerInvariant();
        if (host.Split('.').Last() is "lan" or "home" or "internal" or "private" or "onion" or "localdomain" or "arpa" or "localhost" or "local") return false;
        var path = Uri.UnescapeDataString(normal.AbsolutePath);
        return !path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".svgz", StringComparison.OrdinalIgnoreCase)
            && !Beacon.IsMatch(host + path + Uri.UnescapeDataString(normal.Query));
    }

    // Only mail received through the corresponding provider may use its
    // authentication result. A local Safe Senders entry never overrides a failure.
    internal static bool Aligned(string? result, string address, Provider provider)
    {
        if (provider is not (Provider.Google or Provider.Microsoft) || string.IsNullOrWhiteSpace(result) ||
            result.Length > 8192 || !ProviderOptions.AddressValid(address)) return false;
        if (provider == Provider.Google && !result.Split(';', 2)[0].Trim().Equals("mx.google.com", StringComparison.OrdinalIgnoreCase)) return false;
        if (provider == Provider.Microsoft && (!MicrosoftPass.IsMatch(result) || MicrosoftField.Count(result) != 1)) return false;
        if (DmarcField.Count(result) != 1 || FromField.Count(result) != 1) return false;
        var match = Dmarc.Match(result);
        if (!match.Success) return false;
        return match.Groups[1].Value.TrimEnd('.').Equals(address[(address.LastIndexOf('@') + 1)..], StringComparison.OrdinalIgnoreCase);
    }
    internal static bool MayRequest(Preferences prefs, Letter message) => !prefs.Offline &&
        message.Folder is not (Folders.Junk or Folders.Trash or Folders.Drafts or Folders.Outbox) &&
        !SyncBatch.Match(prefs.Block, message.Address);
    internal static bool Warning(MimeKit.HeaderList headers)
    {
        // A message may have passed through several filters. A later warning
        // still matters when a field occurs more than once.
        foreach (var header in headers)
        {
            if (header.Field.Equals("X-MS-Exchange-Organization-SCL", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(header.Value, out int level) && level >= 5) return true;
            if (header.Field.Equals("X-Forefront-Antispam-Report", StringComparison.OrdinalIgnoreCase) &&
                (header.Value.Length > 8192 || SpamFlag.IsMatch(header.Value))) return true;
            if (header.Field.Equals("X-Spam-Flag", StringComparison.OrdinalIgnoreCase) &&
                header.Value.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
    internal static bool Verified(ParsedMail data, Provider? provider) => data.Summary.Remote.Length > 0 &&
        !data.SenderMismatch && !data.ProviderWarning && provider.HasValue &&
        Aligned(data.Authentication, data.Summary.Address, provider.Value);
    internal static bool Trusted(Preferences prefs, ParsedMail data, Provider? provider) =>
        MayRequest(prefs, data.Summary) && prefs.SafePictures && Verified(data, provider) &&
        (!prefs.ListedPicturesOnly || SyncBatch.Match(prefs.Safe, data.Summary.Address));

    internal static bool PublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        var b = address.GetAddressBytes();
        if (b.Length == 4)
            return !(b[0] is 0 or 10 or 127 or >= 224 ||
                b[0] == 100 && b[1] is >= 64 and <= 127 ||
                b[0] == 169 && b[1] == 254 ||
                b[0] == 172 && b[1] is >= 16 and <= 31 ||
                b[0] == 192 && (b[1] is 0 or 168 || b[1] == 88 && b[2] == 99) ||
                b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100) ||
                b[0] == 203 && b[1] == 0 && b[2] == 113);
        // Global IPv6 unicast only. Exclude protocol, documentation and tunnel ranges.
        return b.Length == 16 && (b[0] & 0xe0) == 0x20 && address.ScopeId == 0 &&
            !(b[0] == 0x20 && (b[1] == 2 || b[1] == 1 && (b[2] < 2 || b[2] == 13 && b[3] == 184))) &&
            !(b[0] == 0x3f && b[1] == 0xff && (b[2] & 0xf0) == 0);
    }

    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        if (context.DnsEndPoint.Port != 443 || context.InitialRequestMessage.RequestUri is not { } uri ||
            !Allowed(uri) || !context.DnsEndPoint.Host.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException();
        var targets = await Dns.GetHostAddressesAsync(uri.IdnHost.TrimEnd('.') + ".", ct).ConfigureAwait(false);
        if (targets.Length == 0 || !targets.All(PublicAddress)) throw new HttpRequestException();
        // Pin this connection to the addresses just validated. SocketsHttpHandler
        // performs standard TLS verification using the original DNS name.
        foreach (var target in targets.Take(4))
        {
            var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(target, 443), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException();
    }

    static readonly Lazy<HttpClient> Client = new(() => new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, Credentials = null, MaxResponseDrainSize = 0,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        ConnectCallback = Connect, ActivityHeadersPropagator = null, MaxResponseHeadersLength = 24,
        ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(1), MaxConnectionsPerServer = 2,
        SslOptions = new SslClientAuthenticationOptions
        {
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.Online
        }
    }) { Timeout = TimeSpan.FromSeconds(10) });
    internal static async Task<byte[]?> Fetch(Uri address, int budget, CancellationToken token, HttpClient? test = null, Action? reading = null)
    {
        if (budget <= 0 || !Allowed(address)) return null;
        using var ct = CancellationTokenSource.CreateLinkedTokenSource(token);
        ct.CancelAfter(TimeSpan.FromSeconds(9));
        for (int hop = 0; hop <= 2; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Accept.ParseAdd(RustCore.Enabled ? "image/png,image/jpeg,image/gif,image/webp;q=0.7" : "image/png,image/jpeg,image/gif");
            using var response = await (test ?? Client.Value).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (hop == 2 || response.Headers.Location is not { } location || !Uri.TryCreate(address, location, out var next) ||
                    !Allowed(next) || next == address || !next.IdnHost.Equals(address.IdnHost, StringComparison.OrdinalIgnoreCase)) return null;
                address = next;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count != 0 ||
                response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() is not
                    (null or "image/jpeg" or "image/jpg" or "image/png" or "image/x-png" or "image/gif" or "image/webp" or "application/octet-stream"))
                return null;
            // Count even a bad signature against the message budget. Neither
            // the file extension nor the MIME type can bypass the decoder check.
            int limit = Math.Min(MaxBytes, budget);
            if (response.Content.Headers.ContentLength > limit) return null;
            reading?.Invoke();
            return await Network.Read(response, limit, ct.Token).ConfigureAwait(false);
        }
        return null;
    }
}
