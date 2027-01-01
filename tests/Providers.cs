using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MimeKit;
using LockedIn;
namespace LockedIn.Tests;

internal static partial class Program
{
    internal sealed class Simulated(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public readonly List<(string Method, Uri Url, string Content)> Requests = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content != null ? await request.Content.ReadAsStringAsync(ct) : "";
            Requests.Add((request.Method.Method, request.RequestUri!, body));
            return respond(request, body);
        }
    }
    static HttpResponseMessage ReplyJson(object result, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(JsonSerializer.Serialize(result), Encoding.UTF8, "application/json") };
    static HttpResponseMessage ReplyBytes(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    static partial void TransportTests() => Task.Run(Protocols).GetAwaiter().GetResult();
    static async Task Protocols()
    {
        var ct = CancellationToken.None;
        var acct = new Account { Email = "mail@outlook.com" };
        ProviderOptions.Preset(acct);
        Check(acct.Provider == Provider.Microsoft && !ProviderOptions.Scope(acct).Contains("Calendar"), "Microsoft address detection and least-privilege defaults");
        acct.Email = "mail@icloud.com";
        ProviderOptions.Preset(acct);
        Check(acct.Provider == Provider.Imap && acct.User == "mail" && acct.OutHost == "smtp.mail.me.com" && acct.OutStartTls, "iCloud provider configuration");
        acct.Email = "mail@yahoo.com";
        ProviderOptions.Preset(acct);
        Check(acct.OutPort == 465 && !acct.OutStartTls && acct.InHost == "imap.mail.yahoo.com", "Yahoo implicit TLS preset");
        var ms = new Account { Email = "ms@example.invalid", Provider = Provider.Microsoft, ClientId = Guid.NewGuid().ToString() };
        var g = new Account { Email = "gmail@example.invalid", Provider = Provider.Google, ClientId = "test.apps.googleusercontent.com" };
        await OAuthLifecycle(ms, g);
        await HostedGoogleTests();
        var api = new ApiClient(ms, "dummy");
        Check(api.Allowed(new Uri(ApiClient.Graph + "me/mailFolders")) && !api.Allowed(new Uri("http://graph.microsoft.com/v1.0/")) &&
            !api.Allowed(new Uri("https://graph.microsoft.com.example.invalid/v1.0/")) && !api.Allowed(new Uri(ApiClient.Gmail)), "Graph tokens never attach to cleartext or other hosts");
        string callback = "GET /?state=expected&code=reply HTTP/1.1\r\nHost: localhost:49152\r\n\r\n";
        Check(OAuth.Callback(callback, "localhost:49152", "expected")?.Code == "reply" && OAuth.Callback(callback, "localhost:49152", "wrong") == null &&
            OAuth.Callback(callback, "localhost:8090", "expected") == null, "OAuth callback state and exact loopback authority");
        bool Invalid(string request) => OAuth.Callback(request, "localhost:49152", "expected") == null;
        Check(Invalid(callback.Replace("code=reply", "code=reply&code=other")) &&
            Invalid(callback.Replace("Host:", "\r\nHost:")) && Invalid(callback.Replace("Host:", "Host: second\r\nHost:")) &&
            Invalid(callback.TrimEnd()), "duplicate codes or hosts, body-only host and truncated callback rejected");
        var authHandler = new Simulated((r, b) => ReplyJson(new { access_token = "renewed", token_type = "Bearer", refresh_token = "next", expires_in = 3600 }));
        using var authHttp = new HttpClient(authHandler);
        var auth = await OAuth.Exchange(g, new Credentials(ClientSecret: "dummy"), new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = "old"
        }, ct, authHttp);
        Check(auth.Secrets.Refresh == "next" && authHandler.Requests[0].Url.Host == "oauth2.googleapis.com" && authHandler.Requests[0].Content.Contains("client_secret=dummy"), "Google token renewal and rotation against in-memory HTTP handler");
        var msForm = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["client_secret"] = "forbidden" };
        var msGrant = await OAuth.Exchange(ms, new Credentials(ClientSecret: "dummy"), msForm, ct, authHttp);
        Check(msGrant.Secrets.ClientSecret.Length == 0 && !authHandler.Requests.Last().Content.Contains("client_secret") && !msForm.ContainsKey("client_secret"),
            "a Google credential cannot enter a Microsoft token request");
        using var db = new Vault(Path.Combine(Root, "fake-api"));
        db.SaveAccount(g, new Credentials(Refresh: "token"));
        db.SaveAccount(ms, new Credentials(Refresh: "token"));
        int pulls = 0;
        var googleHandler = new Simulated((req, body) =>
        {
            if (req.Headers.Authorization?.Parameter != "google")
                throw new Exception("bad bearer");
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/labels"))
                return ReplyJson(new
                {
                    labels = new[] { new { id = "Label_A", type = "user", name = "Projects" }, new { id = "Label_B", type = "user", name = "Keep" } }
                });
            if (path.EndsWith("/profile"))
                return ReplyJson(new
                {
                    emailAddress = g.Email,
                    historyId = "40"
                });
            if (path.EndsWith("/messages"))
                return ReplyJson(new
                {
                    messages = new[] { new { id = "one" } }
                });
            if (path.EndsWith("/messages/one"))
            {
                pulls++;
                return ReplyJson(new
                {
                    id = "one",
                    threadId = "conversation1",
                    labelIds = pulls == 1 ? new[] { "INBOX", "UNREAD", "CATEGORY_PROMOTIONS" } : new[] { "INBOX", "STARRED", "Label_B" },
                    raw = Network.B64(Message("Google mail"))
                });
            }
            if (path.EndsWith("/history"))
                return ReplyJson(new
                {
                    historyId = "41",
                    history = new[] { new { messages = new[] { new { id = "one" } } } }
                });
            if (path.EndsWith("/modify"))
                return ReplyJson(new
                {
                    id = "one"
                });
            if (path.EndsWith("/send"))
                return ReplyJson(new
                {
                    id = "sent-id"
                });
            throw new Exception("unexpected Gmail request " + path);
        });
        using var gmailHttp = new HttpClient(googleHandler);
        var ga = new ApiClient(g, "google", gmailHttp);
        await ga.CheckIdentity(ct);
        var gb = new SyncBatch(db, g, new Preferences());
        await using var gmail = new GoogleMail(gb, ga);
        await gmail.Pull(ct);
        var m = db.List(new(g.Id)).Single();
        Check(m.Other && !m.Read && db.Cursor(g.Id, "history") == "40" && db.FolderList(g.Id).Count == 2, "Gmail label discovery, MIME decoding, Other and initial cursor");
        await gmail.Pull(ct);
        m = db.List(new(g.Id)).Single();
        Check(m.Flag && m.Read && db.Cursor(g.Id, "history") == "41", "Gmail history updates flags without duplicating messages");
        db.Modify(m.Id, Change.Move, "Projects");
        await MailSync.Flush(gb, gmail, ct);
        var last = googleHandler.Requests.Last();
        Check(last.Content.Contains("Label_A") && last.Content.Contains("INBOX") && !last.Content.Contains("Label_B") && !db.PendingFor(m.Id), "Gmail move preserves an unrelated label");
        var draft = new Composition { Account = g.Id, From = g.Email, To = "recipient@example.invalid", Subject = "Local HTTP test", Plain = "hello" };
        long outgoing = MailCodec.SaveDraft(db, draft, 0, Words.Now - 1);
        await MailSync.Deliver(gb, gmail, ct);
        var b64 = JsonSerializer.Deserialize<JsonElement>(googleHandler.Requests.Last().Content).GetProperty("raw").GetString()!;
        Check(MailCodec.Parse(Network.From64(b64)).Summary.Subject == draft.Subject && db.LetterById(outgoing) is { Folder: Folders.Sent, Remote: "sent-id" }, "Gmail submission encoding and accepted send recorded once");
        int inboxPulls = 0;
        var graphHandler = new Simulated((req, body) =>
        {
            if (req.Headers.Authorization?.Parameter != "graph")
                throw new Exception("bad bearer");
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/me"))
                return ReplyJson(new
                {
                    id = "graph-primary",
                    mail = ms.Email
                });
            if (path.EndsWith("/mailFolders"))
                return ReplyJson(new
                {
                    value = new[] { new { id = "inbox", displayName = "Boîte de réception", childFolderCount = 0 } }
                });
            if (path.EndsWith("/$value"))
                return ReplyBytes(Message("Graph", "msg-graph"));
            if (path.EndsWith("/delta"))
            {
                object[] changes = [];
                if (path.Contains("/inbox/"))
                {
                    inboxPulls++;
                    changes = [new { id = "graph-message", isRead = inboxPulls > 1, conversationId = "thread", inferenceClassification = "focused", flag = new { flagStatus = "flagged" } }];
                }
                return ReplyJson(new Dictionary<string, object> { { "value", changes }, { "@odata.deltaLink", req.RequestUri.GetLeftPart(UriPartial.Path) + "?token=delta" } });
            }
            if (path.EndsWith("/move"))
                return ReplyJson(new
                {
                    id = "moved"
                });
            if (path.EndsWith("/sendMail"))
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            if (path.Contains("/mailFolders/"))
                return ReplyJson(new
                {
                    id = path.Split('/').Last()
                });
            throw new Exception("unexpected Microsoft request " + path);
        });
        using var graphHttp = new HttpClient(graphHandler);
        var ma = new ApiClient(ms, "graph", graphHttp);
        await ma.CheckIdentity(ct);
        Check(ms.MicrosoftUserId == "graph-primary" && graphHandler.Requests[0].Url.Query.Contains("id,mail,userPrincipalName"),
            "personal or organizational Microsoft sign-in saves the verified Graph user ID");
        using (var replaced = new Simulated((_, _) => ReplyJson(new { id = "graph-other", mail = ms.Email })))
        using (var other = new HttpClient(replaced))
        {
            bool blocked = false;
            try { await new ApiClient(ms, "test", other).CheckIdentity(ct, ms.Email); }
            catch (UserProblem) { blocked = true; }
            Check(blocked && replaced.Requests.Count == 1 && ms.MicrosoftUserId == "graph-primary",
                "reconnect cannot attach a reassigned address to a different Microsoft identity");
        }
        using (var primary = new Simulated((req, _) =>
            req.RequestUri!.AbsolutePath.EndsWith("/me") ? ReplyJson(new
            {
                id = "organization-user", mail = "primary@work.invalid", userPrincipalName = "person@tenant.invalid",
                proxyAddresses = new[] { "SMTP:primary@work.invalid", "smtp:Alias@work.invalid", "SIP:voice@work.invalid" }
            }) : ReplyJson(new { id = "inbox" })))
        using (var work = new HttpClient(primary))
        {
            foreach (string hint in new[] { "alias@work.invalid", "person@tenant.invalid" })
            {
                var identity = new Account { Provider = Provider.Microsoft };
                await new ApiClient(identity, "test", work).CheckIdentity(ct, hint);
                Check(identity.Email == "primary@work.invalid" && identity.MicrosoftUserId == "organization-user" &&
                    identity.Aliases.Length == 0 && primary.Requests[^2].Url.Query.Contains("proxyAddresses"),
                    "Microsoft " + (hint.StartsWith("alias") ? "SMTP alias" : "work sign-in name") +
                    " opens the primary mailbox without granting extra send-as addresses");
            }
            var rejected = new Account { Provider = Provider.Microsoft };
            bool refused = false;
            try { await new ApiClient(rejected, "test", work).CheckIdentity(ct, "voice@work.invalid"); }
            catch (UserProblem) { refused = true; }
            Check(refused && rejected.Email == "" && rejected.MicrosoftUserId == "" &&
                !graphHandler.Requests[0].Url.Query.Contains("proxyAddresses"),
                "non-mail proxy addresses never match sign-in and provider-first requests omit aliases");
        }
        var mb = new SyncBatch(db, ms, new Preferences());
        await using var graph = new GraphMail(mb, ma);
        await graph.Pull(ct);
        var row = db.List(new(ms.Id)).Single();
        Check(row.Flag && !row.Read && row.Thread == "thread" && row.Subject == "Graph", "Graph well-known folders and raw MIME");
        await graph.Pull(ct);
        Check(db.List(new(ms.Id)).Single().Read && graphHandler.Requests.Any(x => x.Url.Query == "?token=delta"), "Graph delta continuation and idempotent state refresh");
        db.Modify(row.Id, Change.Move, Folders.Archive);
        await MailSync.Flush(mb, graph, ct);
        Check(!db.PendingFor(row.Id) && db.LetterById(row.Id)?.Remote == "moved", "Graph move maps the returned identifier");
        var send = draft with
        {
            Account = ms.Id,
            From = ms.Email,
            MessageId = ""
        };
        long msOut = MailCodec.SaveDraft(db, send, 0, Words.Now - 1);
        await MailSync.Deliver(mb, graph, ct);
        Check(db.LetterById(msOut)?.Folder == Folders.Sent && MailCodec.Parse(Convert.FromBase64String(graphHandler.Requests.Last().Content)).Body.Text == "hello\r\n", "Graph MIME submission and acceptance");
        var fail = MailCodec.SaveDraft(db, send, 0, Words.Now - 1);
        using var broken = new HttpClient(new Simulated((_, _) => throw new HttpRequestException()));
        await using var unavailable = new GraphMail(mb, new ApiClient(ms, "test", broken));
        await MailSync.Deliver(mb, unavailable, ct);
        await MailSync.Deliver(mb, unavailable, ct);
        Check(db.LetterById(fail)?.Delivery == Delivery.Review && !db.HasDue(), "uncertain POST is never retried automatically");
        await LoopbackTests();
        await LargeMailTests();
        await GmailLabelTests();
        await GraphRecovery();
        await QueueIsolation();
    }

}
