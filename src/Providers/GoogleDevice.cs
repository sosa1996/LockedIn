using System.Security.Cryptography;
using static LockedIn.Network;

namespace LockedIn;

// Bound to one verified account in the DPAPI credential, never in account
// settings, the browser URL, a backup or a request. Each consent gets a new key.
internal sealed record GoogleDevice(string Host, string ClientId, string PrivateKey, string Nonce = "")
{
    public override string ToString() => nameof(GoogleDevice);

    internal static GoogleDevice Create(Account account, Credentials secrets)
    {
        if (!DesktopClient.UsesService(account) || secrets.ClientSecret != "" ||
            secrets.Refresh != "" || secrets.Device != null)
            throw Reconnect();
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] bytes = signer.ExportPkcs8PrivateKey();
        try { return new(DesktopClient.GoogleSignInHost!, account.ClientId, Convert.ToBase64String(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static ReconnectRequired Reconnect() => new(L(
        "Sign in to Google again from Settings → Accounts on this PC.",
        "سجّل الدخول إلى Google مجددًا من الإعدادات ثم الحسابات على هذا الجهاز."));

    internal static bool ValidNonce(string? s) => s is { Length: > 0 and <= 1024 } &&
        s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~' or '+' or '/' or '=');

    internal string Proof(string? code, string googleEndpoint)
    {
        using var signer = ECDsa.Create();
        try
        {
            var bytes = Convert.FromBase64String(PrivateKey);
            try
            {
                signer.ImportPkcs8PrivateKey(bytes, out int consumed);
                if (consumed != bytes.Length || signer.KeySize != 256)
                    throw Reconnect();
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            throw Reconnect();
        }

        var point = signer.ExportParameters(false).Q;
        var header = new
        {
            typ = "dpop+jwt", alg = "ES256",
            jwk = new { kty = "EC", crv = "P-256", x = B64(point.X!), y = B64(point.Y!) }
        };
        // Google binds the code exchange's jti to the authorization code.
        // Renewals require a different jti for every attempt, including a retry.
        var payload = new Dictionary<string, object>
        {
            ["jti"] = B64(code == null ? RandomNumberGenerator.GetBytes(32) : SHA256.HashData(Encoding.UTF8.GetBytes(code))),
            ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["htm"] = "POST",
            ["htu"] = googleEndpoint
        };
        if (ValidNonce(Nonce))
            payload["nonce"] = Nonce;
        string input = B64(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + B64(JsonSerializer.SerializeToUtf8Bytes(payload));
        return input + "." + B64(signer.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }
}

public static partial class OAuth
{
    // No caller-supplied URL, client secret, login hint or additional fields may
    // enter the hosted exchange. Old personal registrations remain direct.
    static async Task<(JsonElement Body, Credentials Secrets)> HostedExchange(Account a, Credentials c,
        Dictionary<string, string> fields, HttpClient client, CancellationToken ct)
    {
        bool renewal = fields["grant_type"] == "refresh_token";
        if (!DesktopClient.UsesService(a) || c.ClientSecret != "" ||
            c.Device is not { } device || device.Host != DesktopClient.GoogleSignInHost || device.ClientId != a.ClientId)
            throw GoogleDevice.Reconnect();
        var form = new Dictionary<string, string> { ["client_id"] = a.ClientId };
        string? code = null;
        if (renewal)
        {
            if (string.IsNullOrWhiteSpace(c.Refresh) || fields.GetValueOrDefault("refresh_token") != c.Refresh)
                throw GoogleDevice.Reconnect();
            form["grant_type"] = "refresh_token";
            form["refresh_token"] = c.Refresh;
        }
        else
        {
            if (fields["grant_type"] != "authorization_code" || c.Refresh.Length != 0)
                throw GoogleDevice.Reconnect();
            form["grant_type"] = "authorization_code";
            form["code"] = code = fields["code"];
            form["code_verifier"] = fields["code_verifier"];
            form["redirect_uri"] = fields["redirect_uri"];
        }
        for (int attempt = 0; ; ++attempt)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://" + DesktopClient.GoogleSignInHost + "/api/google/token")
                { Content = new FormUrlEncodedContent(form) };
            request.Headers.Add("DPoP", device.Proof(code, GoogleToken));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            string? nonce = response.Headers.TryGetValues("DPoP-Nonce", out var values) ? values.FirstOrDefault() : null;
            if (GoogleDevice.ValidNonce(nonce))
                device = device with { Nonce = nonce! };
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
                throw new ProviderFailure(response.StatusCode, "Google OAuth", (int)(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0));
            JsonElement body;
            try
            {
                body = JsonSerializer.Deserialize<JsonElement>(await Read(response, 65536, ct).ConfigureAwait(false), TokenJson);
            }
            catch (JsonException)
            {
                throw AccessProblem(Provider.Google, "temporarily_unavailable", renewal);
            }
            if (response.StatusCode == HttpStatusCode.OK)
                return (body, c with { Device = device });
            var error = body.Str("error");
            if (attempt == 0 && error == "use_dpop_nonce" && GoogleDevice.ValidNonce(nonce))
                continue;
            if (error is "invalid_client" or "unauthorized_client")
                throw AccessProblem(Provider.Google, "temporarily_unavailable", renewal);
            if (error == "invalid_dpop_proof")
                throw new UserProblem(L("Check your PC’s date and time, then try Google sign-in again.",
                    "تحقّق من تاريخ الجهاز ووقته ثم حاول تسجيل الدخول إلى Google مجددًا."));
            throw AccessProblem(Provider.Google, error, renewal);
        }
    }
}
