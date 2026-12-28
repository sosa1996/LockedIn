using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using static LockedIn.Network;

namespace LockedIn;

// Authorization code + S256 PKCE in the user's default browser. No webview or SDK
// telemetry, and no persistent listener. Only a random local port is open during sign-in.
public static class OAuth
{
    const string Microsoft = "https://login.microsoftonline.com/common/oauth2/v2.0/";
    const string GoogleAuth = "https://accounts.google.com/o/oauth2/v2/auth";
    const string GoogleToken = "https://oauth2.googleapis.com/token";
    public static async Task<(ApiClient Session, Credentials Secrets)> SignIn(Account a, Credentials c, CancellationToken ct)
    {
        ProviderOptions.Validate(a, c, true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        bool google = a.Provider == Provider.Google;
        string verifier = B64(RandomNumberGenerator.GetBytes(48)), state = B64(RandomNumberGenerator.GetBytes(32));
        string challenge = B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        listener.Start(4);
        string host = (google ? "127.0.0.1" : "localhost") + ":" + ((IPEndPoint)listener.LocalEndpoint).Port;
        var redirect = "http://" + host + "/";
        var query = new Dictionary<string, string>
        {
            ["client_id"] = a.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirect,
            ["state"] = state,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["scope"] = ProviderOptions.Scope(a),
            ["login_hint"] = a.Email,
            ["prompt"] = google ? "consent" : "select_account"
        };
        if (google)
            query["access_type"] = "offline";
        else
            query["response_mode"] = "query";
        var url = (google ? GoogleAuth : Microsoft + "authorize") + "?" + string.Join("&", query.Select(p => Escape(p.Key) + "=" + Escape(p.Value)));
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        var code = await Listen(listener, host, state, timeout.Token).ConfigureAwait(false);
        listener.Stop();
        var result = await Exchange(a, c, new()
        {
            ["code"] = code,
            ["redirect_uri"] = redirect,
            ["code_verifier"] = verifier,
            ["grant_type"] = "authorization_code"
        }, timeout.Token);
        await result.Session.CheckIdentity(timeout.Token);
        return (result.Session, result.Secrets);
    }
    internal static string? Callback(string request, string host, string state)
    {
        var stop = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (stop < 0)
            return null;
        var lines = request[..stop].Split("\r\n");
        var start = lines[0].Split(' ');
        var hosts = lines.Skip(1).Where(v => v.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (start.Length != 3 || start[0] != "GET" || start[2] is not ("HTTP/1.0" or "HTTP/1.1") ||
            !start[1].StartsWith("/?", StringComparison.Ordinal) || hosts.Length != 1 ||
            !hosts[0][5..].Trim().Equals(host, StringComparison.OrdinalIgnoreCase))
            return null;
        var q = System.Web.HttpUtility.ParseQueryString(start[1].Substring(2));
        if (q.GetValues("state") is not [var received] || received != state || q.GetValues("code") is { Length: > 1 })
            return null;
        if (!string.IsNullOrWhiteSpace(q["error"]))
            return "";
        var code = q["code"];
        return code?.Length is > 0 and < 10000 ? code : null;
    }
    static async Task<string> Listen(TcpListener listener, string host, string state, CancellationToken ct)
    {
        while (true)
        {
            using var socket = await listener.AcceptTcpClientAsync(ct);
            using var clientTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            clientTimeout.CancelAfter(4000);
            try
            {
                await using var stream = socket.GetStream();
                byte[] buffer = new byte[16384];
                int total = 0;
                while (total < buffer.Length)
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(total), clientTimeout.Token);
                    if (n == 0)
                        break;
                    total += n;
                    if (buffer.AsSpan(0, total).IndexOf("\r\n\r\n"u8) >= 0)
                        break;
                }
                var code = Callback(Encoding.ASCII.GetString(buffer, 0, total), host, state);
                string message = code?.Length > 0 ? L("Return to LockedIn to finish signing in. You can close this tab.", "عد إلى LockedIn لإكمال تسجيل الدخول. يمكنك إغلاق علامة التبويب.") :
                    L("The sign-in request was not accepted. Return to LockedIn.", "لم يتم قبول طلب تسجيل الدخول. عد إلى LockedIn.");
                var bytes = Encoding.UTF8.GetBytes(message);
                var headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + (code == null ? "400 Bad Request" : "200 OK") + "\r\nContent-Type: text/plain; charset=utf-8\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\nContent-Length: " + bytes.Length + "\r\n\r\n");
                await stream.WriteAsync(headers, clientTimeout.Token);
                await stream.WriteAsync(bytes, clientTimeout.Token);
                if (code == null)
                    continue;
                if (code.Length == 0)
                    throw new UserProblem(L("The provider declined sign-in or consent was canceled.", "رفض المزوّد تسجيل الدخول أو أُلغيت الموافقة."));
                return code;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (IOException) when (!ct.IsCancellationRequested) { }
        }
    }
    internal static async Task<(ApiClient Session, Credentials Secrets, DateTimeOffset Expires)> Exchange(Account a, Credentials c, Dictionary<string, string> fields, CancellationToken ct, HttpClient? transport = null)
    {
        var google = a.Provider == Provider.Google;
        fields["client_id"] = a.ClientId;
        if (google && !string.IsNullOrWhiteSpace(c.ClientSecret))
            fields["client_secret"] = c.ClientSecret;
        if (!google)
            fields["scope"] = ProviderOptions.Scope(a);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var request = new HttpRequestMessage(HttpMethod.Post, google ? GoogleToken : Microsoft + "token") { Content = new FormUrlEncodedContent(fields) };
        using var res = await (transport ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new ProviderFailure(res.StatusCode, a.Provider + " OAuth");
        var body = JsonSerializer.Deserialize<JsonElement>(await Read(res, 65536, timeout.Token));
        var token = body.Str("access_token");
        string refresh = body.Str("refresh_token");
        if (refresh.Length == 0 && fields["grant_type"] == "refresh_token")
            refresh = c.Refresh;
        if (refresh.Length == 0 || token.Length == 0 || !string.Equals(body.Str("token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new UserProblem(L("The provider did not grant offline access. Reconnect and allow the requested permissions.", "لم يمنح المزوّد وصولًا دون اتصال. أعد الاتصال وامنح الأذونات المطلوبة."));
        int ttl = int.TryParse(body.Str("expires_in"), out int expires) ? Math.Clamp(expires, 30, 86400) : 300;
        return (new ApiClient(a, token, transport), c with
        {
            Refresh = refresh,
            Password = "",
            OutPassword = ""
        }, DateTimeOffset.UtcNow.AddSeconds(ttl));
    }
    public static Task<(ApiClient Session, Credentials Secrets, DateTimeOffset Expires)> Renew(Account a, Credentials c, CancellationToken ct) =>
        Exchange(a, c, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = c.Refresh
        }, ct);
}

public sealed class Sessions(Vault vault)
{
    readonly Dictionary<string, (ApiClient Api, DateTimeOffset Exp)> cache = [];
    readonly SemaphoreSlim gate = new(1, 1);
    public void Forget(string id)
    {
        lock (cache)
            cache.Remove(id);
    }
    public async Task<ApiClient> Get(Account a, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (cache)
            if (cache.TryGetValue(a.Id, out var item) && item.Exp > DateTimeOffset.UtcNow.AddMinutes(3))
                return item.Api;
            var c = vault.Secrets(a.Id);
            var result = await OAuth.Renew(a, c, ct).ConfigureAwait(false);
            if (!vault.HasAccount(a.Id))
                throw new OperationCanceledException();
            if (result.Secrets != c)
                vault.SaveSecrets(a.Id, result.Secrets);
            lock (cache)
                cache[a.Id] = (result.Session, result.Expires);
            return result.Session;
        }
        finally { gate.Release(); }
    }
}
