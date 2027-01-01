using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using static LockedIn.Network;

namespace LockedIn;

// Authorization code + S256 PKCE in the user's default browser. No webview or SDK
// telemetry, and no persistent listener. Only a random local port is open during sign-in.
public static partial class OAuth
{
    static string Microsoft(Account account) => account.MicrosoftPersonalOnly
        ? "https://login.microsoftonline.com/consumers/oauth2/v2.0/"
        : "https://login.microsoftonline.com/common/oauth2/v2.0/";
    const string GoogleAuth = "https://accounts.google.com/o/oauth2/v2/auth";
    const string GoogleToken = "https://oauth2.googleapis.com/token";
    internal sealed record Verified(ApiClient Session, Credentials Secrets, DateTimeOffset Expires);
    internal static async Task SignIn(Account a, Credentials c, CancellationToken ct, Action<Verified> save,
        Action<string>? launch = null, HttpClient? transport = null, string hint = "", bool calendarByDefault = false)
    {
        ct.ThrowIfCancellationRequested();
        ProviderOptions.ValidateClient(a.Provider, a.ClientId);
        if (a.Email.Length > 0 || a.Shared.Length > 0)
            ProviderOptions.Validate(a, c, true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        bool google = a.Provider == Provider.Google;
        string verifier = B64(RandomNumberGenerator.GetBytes(48)), state = B64(RandomNumberGenerator.GetBytes(32));
        string challenge = B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        listener.Start(4);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // Browsers can resolve Microsoft's localhost redirect to either family.
        // Keep the registered URI and bind exclusively to the two loopback addresses.
        using var ipv6 = google ? null : LocalIPv6(port);
        string host = (google ? "127.0.0.1" : "localhost") + ":" + port;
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
            ["prompt"] = google ? "select_account consent" : "select_account"
        };
        string expected = a.Email.Length > 0 ? a.Email : hint;
        if (expected.Length > 0)
        {
            if (!ProviderOptions.AddressValid(expected))
                throw new UserProblem(L("Check your email address.", "تحقق من عنوان بريدك الإلكتروني."));
            query["login_hint"] = expected;
            if (google)
                query["prompt"] = "consent";
            else
                query.Remove("prompt");
        }
        if (google)
            query["access_type"] = "offline";
        else
            query["response_mode"] = "query";
        var url = (google ? GoogleAuth : Microsoft(a) + "authorize") + "?" + string.Join("&", query.Select(p => Escape(p.Key) + "=" + Escape(p.Value)));
        try
        {
            if (launch == null)
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else
                launch(url);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new UserProblem(L("Windows couldn’t open your browser. Check your default browser and try again.", "لم يتمكن Windows من فتح المتصفح. تحقق من المتصفح الافتراضي وحاول مجددًا."));
        }
        try
        {
            await Listen(listener, ipv6, host, state, timeout.Token, async response =>
            {
                if (response.Error.Length != 0)
                    throw AccessProblem(a.Provider, response.Error, false);
                if (DesktopClient.UsesService(a))
                    c = c with { Device = GoogleDevice.Create(a, c) };
                var result = await Exchange(a, c, new()
                {
                    ["code"] = response.Code,
                    ["redirect_uri"] = redirect,
                    ["code_verifier"] = verifier,
                    ["grant_type"] = "authorization_code"
                }, timeout.Token, transport, calendarByDefault).ConfigureAwait(false);
                await result.Session.CheckIdentity(timeout.Token, expected).ConfigureAwait(false);
                ProviderOptions.Validate(a, result.Secrets, true);
                timeout.Token.ThrowIfCancellationRequested();
                save(new Verified(result.Session, result.Secrets, result.Expires));
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UserProblem(L("Sign-in timed out. Start again and keep LockedIn open while you sign in.", "انتهت مهلة تسجيل الدخول. ابدأ مجددًا واترك LockedIn مفتوحًا أثناء تسجيل الدخول."));
        }
    }
    internal sealed record BrowserResponse(string Code, string Error)
    {
        public override string ToString() => nameof(BrowserResponse);
    }
    internal static BrowserResponse? Callback(string request, string host, string state)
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
        if (q.GetValues("state") is not [var received] || received != state || start[1].Contains('#'))
            return null;
        var codes = q.GetValues("code");
        var errors = q.GetValues("error");
        if (codes == null && errors is [var error] && !string.IsNullOrWhiteSpace(error))
            return new("", error);
        if (errors == null && codes is [var code] && code.Length is > 0 and < 10000 &&
            !code.Any(x => char.IsControl(x) || char.IsWhiteSpace(x)))
            return new(code, "");
        return null;
    }
    static TcpListener? LocalIPv6(int port)
    {
        if (!Socket.OSSupportsIPv6)
            return null;
        TcpListener? socket = null;
        try
        {
            socket = new TcpListener(IPAddress.IPv6Loopback, port) { ExclusiveAddressUse = true };
            socket.Server.DualMode = false;
            socket.Start(4);
            return socket;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressNotAvailable or
            SocketError.AddressFamilyNotSupported or SocketError.ProtocolNotSupported)
        {
            socket?.Dispose();
            return null;
        }
        catch
        {
            socket?.Dispose();
            throw;
        }
    }

    static async Task<(TcpClient Socket, BrowserResponse Response)> Receive(TcpListener listener, string host, string state, CancellationToken ct)
    {
        while (true)
        {
            var socket = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            bool transfer = false;
            try
            {
                var stream = socket.GetStream();
                using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
                read.CancelAfter(4000);
                byte[] buffer = new byte[16384];
                int total = 0;
                while (total < buffer.Length)
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(total), read.Token).ConfigureAwait(false);
                    if (n == 0)
                        break;
                    total += n;
                    if (buffer.AsSpan(0, total).IndexOf("\r\n\r\n"u8) >= 0)
                        break;
                }
                var response = Callback(Encoding.ASCII.GetString(buffer, 0, total), host, state);
                if (response == null)
                {
                    await Reply(stream, false).ConfigureAwait(false);
                    continue;
                }
                transfer = true;
                return (socket, response);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (IOException) when (!ct.IsCancellationRequested) { }
            catch (InvalidOperationException) when (!socket.Connected && !ct.IsCancellationRequested) { }
            finally
            {
                if (!transfer)
                    socket.Dispose();
            }
        }
    }

    static async Task Listen(TcpListener ipv4, TcpListener? ipv6, string host, string state, CancellationToken ct, Func<BrowserResponse, Task> finish)
    {
        // A browser can preconnect before issuing its GET. Permit a second, bounded
        // read on each address, then close every other socket before redeeming a code.
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        TcpListener[] sockets = ipv6 == null ? [ipv4, ipv4] : [ipv4, ipv4, ipv6, ipv6];
        var readers = sockets.Select(s => Receive(s, host, state, waiting.Token)).ToArray();
        var first = await Task.WhenAny(readers).ConfigureAwait(false);
        waiting.Cancel();
        ipv4.Stop();
        ipv6?.Stop();
        foreach (var other in readers)
        {
            if (other == first)
                continue;
            try { (await other.ConfigureAwait(false)).Socket.Dispose(); }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or IOException or ObjectDisposedException) { }
        }
        var (socket, response) = await first.ConfigureAwait(false);
        using var accepted = socket;
        var stream = accepted.GetStream();
        bool saved = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            await finish(response).ConfigureAwait(false);
            saved = true;
        }
        finally
        {
            // Closing a tab after consent must not undo a successful connection.
            await Reply(stream, saved).ConfigureAwait(false);
        }
    }
    static async Task Reply(NetworkStream stream, bool saved)
    {
        string title = saved ? L("You're signed in", "تم تسجيل الدخول") : L("Sign-in incomplete", "لم يكتمل تسجيل الدخول");
        string detail = saved ? L("Your mailbox is ready in LockedIn. You can close this tab.", "بريدك جاهز في LockedIn. يمكنك إغلاق هذه الصفحة.")
            : L("Return to LockedIn to try again.", "عد إلى LockedIn للمحاولة مجددًا.");
        // Remove provider query parameters from browser history. Only a new,
        // single-entry tab may attempt to close itself after the database commit.
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        string close = saved ? "if (history.length === 1) window.close();" : "";
        var page = $$"""
            <!doctype html><html lang="{{L("en", "ar")}}" dir="{{L("ltr", "rtl")}}">
            <meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>LockedIn</title><style>
            body {margin:0;min-height:100vh;display:grid;place-items:center;background:#f4f7fb;color:#162841;font:17px/1.5 'Segoe UI',sans-serif}
            main {background:white;border:1px solid #dce5ef;border-radius:16px;padding:36px;margin:20px;max-width:26em}
            b {color:#0f6cbd} h1 {margin:16px 0 6px;font-size:28px} p {margin:0}
            </style><main><b>LockedIn</b><h1>{{title}}</h1><p>{{detail}}</p></main>
            <script nonce="{{nonce}}">history.replaceState(null, "", "/"); {{close}}</script></html>
            """;
        var bytes = Encoding.UTF8.GetBytes(page);
        var headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + (saved ? "200 OK" : "400 Bad Request") +
            "\r\nContent-Type: text/html; charset=utf-8\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; script-src 'nonce-" +
            nonce + "'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\nContent-Length: " + bytes.Length + "\r\n\r\n");
        try
        {
            using var write = new CancellationTokenSource(2000);
            await stream.WriteAsync(headers, write.Token).ConfigureAwait(false);
            await stream.WriteAsync(bytes, write.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
    }
    internal static async Task<(ApiClient Session, Credentials Secrets, DateTimeOffset Expires)> Exchange(Account a, Credentials c, Dictionary<string, string> fields, CancellationToken ct, HttpClient? transport = null, bool calendarByDefault = false)
    {
        ct.ThrowIfCancellationRequested();
        ProviderOptions.ValidateClient(a.Provider, a.ClientId);
        bool renewal = fields["grant_type"] == "refresh_token";
        var google = a.Provider == Provider.Google;
        fields["client_id"] = a.ClientId;
        fields.Remove("client_secret");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        JsonElement body;
        if (c.Device != null || DesktopClient.UsesService(a))
            (body, c) = await HostedExchange(a, c, fields, transport ?? Client, timeout.Token).ConfigureAwait(false);
        else
        {
            // Never forward a supplied secret to Microsoft or the hosted service.
            if (google && !string.IsNullOrWhiteSpace(c.ClientSecret))
                fields["client_secret"] = c.ClientSecret;
            if (!google)
                fields["scope"] = ProviderOptions.Scope(a);
            var content = new FormUrlEncodedContent(fields);
            fields.Remove("client_secret");
            using var request = new HttpRequestMessage(HttpMethod.Post, google ? GoogleToken : Microsoft(a) + "token") { Content = content };
            using var res = await (transport ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                throw await TokenFailure(res, a, renewal, timeout.Token).ConfigureAwait(false);
            body = JsonSerializer.Deserialize<JsonElement>(await Read(res, 65536, timeout.Token).ConfigureAwait(false), TokenJson);
        }
        var token = body.Str("access_token");
        string refresh = body.Str("refresh_token");
        if (refresh.Length == 0 && renewal)
            refresh = c.Refresh;
        if (string.IsNullOrWhiteSpace(refresh) || refresh.Any(char.IsControl) || string.IsNullOrWhiteSpace(token) ||
            token.Any(x => char.IsControl(x) || char.IsWhiteSpace(x)) || !string.Equals(body.Str("token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new ReconnectRequired(L("The provider did not grant offline access. Reconnect and allow the requested permissions.", "لم يمنح المزوّد وصولًا دون اتصال. أعد الاتصال وامنح الأذونات المطلوبة."));
        CheckGrant(a, body, !renewal && calendarByDefault);
        int ttl = int.TryParse(body.Str("expires_in"), out int expires) ? Math.Clamp(expires, 30, 86400) : 300;
        return (new ApiClient(a, token, transport), c with
        {
            Refresh = refresh,
            ClientSecret = google ? c.ClientSecret : "",
            Password = "",
            OutPassword = ""
        }, DateTimeOffset.UtcNow.AddSeconds(ttl));
    }
    internal static Task<(ApiClient Session, Credentials Secrets, DateTimeOffset Expires)> Renew(Account a, Credentials c, CancellationToken ct, HttpClient? transport = null) =>
        Exchange(a, c, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = c.Refresh
        }, ct, transport);
}

public sealed class Sessions
{
    sealed record Cached(ApiClient Api, DateTimeOffset Expires);
    sealed class Slot
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public volatile Cached? Session;
        public volatile bool NeedsSignIn;
    }
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Slot> slots = new();
    readonly Vault vault;
    readonly HttpClient? transport;
    public Sessions(Vault vault) : this(vault, null) { }
    internal Sessions(Vault vault, HttpClient? transport)
    {
        this.vault = vault;
        this.transport = transport;
    }
    public bool NeedsSignIn(string id) => slots.TryGetValue(id, out var slot) && slot.NeedsSignIn;
    public void Forget(string id) => slots.TryRemove(id, out _);

    // Replacing the entire slot prevents a late response from an old sign-in
    // invalidating the current session, even if the provider reuses a refresh token.
    internal void Remember(OAuth.Verified result) =>
        slots[result.Session.Account.Id] = new Slot { Session = new(result.Session, result.Expires) };

    public async Task<ApiClient> Get(Account a, CancellationToken ct)
    {
        var slot = slots.GetOrAdd(a.Id, _ => new Slot());
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            void CheckCurrent(Credentials? previous = null)
            {
                ct.ThrowIfCancellationRequested();
                if (!slots.TryGetValue(a.Id, out var current) || current != slot ||
                    previous != null && (!vault.HasAccount(a.Id) || vault.Secrets(a.Id) != previous))
                    throw new OperationCanceledException();
            }
            CheckCurrent();
            if (slot.Session is { Api.Rejected: false } entry && entry.Expires > DateTimeOffset.UtcNow.AddMinutes(3))
                return entry.Api;
            var c = vault.Secrets(a.Id);
            try
            {
                var result = await OAuth.Renew(a, c, ct, transport).ConfigureAwait(false);
                vault.Atomic(() =>
                {
                    CheckCurrent(c);
                    if (result.Secrets != c)
                        vault.SaveSecrets(a.Id, result.Secrets);
                });
                slot.Session = new(result.Session, result.Expires);
                slot.NeedsSignIn = false;
                return result.Session;
            }
            catch (ReconnectRequired)
            {
                CheckCurrent(c);
                slot.Session = null;
                slot.NeedsSignIn = true;
                throw;
            }
        }
        finally { slot.Gate.Release(); }
    }
}
