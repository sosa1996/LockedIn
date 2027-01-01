using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using LockedIn;

namespace LockedIn.Tests;

internal static partial class Program
{
    // Explicit opt-in only. Exercise the actual Windows transport and signing
    // code against the configured service without opening a browser or profile.
    static async Task HostedGoogleProbe()
    {
        Check(DesktopClient.HostedGoogle, "hosted Google registration is present");
        var account = new Account
        {
            Provider = Provider.Google, ClientId = DesktopClient.Bundled(Provider.Google)!.Id, SyncCalendar = true
        };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        foreach (bool renewal in new[] { false, true })
        {
            string dummy = "invalid-" + Network.B64(RandomNumberGenerator.GetBytes(32));
            var credentials = new Credentials { Device = GoogleDevice.Create(account, new()) };
            bool rejected = false;
            try
            {
                if (renewal)
                    await OAuth.Renew(account, credentials with { Refresh = dummy }, deadline.Token);
                else
                    await OAuth.Exchange(account, credentials, new()
                    {
                        ["grant_type"] = "authorization_code", ["code"] = dummy,
                        ["redirect_uri"] = "http://127.0.0.1:50123/",
                        ["code_verifier"] = Network.B64(RandomNumberGenerator.GetBytes(48))
                    }, deadline.Token);
            }
            catch (UserProblem ex) when (renewal
                ? ex is ReconnectRequired && ex.Message.StartsWith("Access expired", StringComparison.Ordinal)
                : ex.Message.StartsWith("This sign-in has expired", StringComparison.Ordinal))
            {
                rejected = true;
            }
            Check(rejected, renewal ? "Windows received invalid_grant for a synthetic refresh token" :
                "Windows received invalid_grant for a synthetic authorization code");
        }
    }

    static async Task HostedGoogleTests()
    {
        Check(DesktopClient.ValidHost("signin.example.invalid") &&
            new[] { "localhost", "http://a.example", "127.0.0.1", "a.example:443", "a.example.", "a.example/path",
                "a.example@b.example", "x%2f.example", "host.invalid\n", "-test.example", "a..example" }
                .All(s => !DesktopClient.ValidHost(s)), "only a fixed DNS hostname can identify the hosted sign-in service");
        if (!DesktopClient.HostedGoogle)
            return;
        var account = new Account { Email = "first@example.invalid", Provider = Provider.Google, ClientId = DesktopClient.Bundled(Provider.Google)!.Id };
        var device = GoogleDevice.Create(account, new());
        var credential = new Credentials { Device = device };
        string? lastId = null, publicX = null;
        const string code = "4/fake+code";
        bool safe = true;
        int calls = 0;
        using var handler = new Simulated((request, text) =>
        {
            calls++;
            var fields = HttpUtility.ParseQueryString(text);
            var proof = request.Headers.GetValues("DPoP").Single().Split('.');
            var header = JsonSerializer.Deserialize<JsonElement>(Network.From64(proof[0]));
            var key = header.GetProperty("jwk");
            var claims = JsonSerializer.Deserialize<JsonElement>(Network.From64(proof[1]));
            var x = key.GetProperty("x").GetString()!;
            publicX ??= x;
            using var verifier = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = Network.From64(x), Y = Network.From64(key.GetProperty("y").GetString()!) }
            });
            string id = claims.GetProperty("jti").GetString()!;
            string nonce = claims.TryGetProperty("nonce", out var n) ? n.GetString()! : "";
            safe &= request.RequestUri!.AbsoluteUri == "https://" + DesktopClient.GoogleSignInHost + "/api/google/token" &&
                request.Method == HttpMethod.Post && request.Headers.Authorization == null && !request.Headers.Contains("Cookie") &&
                fields["client_id"] == account.ClientId && fields["client_secret"] == null && fields["scope"] == null &&
                fields["login_hint"] == null && !text.Contains(device.PrivateKey) && publicX == x &&
                header.GetProperty("typ").GetString() == "dpop+jwt" && header.GetProperty("alg").GetString() == "ES256" &&
                key.GetProperty("crv").GetString() == "P-256" && !key.TryGetProperty("d", out _) &&
                claims.GetProperty("htm").GetString() == "POST" &&
                claims.GetProperty("htu").GetString() == "https://oauth2.googleapis.com/token" &&
                Math.Abs(claims.GetProperty("iat").GetInt64() - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) < 60 &&
                verifier.VerifyData(Encoding.ASCII.GetBytes(proof[0] + "." + proof[1]), Network.From64(proof[2]),
                    HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation) &&
                id != lastId && (calls == 1 ? fields.Count == 5 && fields["code"] == code &&
                    id == Network.B64(SHA256.HashData(Encoding.UTF8.GetBytes(code))) && nonce.Length == 0 :
                    fields.Count == 3 && fields["refresh_token"] == "fake-refresh" && nonce == "nonce-" + (calls - 1));
            lastId = id;
            var response = calls switch
            {
                1 => ReplyJson(new { token_type = "Bearer", access_token = "fake-access", refresh_token = "fake-refresh", expires_in = 3600 }),
                3 => ReplyJson(new { token_type = "Bearer", access_token = "fake-next", expires_in = 3600 }),
                _ => ReplyJson(new { error = "use_dpop_nonce", error_description = "must not leak" }, HttpStatusCode.BadRequest)
            };
            response.Headers.Add("DPoP-Nonce", "nonce-" + calls);
            return response;
        });
        using var client = new HttpClient(handler);
        var first = await OAuth.Exchange(account, credential, new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = "http://127.0.0.1:50123/",
            ["code_verifier"] = new string('a', 64), ["client_secret"] = "ignore", ["login_hint"] = account.Email, ["scope"] = "ignore"
        }, CancellationToken.None, client);
        Check(calls == 1 && safe && first.Secrets.Device?.Nonce == "nonce-1" && first.Secrets.ClientSecret == "" &&
            !device.ToString().Contains(device.PrivateKey) && !first.Secrets.ToString().Contains(device.PrivateKey),
            "hosted exchange uses a code-bound ES256 proof and never sends a client secret, key or typed address");
        string dir = Path.Combine(Root, "hosted-google");
        using (var vault = new Vault(dir))
        {
            vault.SaveAccount(account, first.Secrets);
            new DesktopClient("other.apps.googleusercontent.com", "private").Save(vault, Provider.Google);
            Check(DesktopClient.Require(vault, Provider.Google).Id == account.ClientId &&
                DesktopClient.Require(vault, Provider.Google, account).Secret == "",
                "an older local registration cannot override hosted sign-in for new or hosted Google accounts");
        }
        using (var vault = new Vault(dir))
        {
            var saved = vault.Secrets(account.Id);
            Check(saved == first.Secrets && saved.Device != null, "Windows-protected Google key and refresh token survive restart");
            var renewed = await OAuth.Renew(account, saved, CancellationToken.None, client);
            Check(calls == 3 && safe && renewed.Secrets.Refresh == saved.Refresh && renewed.Secrets.Device?.Nonce == "nonce-3",
                "Google renewal uses a fresh proof on one nonce challenge and keeps the bound refresh token");
            bool limited = false;
            try { await OAuth.Renew(account, renewed.Secrets, CancellationToken.None, client); }
            catch (UserProblem ex) { limited = !ex.Message.Contains("must not leak"); }
            Check(limited && calls == 5 && safe, "repeated nonce challenges stop after one retry without exposing provider details");
            async Task<bool> Blocked(Account a, Credentials c)
            {
                try { await OAuth.Renew(a, c, CancellationToken.None, client); return false; }
                catch (ReconnectRequired) { return true; }
            }
            Check(await Blocked(account, saved with { Device = null }) &&
                await Blocked(account, saved with { ClientSecret = "private" }) &&
                await Blocked(account, saved with { Device = device with { Host = "other.invalid" } }) &&
                await Blocked(account, saved with { Device = device with { ClientId = "other" } }) &&
                await Blocked(account, saved with { Device = device with { PrivateKey = "invalid" } }) &&
                await Blocked(account with { PersonalOAuth = true }, saved) &&
                await Blocked(account with { Provider = Provider.Microsoft, ClientId = Guid.NewGuid().ToString() }, saved) &&
                calls == 5, "wrong provider, changed build, old private credential or lost key stops renewal before any request");
            var personal = account with { Id = Guid.NewGuid().ToString(), PersonalOAuth = true, ClientId = "private.apps.googleusercontent.com" };
            var local = new Credentials(Refresh: "old", ClientSecret: "owner");
            vault.SaveAccount(personal, local);
            using var direct = new Simulated((r, body) =>
            {
                safe &= r.RequestUri!.AbsoluteUri == "https://oauth2.googleapis.com/token" && !r.Headers.Contains("DPoP") &&
                    HttpUtility.ParseQueryString(body)["client_secret"] == local.ClientSecret;
                return ReplyJson(new { token_type = "Bearer", access_token = "old-direct" });
            });
            using var oldClient = new HttpClient(direct);
            var result = await OAuth.Renew(personal, local, CancellationToken.None, oldClient);
            Check(safe && result.Secrets == local && DesktopClient.Require(vault, Provider.Google, personal).Secret == "owner",
                "existing personal Google registration reconnects and renews directly with Google");
            vault.RemoveAccount(account.Id);
            Check(vault.ReadProtected<Credentials>("credential", account.Id) == null && vault.Secrets(personal.Id) == local,
                "disconnecting hosted Gmail removes its key and token without changing another mailbox");
        }
    }
}
