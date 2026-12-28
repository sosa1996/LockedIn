using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using MimeKit;

namespace LockedIn.Tests;

internal static partial class Program
{
    static async Task QueueIsolation()
    {
        using var db = new Vault(Path.Combine(Root, "queue-recovery"));
        var a = new Account { Email = "me@example.invalid", Provider = Provider.Microsoft };
        db.SaveAccount(a, new Credentials());
        var batch = new SyncBatch(db, a, new Preferences());
        Letter[] items = Enumerable.Range(0, 4).Select(i => new Letter { Account = a.Id, Remote = "m" + i }).ToArray();
        foreach (var item in items)
            db.Store(item, "message", null);
        db.CreateFolder(a.Id, "Reports", false);
        db.CreateFolder(a.Id, "Reports/Monthly", false);
        db.Modify(items[0].Id, Change.Move, "Reports/Monthly");
        db.Modify(items[0].Id, Change.Read, "1");
        db.Modify(items[1].Id, Change.Move, Folders.Archive);
        db.Modify(items[1].Id, Change.Flag, "1");
        db.Modify(items[2].Id, Change.Read, "1");
        var handler = new Simulated((r, body) => r.RequestUri!.AbsolutePath.EndsWith("/m2") ? ReplyJson(new { }) : ReplyJson(new { }, HttpStatusCode.Forbidden));
        using var http = new HttpClient(handler);
        await using var mail = new GraphMail(batch, new ApiClient(a, "test", http));
        await MailSync.Flush(batch, mail, CancellationToken.None);
        var snapshot = db.PendingFor(a.Id);
        Check(snapshot.Count == 6 && handler.Requests.Count == 3 && !db.PendingFor(items[2].Id) && batch.Issues.Count == 2,
            "provider rejections hold dependent folders and messages without blocking unrelated changes");
        db.Modify(items[3].Id, Change.Read, "1");
        try
        {
            db.StopRetrying(a.Id, snapshot);
            throw new InvalidOperationException();
        }
        catch (UserProblem) { }
        Check(db.PendingFor(a.Id).Count == 7, "stale review cannot discard newer edits");
        db.Cursor(a.Id, "graph:test", "resume");
        db.StopRetrying(a.Id, db.PendingFor(a.Id));
        Check(db.PendingFor(a.Id).Count == 0 && db.Cursor(a.Id, "graph:test") == "" && db.LetterById(items[0].Id) != null,
            "stop retrying retains cached messages and schedules fresh inventory");
    }
    static async Task GraphRecovery()
    {
        using var db = new Vault(Path.Combine(Root, "graph-recovery"));
        var a = new Account { Email = "me@example.invalid", Provider = Provider.Microsoft };
        db.SaveAccount(a, new Credentials());
        db.SaveFolder(new FolderInfo(a.Id, Folders.Inbox, "box"));
        db.Cursor(a.Id, "graph:folders", Words.Now.ToString());
        var batch = new SyncBatch(db, a, new Preferences());
        bool reset = false;
        const string endpoint = ApiClient.Graph + "me/mailFolders/box/messages/delta";
        var handler = new Simulated((r, body) =>
        {
            var url = r.RequestUri!;
            if (url.AbsolutePath.EndsWith("/$value"))
            {
                string id = url.Segments[^2].TrimEnd('/');
                return ReplyBytes(Message("Graph " + id, id));
            }
            if (url.AbsolutePath.EndsWith("/messages"))
                return ReplyJson(new
                {
                    value = new[] { new { id = "new", isRead = false } }
                });
            if (url.AbsolutePath.EndsWith("/delta"))
            {
                if (url.Query == "?expired")
                {
                    reset = true;
                    return ReplyJson(new
                    {
                    }, HttpStatusCode.Gone);
                }
                bool next = url.Query == "?page=2";
                string id = reset ? "new" : next ? "middle" : "old";
                return ReplyJson(new Dictionary<string, object>
                {
                    ["value"] = new[] { new { id, isRead = reset } },
                    [next || reset ? "@odata.deltaLink" : "@odata.nextLink"] = endpoint + (reset ? "?updated" : next ? "?expired" : "?page=2")
                });
            }
            if (url.AbsolutePath.Contains("/mailFolders/"))
            {
                if (url.AbsolutePath.EndsWith("/inbox"))
                    return ReplyJson(new
                    {
                        id = "box"
                    });
                return ReplyJson(new
                {
                }, HttpStatusCode.NotFound);
            }
            if (url.AbsolutePath.EndsWith("/mailFolders"))
                return ReplyJson(new
                {
                    value = Array.Empty<object>()
                });
            throw new InvalidOperationException("unexpected recovery request");
        });
        using var http = new HttpClient(handler);
        await using var mail = new GraphMail(batch, new ApiClient(a, "test", http));
        await mail.Pull(CancellationToken.None);
        Check(db.List(new()).Count == 1 && db.Cursor(a.Id, "graph:box:pages") == "1" && batch.More, "Graph incomplete page stored with continuation");
        await mail.Pull(CancellationToken.None);
        Check(db.List(new()).Count == 3 && db.Existing(a.Id, "", "new") != null && handler.Requests.Count(r => r.Url.AbsolutePath.EndsWith("/messages")) == 1,
            "new Graph inbox mail arrives while older pages are still loading");
        var old = db.Existing(a.Id, "", "old")!;
        db.Modify(old.Id, Change.Flag, "1");
        await mail.Pull(CancellationToken.None);
        Check(db.List(new()).Count == 3 && db.Cursor(a.Id, "graph:box") == "", "Graph expired delta keeps previous snapshot visible");
        await mail.Pull(CancellationToken.None);
        Check(db.List(new()).Count == 2 && db.Existing(a.Id, "", "new")?.Read == true && db.PendingFor(old.Id) &&
            db.Existing(a.Id, "", "old")?.Flag == true, "Graph refreshed snapshot keeps pending offline changes");
    }
}
