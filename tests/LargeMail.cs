using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LockedIn.Tests;

internal static partial class Program
{
    static async Task LargeMailTests()
    {
        using var db = new Vault(Path.Combine(Root, "large-mail"));
        var ms = new Account { Email = "microsoft@example.invalid", Provider = Provider.Microsoft };
        var g = new Account { Email = "google@example.invalid", Provider = Provider.Google };
        db.SaveAccount(ms, new Credentials());
        db.SaveAccount(g, new Credentials());
        const string session = "https://outlook.office.com/api/v2.0/Users('user')/Messages('draft')/AttachmentSessions('part')?authtoken=test";
        const int size = 3 * 1024 * 1024 + 501;
        var ct = CancellationToken.None;
        var big = new FilePart("review.zip", "application/zip", new byte[size]);
        var small = new FilePart("small.txt", "text/plain", "local"u8.ToArray());
        var draft = new Composition { Account = ms.Id, From = ms.Email, To = "recipient@example.invalid", Subject = "Test big mail", Plain = "read the files", Files = [small, big] };
        long row = MailCodec.SaveDraft(db, draft, 0, Words.Now - 1);
        int ranges = 0, written = 0;
        bool envelope = false, shortFile = false, sessionCreated = false, sent = false;
        var handler = new Simulated((r, b) =>
        {
            if (r.RequestUri!.AbsoluteUri == session)
            {
                if (r.Headers.Authorization != null || r.Method != HttpMethod.Put)
                    throw new Exception("wrong upload headers");
                var h = r.Content!.Headers.ContentRange!;
                if (h.From != written || h.Length != size || h.To != written + b.Length - 1 || b.Length > 2 * 1024 * 1024)
                    throw new Exception("incorrect range");
                ranges++;
                written += b.Length;
                return written < size ? ReplyJson(new
                {
                    nextExpectedRanges = new[] { written.ToString() }
                }) : new HttpResponseMessage(HttpStatusCode.Created);
            }
            if (r.Headers.Authorization?.Parameter != "graph-test")
                throw new Exception("incorrect API token");
            var path = r.RequestUri!.AbsolutePath;
            if (path.EndsWith("/messages"))
            {
                var m = MailCodec.Parse(Convert.FromBase64String(b));
                envelope = m.Files.Count == 0 && m.Summary.Subject == draft.Subject && m.To.Contains(draft.To);
                return ReplyJson(new
                {
                    id = "draft-id"
                }, HttpStatusCode.Created);
            }
            if (path.EndsWith("/draft-id/attachments"))
            {
                var file = JsonSerializer.Deserialize<JsonElement>(b);
                shortFile = file.Str("name") == small.Name && Convert.FromBase64String(file.Str("contentBytes")).SequenceEqual(small.Data);
                return ReplyJson(new
                {
                    id = "short"
                }, HttpStatusCode.Created);
            }
            if (path.EndsWith("/attachments/createUploadSession"))
            {
                var item = JsonSerializer.Deserialize<JsonElement>(b).Obj("AttachmentItem");
                sessionCreated = item.Str("name") == big.Name && item.Str("size") == size.ToString();
                return ReplyJson(new
                {
                    uploadUrl = session
                }, HttpStatusCode.Created);
            }
            if (path.EndsWith("/draft-id/send"))
            {
                sent = written == size && shortFile && sessionCreated;
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            throw new Exception("unexpected Graph path");
        });
        using var http = new HttpClient(handler);
        var batch = new SyncBatch(db, ms, new Preferences());
        var graphClient = new ApiClient(ms, "graph-test", http);
        await using var graph = new GraphMail(batch, graphClient);
        await MailSync.Deliver(batch, graph, ct);
        Check(envelope && shortFile && sessionCreated && ranges == 2 && written == size && sent &&
            db.LetterById(row) is { Folder: Folders.Sent, Remote: "draft-id" } && MailCodec.Parse(db.Raw(row)!).Files.Count == 2,
            "Graph mixed attachments, exact content ranges and no Graph token on the upload host");
        int before = handler.Requests.Count, blocked = 0;
        foreach (string url in new[]{session.Replace("https","http"),session.Replace(".com/",".com.invalid/"),session.Replace(".com/",".com:777/"),
            session.Replace("outlook","x@outlook"),session.Replace("AttachmentSessions","not-uploads"),session+"#fragment"})
        {
            try
            {
                await graphClient.UploadAttachment(url, big.Data, ct);
            }
            catch (UserProblem) { blocked++; }
        }
        Check(blocked == 6 && handler.Requests.Count == before, "untrusted upload URLs rejected before network access");
        var wrongAck = new Simulated((_, _) => ReplyJson(new { nextExpectedRanges = new[] { "9" } }));
        using var wrongHttp = new HttpClient(wrongAck);
        bool badRange = false;
        try
        {
            await new ApiClient(ms, "graph-test", wrongHttp).UploadAttachment(session, big.Data, ct);
        }
        catch (FormatException) { badRange = true; }
        Check(badRange && wrongAck.Requests.Count == 1, "unexpected upload offset stops transfer");
        var googleDraft = draft with
        {
            Account = g.Id,
            From = g.Email,
            MessageId = ""
        };
        long googleRow = MailCodec.SaveDraft(db, googleDraft, 0, Words.Now - 1);
        bool raw = false;
        var gmailHandler = new Simulated((req, body) =>
        {
            raw = req.RequestUri!.AbsolutePath == "/upload/gmail/v1/users/me/messages/send" && req.RequestUri.Query == "?uploadType=media" &&
                req.Content?.Headers.ContentType?.MediaType == "message/rfc822" && body.Contains("review.zip") && req.Headers.Authorization?.Parameter == "gmail-test";
            return ReplyJson(new
            {
                id = "gmail-big"
            });
        });
        using var gmailHttp = new HttpClient(gmailHandler);
        var gmailBatch = new SyncBatch(db, g, new Preferences());
        await using var gmail = new GoogleMail(gmailBatch, new ApiClient(g, "gmail-test", gmailHttp));
        await MailSync.Deliver(gmailBatch, gmail, ct);
        Check(raw && db.LetterById(googleRow) is { Folder: Folders.Sent, Remote: "gmail-big" }, "Gmail media upload streams MIME without a second layer of base64");
    }
}
