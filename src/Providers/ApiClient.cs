using System.Buffers;
using System.Buffers.Text;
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
        static UserProblem TooLarge() => new(L("Provider response exceeds the size limit.", "تجاوز رد المزوّد حد الحجم."));
        var length = response.Content.Headers.ContentLength;
        if (length > max)
            throw TooLarge();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await ReadBounded(stream, length, max, TooLarge, token).ConfigureAwait(false);
    }

    // Known-length responses only need the final array. For decompressed or
    // chunked bodies, avoid growing a contiguous buffer to twice the payload.
    internal static async Task<byte[]> ReadBounded(Stream stream, long? length, int max, Func<UserProblem> tooLarge, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (length is null && stream.CanSeek)
            length = stream.Length - stream.Position;
        if (length is long bytes)
        {
            if (bytes < 0 || bytes > max)
                throw tooLarge();
            var result = new byte[bytes];
            await stream.ReadExactlyAsync(result, token).ConfigureAwait(false);
            if (await stream.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0)
                throw bytes == max ? tooLarge() : new InvalidDataException();
            return result;
        }
        const int chunk = 32768;
        List<byte[]> parts = [];
        int total = 0;
        try
        {
            while (true)
            {
                var part = ArrayPool<byte>.Shared.Rent(chunk);
                parts.Add(part);
                int filled = 0;
                while (filled < chunk)
                {
                    int capacity = Math.Min(chunk - filled, max - total);
                    if (capacity < chunk - filled) ++capacity;
                    int n = await stream.ReadAsync(part.AsMemory(filled, capacity), token).ConfigureAwait(false);
                    if (n == 0)
                    {
                        var result = new byte[total];
                        int offset = 0;
                        foreach (var piece in parts)
                        {
                            int count = Math.Min(chunk, total - offset);
                            piece.AsSpan(0, count).CopyTo(result.AsSpan(offset));
                            offset += count;
                        }
                        return result;
                    }
                    if (n > max - total)
                        throw tooLarge();
                    filled += n;
                    total += n;
                }
            }
        }
        finally
        {
            foreach (var part in parts)
                ArrayPool<byte>.Shared.Return(part, clearArray: true);
        }
    }
    public static string Escape(string s) => Uri.EscapeDataString(s);
    public static string B64(byte[] bytes) => Base64Url.EncodeToString(bytes);
    public static byte[] From64(string s) => Base64Url.DecodeFromChars(s);
    internal static byte[] DecodeMessage(ReadOnlySpan<byte> text)
    {
        int length = text.TrimEnd((byte)'=').Length;
        if (text.Length - length > 2 || length % 4 == 1) throw new FormatException();
        int size = length / 4 * 3 + (length % 4 == 0 ? 0 : length % 4 - 1);
        if (size > FileSafety.MaxMessage) throw new FormatException();
        var result = GC.AllocateUninitializedArray<byte>(size);
        if (Base64Url.DecodeFromUtf8(text, result) != size) throw new FormatException();
        return result;
    }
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
    // Mark only this bearer as unusable. A rejected write must never be replayed.
    internal volatile bool Rejected;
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
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            Rejected = true;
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
    public async Task CheckIdentity(CancellationToken ct, string expected = "")
    {
        bool google = Account.Provider == Provider.Google;
        var profile = google ? Gmail + "profile" : Graph + "me?$select=id,mail,userPrincipalName,displayName";
        if (!google && expected.Length > 0)
            profile += ",proxyAddresses";
        var me = await Json(profile, ct);
        string[] addresses = google ? [me.Str("emailAddress")] : [me.Str("mail"), me.Str("userPrincipalName")];
        // An Outlook sign-in alias may differ from the primary email and UPN. Trust
        // only SMTP aliases supplied by Graph. Never add them as send-as addresses.
        bool Matches(string address) => addresses.Contains(address, StringComparer.OrdinalIgnoreCase) ||
            !google && me.Obj("proxyAddresses") is { ValueKind: JsonValueKind.Array } aliases &&
            aliases.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String &&
                value.GetString() is { } alias && alias.StartsWith("smtp:", StringComparison.OrdinalIgnoreCase) &&
                alias[5..].Trim().Equals(address, StringComparison.OrdinalIgnoreCase));
        if (expected.Length > 0 && !Matches(expected))
            throw new UserProblem(L("You signed in with a different address. Choose the matching account, or clear the email field and select your provider.", "تم تسجيل الدخول بعنوان مختلف. اختر الحساب المطابق أو امسح حقل البريد واختر المزوّد."));
        if (Account.Email.Length > 0 && !Matches(Account.Email))
            throw new UserProblem(L("The signed-in address does not match. Enter the provider's primary address, then add aliases separately.", "العنوان لا يطابق الحساب. أدخل العنوان الأساسي ثم أضف الأسماء المستعارة بشكل منفصل."));
        var email = addresses.FirstOrDefault(ProviderOptions.AddressValid)
            ?? throw new UserProblem(L("This sign-in has no mailbox address. Choose another account.", "لا يوجد عنوان بريد لهذا الحساب. اختر حسابًا آخر."));

        if (!google)
        {
            // An address can be reassigned. Pin the Graph user ID after verifying the Inbox.
            // Older profiles without an ID must still match their saved email or UPN first.
            var user = me.Str("id");
            if (user.Length is 0 or > 256 || user.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
                Account.MicrosoftUserId.Length > 0 && !string.Equals(Account.MicrosoftUserId, user, StringComparison.Ordinal))
                throw new UserProblem(L("Microsoft couldn't verify the same account. Choose the original Microsoft account.",
                    "تعذّر على Microsoft التحقق من الحساب نفسه. اختر حساب Microsoft الأصلي."));
            string inboxId;
            try { inboxId = (await Json(MailRoot + "mailFolders/inbox?$select=id", ct)).Str("id"); }
            catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.Forbidden)
            {
                throw new UserProblem(Account.Shared.Length > 0
                    ? L("You need access to this shared mailbox. Ask its owner or your administrator.",
                        "تحتاج إلى إذن للوصول إلى صندوق البريد المشترك هذا. اطلبه من مالك الصندوق أو المسؤول.")
                    : L("Microsoft denied mailbox access. For a work or school account, ask your administrator to approve LockedIn.",
                        "رفضت Microsoft الوصول إلى صندوق البريد. لحساب العمل أو الدراسة، اطلب من المسؤول الموافقة على LockedIn."));
            }
            catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.NotFound) { inboxId = ""; }
            if (string.IsNullOrWhiteSpace(inboxId))
                throw new UserProblem(Account.Shared.Length > 0
                    ? L("Microsoft could not open this shared inbox. Check the address and your access.",
                        "تعذّر على Microsoft فتح صندوق الوارد المشترك. تحقق من العنوان وإذن الوصول.")
                    : L("Microsoft could not open this inbox. Choose an account with an Outlook.com or Microsoft 365 mailbox.",
                        "تعذّر على Microsoft فتح صندوق الوارد هذا. اختر حسابًا لديه صندوق بريد Outlook.com أو Microsoft 365."));
            Account.MicrosoftUserId = user;
        }
        if (Account.Email.Length == 0)
        {
            Account.Email = email;
            if (!google)
                Account.Display = Clean(me.Str("displayName"), 128);
        }
    }
}
