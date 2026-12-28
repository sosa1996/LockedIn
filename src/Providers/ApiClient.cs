using System.Net.Http.Headers;

namespace LockedIn;

public sealed class ProviderFailure(HttpStatusCode status, string service, int wait = 0) : Exception(service)
{
    public HttpStatusCode Status { get; } = status;
    public int WaitSeconds { get; } = wait;
    public string Friendly => Message + " · " + (int)Status + " · " + (Status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest => L("Check the account settings or reconnect to renew access.", "تحقق من إعدادات الحساب أو أعد الاتصال لتجديد الوصول."),
        HttpStatusCode.Forbidden => L("Access denied. Check scopes, consent and mailbox permissions.", "تم رفض الوصول. تحقق من الموافقة وأذونات صندوق البريد."),
        HttpStatusCode.TooManyRequests => L("Provider rate limit reached. Try again later.", "تم بلوغ حد الطلبات. حاول لاحقًا."),
        HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict => L("The item changed on the server. Sync before editing it again.", "تغيّر العنصر على الخادم. قم بالمزامنة قبل تحريره مجددًا."),
        HttpStatusCode.NotFound => L("The provider could not find this item.", "تعذر العثور على العنصر لدى المزوّد."),
        _ => L("The provider could not complete the request.", "تعذر على المزوّد إكمال الطلب.")
    });
}

public static class Network
{
    public static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        CheckCertificateRevocationList = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
        UseDefaultCredentials = false
    })
    {
        Timeout = TimeSpan.FromSeconds(90)
    };
    public static async Task<byte[]> Read(HttpResponseMessage response, int max, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > max)
            throw new UserProblem(L("Provider response exceeds the size limit.", "تجاوز رد المزوّد حد الحجم."));
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[65536];
        int n;
        while ((n = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + n > max)
                throw new UserProblem(L("Provider response exceeds the size limit.", "تجاوز رد المزوّد حد الحجم."));
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }
    public static string Escape(string s) => Uri.EscapeDataString(s);
    public static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] From64(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '='));
    public static string Str(this JsonElement x, string key) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(key, out var p) ? p.ValueKind switch
    {
        JsonValueKind.String => p.GetString() ?? "",
        JsonValueKind.Number => p.GetRawText(),
        _ => ""
    } : "";
    public static bool Bool(this JsonElement x, string key) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.True;
    public static JsonElement Obj(this JsonElement x, string key) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(key, out var p) ? p : default;
    public static IEnumerable<JsonElement> Arr(this JsonElement x, string key) => x.Obj(key).ValueKind == JsonValueKind.Array ? x.GetProperty(key).EnumerateArray() : Enumerable.Empty<JsonElement>();
}

public sealed class ApiClient(Account account, string token, HttpClient? client = null)
{
    public const string Graph = "https://graph.microsoft.com/v1.0/";
    public const string Gmail = "https://gmail.googleapis.com/gmail/v1/users/me/";
    public const string GoogleCalendar = "https://www.googleapis.com/calendar/v3/calendars/primary/";
    public Account Account { get; } = account;
    public string MailRoot => Account.Provider == Provider.Microsoft ? Graph + (string.IsNullOrEmpty(Account.Shared) ? "me/" : "users/" + Network.Escape(Account.Shared) + "/") : Gmail;
    public string CalendarRoot => Account.Provider == Provider.Google ? GoogleCalendar : Graph + "me/";
    readonly HttpClient http = client ?? Network.Client;
    internal bool Allowed(Uri u)
    {
        if (u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort || u.UserInfo != "" || u.Fragment != "")
            return false;
        if (Account.Provider == Provider.Microsoft)
            return u.Host == "graph.microsoft.com" && u.AbsolutePath.StartsWith("/v1.0/", StringComparison.Ordinal);
        return Account.Provider == Provider.Google && (u.Host == "gmail.googleapis.com" && (u.AbsolutePath.StartsWith("/gmail/v1/", StringComparison.Ordinal) ||
                u.AbsolutePath == "/upload/gmail/v1/users/me/messages/send") ||
            u.Host == "www.googleapis.com" && u.AbsolutePath.StartsWith("/calendar/v3/", StringComparison.Ordinal));
    }
    public async Task<byte[]> Request(string url, CancellationToken ct, HttpMethod? method = null, HttpContent? content = null, int max = 48 * 1024 * 1024, string? prefer = null, string? match = null)
    {
        using var r = new HttpRequestMessage(method ?? HttpMethod.Get, url) { Content = content };
        if (r.RequestUri == null || !r.RequestUri.IsAbsoluteUri || !Allowed(r.RequestUri))
            throw new UserProblem(L("Blocked an unexpected provider address.", "تم حظر عنوان غير متوقع للمزوّد."));
        if (match != null)
        {
            if (!EntityTagHeaderValue.TryParse(match, out var tag) || tag.Tag == "*")
                throw new FormatException();
            r.Headers.IfMatch.Add(tag);
        }
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (Account.Provider == Provider.Microsoft)
            r.Headers.TryAddWithoutValidation("Prefer", "IdType=\"ImmutableId\"" + (prefer != null ? ", " + prefer : ""));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(100));
        using var response = await http.SendAsync(r, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ProviderFailure(response.StatusCode, Account.Provider.ToString(), (int)(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0));
        return await Network.Read(response, max, timeout.Token).ConfigureAwait(false);
    }
    // Graph attachment sessions use a short-lived URL bearing their own authorization.
    // Do not forward the Graph token. Do not follow redirects or log this URL.
    internal static bool UploadEndpoint(Uri u) => u.IsAbsoluteUri && u.Scheme == Uri.UriSchemeHttps &&
        u.IsDefaultPort && u.UserInfo == "" && u.Fragment == "" && u.Host == "outlook.office.com" &&
        u.AbsolutePath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
        u.AbsolutePath.Contains("/AttachmentSessions", StringComparison.OrdinalIgnoreCase) && u.Query.Length > 1;
    internal async Task UploadAttachment(string url, byte[] bytes, CancellationToken ct)
    {
        if (Account.Provider != Provider.Microsoft || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !UploadEndpoint(uri))
            throw new UserProblem(L("Blocked an unexpected upload address.", "تم حظر عنوان رفع غير متوقع."));
        const int chunk = 2 * 1024 * 1024;
        for (int offset = 0; offset < bytes.Length;)
        {
            int length = Math.Min(chunk, bytes.Length - offset);
            using var request = new HttpRequestMessage(HttpMethod.Put, uri);
            request.Content = new ByteArrayContent(bytes, offset, length);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, bytes.Length);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(100));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new ProviderFailure(response.StatusCode, "Microsoft");
            int next = offset + length;
            if (next == bytes.Length && response.StatusCode == HttpStatusCode.Created)
                return;
            if (response.StatusCode != HttpStatusCode.OK || next >= bytes.Length)
                throw new FormatException();
            var ack = JsonSerializer.Deserialize<JsonElement>(await Network.Read(response, 65536, timeout.Token));
            var range = ack.Arr("nextExpectedRanges").FirstOrDefault();
            if (range.ValueKind != JsonValueKind.String || !int.TryParse(range.GetString()?.Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int at) || at != next)
                throw new FormatException();
            offset = next;
        }
        throw new FormatException();
    }
    public async Task<JsonElement> Json(string url, CancellationToken ct, HttpMethod? method = null, object? data = null, string? prefer = null, int max = 8 * 1024 * 1024, string? match = null)
    {
        var content = data == null ? null : new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json");
        byte[] bytes = await Request(url, ct, method, content, max, prefer, match).ConfigureAwait(false);
        return bytes.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(bytes);
    }
    public async Task CheckIdentity(CancellationToken ct)
    {
        var me = await Json(Account.Provider == Provider.Google ? Gmail + "profile" : Graph + "me?$select=mail,userPrincipalName", ct);
        string[] addresses = [me.Str("emailAddress"), me.Str("mail"), me.Str("userPrincipalName")];
        if (!addresses.Contains(Account.Email, StringComparer.OrdinalIgnoreCase))
            throw new UserProblem(L("The signed-in address does not match. Enter the provider's primary address, then add aliases separately.", "العنوان لا يطابق الحساب. أدخل العنوان الأساسي ثم أضف الأسماء المستعارة بشكل منفصل."));
        if (Account.Shared.Length > 0)
            await Json(MailRoot + "mailFolders/inbox?$select=id", ct);
    }
}
