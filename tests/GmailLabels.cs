using System;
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
    static async Task GmailLabelTests()
    {
        using var db = new Vault(Path.Combine(Root, "labels"));
        var a = new Account { Email = "mail@example.invalid", Provider = Provider.Google };
        db.SaveAccount(a, new Credentials());
        var batch = new SyncBatch(db, a, new Preferences());
        bool expired = false;
        var ct = CancellationToken.None;
        var handler = new Simulated((req, b) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/labels"))
                return ReplyJson(new
                {
                    labels = new[] { new { id = "tag-a", type = "user", name = "Friends" }, new { id = "tag-b", type = "user", name = "Paris" } }
                });
            if (path.EndsWith("/profile"))
                return ReplyJson(new
                {
                    historyId = expired ? "12" : "10"
                });
            if (path.EndsWith("/messages"))
            {
                if (!expired)
                    return ReplyJson(new
                    {
                        messages = new[] { new { id = "both" }, new { id = "old" } }
                    });
                if (!req.RequestUri.Query.Contains("pageToken"))
                    return ReplyJson(new
                    {
                        messages = new[] { new { id = "both" } },
                        nextPageToken = "second"
                    });
                return ReplyJson(new
                {
                    resultSizeEstimate = 0
                });
            }
            if (path.EndsWith("/messages/both"))
            {
                // Reverse order compared with the label chosen by the user.
                return ReplyJson(new
                {
                    id = "both",
                    threadId = "one",
                    labelIds = expired ? new[] { "tag-a", "INBOX" } : new[] { "INBOX", "UNREAD", "tag-b", "tag-a" },
                    raw = Network.B64(Message("Bilingual project", "id-both"))
                });
            }
            if (path.EndsWith("/messages/old"))
                return ReplyJson(new
                {
                    id = "old",
                    threadId = "two",
                    labelIds = new[] { "INBOX" },
                    raw = Network.B64(Message("Old", "old"))
                });
            if (path.EndsWith("/modify"))
                return ReplyJson(new
                {
                    id = "both"
                });
            if (path.EndsWith("/history"))
            {
                if (req.RequestUri.Query.Contains("startHistoryId=10"))
                    return ReplyJson(new
                    {
                    }, HttpStatusCode.NotFound);
                return ReplyJson(new
                {
                    historyId = "13"
                });
            }
            throw new Exception("Unexpected label request");
        });
        using var http = new HttpClient(handler);
        await using var mail = new GoogleMail(batch, new ApiClient(a, "test", http));
        await mail.Pull(ct);
        var m = db.List(new(a.Id, "Paris", Threads: true)).Single();
        Check(db.List(new(a.Id, "Friends")).Single().Id == m.Id && db.List(new(a.Id, Folders.Inbox)).Count == 2 &&
            db.List(new(a.Id, Folders.All, Search: "folder:Friends")).Single().Id == m.Id && db.Counts()[(Ids.All, "Paris")] == 1,
            "multiple Gmail labels share one body, counts and folder search");
        db.Modify(m.Id, Change.Move, Folders.Archive, source: "Friends");
        db.Modify(m.Id, Change.Move, Folders.Inbox);
        Check(db.PendingFor(a.Id).Single().Source == "Friends" && db.List(new(a.Id, "Friends")).Count == 0,
            "offline moves preserve their original Gmail label");
        await MailSync.Flush(batch, mail, ct);
        var patch = JsonSerializer.Deserialize<JsonElement>(handler.Requests.Last().Content);
        Check(patch.Arr("removeLabelIds").Single().GetString() == "tag-a" && !db.PendingFor(m.Id),
            "moving from a secondary label removes only that label");
        expired = true;
        await mail.Pull(ct);
        Check(db.List(new(a.Id, Folders.All)).Count == 2 && db.List(new(a.Id, "Paris")).Count == 0,
            "expired Gmail history refreshes labels and retains mail during pagination");
        await mail.Pull(ct);
        Check(db.List(new(a.Id, Folders.All)) is [{ Read: true }] && db.List(new(a.Id, "Friends")).Single().Id == m.Id,
            "completed Gmail inventory reconciles stale remote copies");
    }
}
