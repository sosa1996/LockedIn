using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using LockedIn;

namespace LockedIn.Tests;

internal static partial class Program
{
    static async Task OAuthLifecycle(Account ms, Account gmail)
    {
        var ct = CancellationToken.None;
        const string gmailScope = "https://www.googleapis.com/auth/gmail.modify";
        const string graph = "https://graph.microsoft.com/";
        const string host = "localhost:49152";
        const string reply = "GET /?state=expected&{0} HTTP/1.1\r\nHost: localhost:49152\r\n\r\n";
        OAuth.BrowserResponse? Callback(string query) => OAuth.Callback(string.Format(reply, query), host, "expected");
        Check(new[] { "code=x&state=expected", "code=x&error=access_denied", "error=x&error=y", "code=%0d%0a", "code=x#frag", "code=" }
            .All(q => Callback(q) == null) && Callback("error=access_denied&error_description=discard") is { Code: "", Error: "access_denied" },
            "ambiguous or malformed callbacks rejected, decline code kept without provider detail");
        var grant = new Credentials(Refresh: "previous-refresh", ClientSecret: "previous-secret");
        Check(!grant.ToString().Contains("previous-") && !Callback("code=sensitive")!.ToString().Contains("sensitive") &&
            !new DesktopClient("client", "previous-secret").ToString().Contains("previous-"), "credentials, registration and callback redact values when formatted");
        static object Token(string scope) => new { access_token = "test-token", token_type = "Bearer", scope, expires_in = 3600 };
        async Task<string> Outcome(Account a, object body, HttpStatusCode status = HttpStatusCode.OK, bool renewal = true)
        {
            using var handler = new Simulated((_, _) => ReplyJson(body, status));
            using var client = new HttpClient(handler);
            try
            {
                var result = await OAuth.Exchange(a, grant, new() { ["grant_type"] = renewal ? "refresh_token" : "authorization_code" }, ct, client);
                return result.Secrets.Refresh == grant.Refresh ? "preserved" : "changed";
            }
            catch (Exception ex) when (ex is UserProblem or ProviderFailure)
            {
                return Problems.Describe(ex);
            }
        }
        Check(await Outcome(gmail, Token(gmailScope)) == "preserved" &&
            await Outcome(ms, Token("Mail.Send " + graph + "User.Read " + graph + "Mail.ReadWrite openid")) == "preserved",
            "renewal without rotation preserves the prior token and recognizes fully qualified Graph scopes");
        Check((await Outcome(gmail, Token(gmailScope), renewal: false)).Contains("offline access"),
            "a new connection requires its own refresh token");
        Check((await Outcome(gmail, Token(gmailScope.ToUpperInvariant()))).Contains("Mail access") &&
            (await Outcome(ms, Token("User.Read Mail.Send https://wrong.invalid/Mail.ReadWrite"))).Contains("Mail access") &&
            (await Outcome(gmail, Token(""))).Contains("Mail access"),
            "Google scopes are case sensitive, untrusted Graph prefixes and explicit empty grants rejected");
        var extended = gmail with { VacationPermission = true, SyncCalendar = true };
        const string calendar = "https://www.googleapis.com/auth/calendar.events.owned";
        const string settings = "https://www.googleapis.com/auth/gmail.settings.basic";
        var gmailEvents = gmail with { SyncCalendar = true };
        Check(ProviderOptions.Scope(gmail) == gmailScope && ProviderOptions.Scope(gmailEvents) == gmailScope + " " + calendar &&
            ProviderOptions.Scope(gmail with { VacationPermission = true }) == gmailScope + " " + settings &&
            ProviderOptions.Scope(extended) == gmailScope + " " + calendar + " " + settings,
            "Gmail asks only for mail by default, with owned events and automatic replies separately opt-in");
        Check((await Outcome(gmailEvents, Token(gmailScope + " " + calendar + ".readonly"))).Contains("optional permission") &&
            (await Outcome(extended, Token(gmailScope + " " + calendar))).Contains("optional permission") &&
            (await Outcome(extended, Token(gmailScope + " " + settings))).Contains("optional permission") &&
            await Outcome(gmailEvents, Token(gmailScope + " https://www.googleapis.com/auth/calendar.events")) == "preserved",
            "Google rejects partial optional access and accepts an earlier full events grant on renewal");
        var shared = ms with { Shared = "shared@example.invalid" };
        var msCalendar = ms with { SyncCalendar = true };
        var msReplies = ms with { VacationPermission = true };
        var msBoth = msCalendar with { VacationPermission = true };
        const string basic = "offline_access User.Read Mail.ReadWrite Mail.Send";
        Check(ProviderOptions.Scope(ms) == basic && ProviderOptions.Scope(msCalendar) == basic + " Calendars.ReadWrite" &&
            ProviderOptions.Scope(msReplies) == basic + " MailboxSettings.ReadWrite" &&
            ProviderOptions.Scope(msBoth) == basic + " Calendars.ReadWrite MailboxSettings.ReadWrite" &&
            ProviderOptions.Scope(shared) == "offline_access User.Read Mail.ReadWrite.Shared Mail.Send.Shared",
            "Microsoft requests only the delegated scopes for the mailbox features chosen");
        Check((await Outcome(msBoth, Token(ProviderOptions.Scope(msCalendar)))).Contains("optional permission") &&
            (await Outcome(msBoth, Token(ProviderOptions.Scope(msReplies)))).Contains("optional permission") &&
            await Outcome(msBoth, Token(ProviderOptions.Scope(msBoth))) == "preserved",
            "Microsoft renewal checks calendar and automatic replies independently");
        Check((await Outcome(extended, Token(gmailScope))).Contains("optional permission") &&
            await Outcome(extended, Token(ProviderOptions.Scope(extended))) == "preserved" &&
            (await Outcome(shared, Token("User.Read Mail.ReadWrite Mail.Send"))).Contains("Mail access") &&
            await Outcome(shared, Token("User.Read Mail.ReadWrite.Shared Mail.Send.Shared")) == "preserved",
            "calendar, vacation and shared mailbox grants match only selected features");
        var rejected = new { error = "invalid_grant", error_description = "do-not-record" };
        var expired = await Outcome(ms, rejected, HttpStatusCode.BadRequest, false);
        var revoked = await Outcome(ms, rejected, HttpStatusCode.BadRequest);
        Check(expired.Contains("newest browser tab") && revoked.Contains("Sign in again") && !(expired + revoked).Contains("do-not-record"),
            "expired codes and revoked grants give different safe recovery instructions");
        var canceled = new CancellationToken(true);
        bool launched = false;
        try { await OAuth.SignIn(gmail, grant, canceled, _ => throw new InvalidOperationException(), _ => launched = true); }
        catch (OperationCanceledException) { }
        Check(!launched, "a canceled login cannot open a browser");

        using var db = new Vault(Path.Combine(Root, "oauth-lifecycle"));
        db.SaveAccount(gmail, grant);
        db.SaveAccount(ms, new Credentials(Refresh: "account-two"));
        var refusal = new Simulated((_, _) => ReplyJson(rejected, HttpStatusCode.BadRequest));
        using var refusalHttp = new HttpClient(refusal);
        var sync = new Synchronizer(db, refusalHttp);
        var prefs = new Preferences { Offline = false };
        var failed = await sync.Run(gmail, prefs, true, true, ct);
        Check(failed?.Problems.Single().Contains("Sign in again") == true && sync.Sessions.NeedsSignIn(gmail.Id) &&
            !sync.Eligible(gmail.Id) && sync.Eligible(ms.Id) && await sync.Run(gmail, prefs, true, false, ct) == null &&
            refusal.Requests.Count == 1 && db.Secrets(gmail.Id) == grant, "revoked access pauses background retries only for the affected mailbox");
        var verified = new OAuth.Verified(new ApiClient(gmail, "new", refusalHttp), grant, DateTimeOffset.UtcNow.AddHours(1));
        sync.Connected(verified);
        Check(sync.Eligible(gmail.Id) && await sync.Sessions.Get(gmail, ct) == verified.Session && refusal.Requests.Count == 1,
            "verified reauthorization clears backoff and immediately reuses the new session");
        int refreshes = 0, writes = 0;
        var service = new Simulated((request, data) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/token"))
            {
                string? previous = HttpUtility.ParseQueryString(data)["refresh_token"];
                if (previous != (refreshes == 0 ? grant.Refresh : "rotated-" + refreshes))
                    throw new InvalidOperationException("incorrect token used for renewal");
                refreshes++;
                return ReplyJson(new { access_token = "bearer-" + refreshes, token_type = "Bearer", refresh_token = "rotated-" + refreshes, expires_in = 3600 });
            }
            writes++;
            return ReplyJson(new { }, HttpStatusCode.Unauthorized);
        });
        using var http = new HttpClient(service);
        var sessions = new Sessions(db, http);
        var many = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => sessions.Get(gmail, ct)));
        Check(refreshes == 1 && many.All(x => x == many[0]) && db.Secrets(gmail.Id).Refresh == "rotated-1",
            "concurrent session requests share one rotation and persist it");
        async Task RejectWrite(ApiClient session)
        {
            try { await session.Json(ApiClient.Gmail + "messages/send", ct, HttpMethod.Post, new { }); }
            catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.Unauthorized) { }
        }
        await RejectWrite(many[0]);
        var current = await sessions.Get(gmail, ct);
        Check(refreshes == 2 && writes == 1 && current != many[0] && db.Secrets(gmail.Id).Refresh == "rotated-2",
            "a 401 invalidates the affected bearer without automatically replaying a write");
        await RejectWrite(many[0]);
        Check(await sessions.Get(gmail, ct) == current && refreshes == 2, "a late 401 for an old bearer leaves its replacement usable");

        using var suspended = new SuspendedRefresh();
        using var slow = new HttpClient(suspended);
        var concurrent = new Sessions(db, slow);
        var pending = concurrent.Get(gmail, ct);
        await suspended.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var peers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => concurrent.Get(ms, ct))).WaitAsync(TimeSpan.FromSeconds(5));
        Check(peers.All(x => x.Account.Id == ms.Id && x == peers[0]) && !pending.IsCompleted,
            "a slow provider cannot block a different mailbox from renewing");
        var duplicate = concurrent.Get(gmail, ct);
        var replacement = verified with { Secrets = db.Secrets(gmail.Id) };
        concurrent.Remember(replacement);
        suspended.Resume.TrySetResult();
        async Task<bool> Stale(Task<ApiClient> waiting)
        {
            try { await waiting.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { return true; }
            return false;
        }
        Check(await Stale(pending) && await Stale(duplicate) && await concurrent.Get(gmail, ct) == replacement.Session &&
            db.Secrets(gmail.Id) == replacement.Secrets && suspended.GoogleRequests == 1,
            "signing in during a renewal discards the stale response and prevents waiting callers from replacing the new session");
    }

    sealed class SuspendedRefresh : HttpMessageHandler
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int GoogleRequests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                Interlocked.Increment(ref GoogleRequests);
                Started.TrySetResult();
                await Resume.Task.WaitAsync(ct);
            }
            return ReplyJson(new { access_token = "synthetic", token_type = "Bearer", refresh_token = "unexpected", expires_in = 3600 });
        }
    }
}
