using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LockedIn.Tests;

internal static partial class Program
{
    static async Task CacheWindowTests()
    {
        var now = new DateTimeOffset(2024, 8, 31, 22, 12, 0, TimeSpan.Zero);
        Check(MailCache.Since(now) == new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() &&
            MailCache.Since(now.ToOffset(TimeSpan.FromHours(5))) == MailCache.Since(now),
            "offline range uses six UTC calendar months, including leap years");
        var html = string.Concat(Enumerable.Range(1, 250).Select(i =>
            $"<table><tr><td style=\"padding:10px;background:#035382\">Report {i} • ملخص</td></tr></table>"));
        var raw = Message("Saved summary", "news", html);
        var storage = Vault.CachedMime.Pack(raw);
        Check(storage.OriginalSize == raw.Length && storage.Bytes!.Length < raw.Length / 2 &&
            raw.SequenceEqual(storage.Unpack()!), "compressed multilingual newsletters reopen byte for byte");
        Console.WriteLine($"CACHE newsletter {raw.Length} bytes, stored {storage.Bytes!.Length} bytes");
        var random = new byte[65536];
        new Random(11).NextBytes(random);
        Check(ReferenceEquals(random, Vault.CachedMime.Pack(random).Unpack()),
            "incompressible attachments stay in their original representation");
        Check(Throws<InvalidDataException>(() => new Vault.CachedMime([1, 2], FileSafety.MaxMessage + 1).Unpack()) &&
            Throws<InvalidDataException>(() => (storage with { OriginalSize = raw.Length - 1 }).Unpack()),
            "the cache refuses inconsistent or oversized decompression lengths");
        var dir = Path.Combine(Root, "cache-migration");
        long original, compressed;
        using (var db = new Vault(dir))
        {
            original = db.Store(new Letter { Subject = "Preserved mail" }, "original", raw);
            db.Run("ALTER TABLE bodies DROP COLUMN raw_bytes");
            db.Run("PRAGMA user_version=2");
        }
        using (var db = new Vault(dir))
        {
            Check(db.Value<long>("PRAGMA user_version") == 3 && raw.SequenceEqual(db.Raw(original)!),
                "upgrade preserves the uncompressed bodies from 1.0.1");
            compressed = db.Store(new Letter { Remote = "remote", Subject = "Saved summary" }, "offline Arabic ملخص", raw);
        }
        using (var db = new Vault(dir))
        {
            Check(db.Value<long>("SELECT length(raw) FROM bodies WHERE id=@0", compressed) == storage.Bytes.Length &&
                db.List(new(Search: "ملخص")).Single().Id == compressed && raw.SequenceEqual(db.Raw(compressed)!) &&
                raw.SequenceEqual(db.Raw(original)!), "reopen, search and read both cache formats entirely offline");
        }
        PageOrderChecks(now);
        Account[] accounts = [new(), new(), new() { Enabled = false }];
        var pending = new HashSet<string> { accounts[1].Id, accounts[2].Id };
        Check(MailCache.SyncTargets(accounts, pending).SequenceEqual([accounts[1]]) &&
            MailCache.SyncTargets(accounts, null).SequenceEqual(accounts.Take(2)),
            "cache continuation contacts only unfinished active accounts, a regular sync still covers all active accounts");
        await ProviderWindow(false, raw);
        await ProviderWindow(true, raw);
    }

    static void PageOrderChecks(DateTimeOffset now)
    {
        using var db = new Vault(Path.Combine(Root, "page-order"));
        db.Atomic(() =>
        {
            for (int i = 0; i < 93; i++)
                db.Store(new Letter
                {
                    Thread = "group" + (i / 3), Pin = i % 11 == 0, Date = now.AddMinutes(-(i / 7)),
                    Sender = (i % 2 == 0 ? "Alex" : "alex") + i % 4,
                    Subject = (i % 2 == 0 ? "Test" : "TEST") + i % 5
                }, "known", null);
        });
        foreach (var sort in Enum.GetValues<Sort>())
            foreach (bool threads in new[] { false, true })
            {
                var query = new MailQuery(Sort: sort, Threads: threads);
                var all = db.List(query).Select(x => x.Id).ToList();
                var paged = new List<Letter>();
                while (paged.Count <= all.Count)
                {
                    var rows = db.List(query with { Limit = 7 }, paged.LastOrDefault());
                    if (rows.Count == 0) break;
                    paged.AddRange(rows);
                }
                Check(paged.Select(x => x.Id).SequenceEqual(all),
                    $"all {sort} pages preserve pins, repeated names and dates (threads {threads})");
            }
        var before = db.List(new());
        db.Store(new Letter { Pin = true, Date = now.AddDays(1) }, "new", null);
        Check(db.List(new(), before[15]).Select(m => m.Id).SequenceEqual(before.Skip(16).Select(m => m.Id)),
            "new mail arriving above the scroll position cannot duplicate or skip a row");
    }

    static async Task ProviderWindow(bool google, byte[] raw)
    {
        var account = new Account { Email = "test@example.invalid", Provider = google ? Provider.Google : Provider.Microsoft };
        var folder = Folders.Inbox;
        string dir = Path.Combine(Root, "cache-" + account.Provider);
        string stamp = Words.Now.ToString(CultureInfo.InvariantCulture);
        using var db = new Vault(dir);
        db.SaveAccount(account, new Credentials());
        db.Cursor(account.Id, google ? "labels" : "graph:folders", stamp);
        if (!google) db.SaveFolder(new(account.Id, folder, "box"));
        int reports = 0, fetched = 0, historyPages = 0;
        bool initialQuery = false, beforeQuery = false, continued = false;
        var current = new SyncBatch(db, account, new()) { OnMail = () => reports++ };
        var threshold = DateTimeOffset.FromUnixTimeSeconds(current.RecentSince);
        string boundary = threshold.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string delta = ApiClient.Graph + "me/mailFolders/box/messages/delta?current=1";
        string next = ApiClient.Graph + "me/mailFolders/box/messages?$skiptoken=follow";
        var oldRaw = Message("History", "older", "<p>Message in the archive</p>",
            "Date: " + threshold.AddMonths(-2).ToString("R", CultureInfo.InvariantCulture) + "\r\n");
        var example = new Simulated((r, _) =>
        {
            string path = r.RequestUri!.AbsolutePath;
            string query = Uri.UnescapeDataString(r.RequestUri.Query);
            if (r.Method != HttpMethod.Get) throw new Exception("Unexpected mail mutation");
            if (google && path.EndsWith("/profile")) return ReplyJson(new { historyId = "1024" });
            if (google && path.EndsWith("/messages") && query.Contains("after:"))
            {
                initialQuery = query.Contains("q=after:" + (current.RecentSince - 1));
                return ReplyJson(new { messages = new[] { new { id = "current" } } });
            }
            if (!google && path.EndsWith("/delta"))
            {
                initialQuery = query.Contains("receivedDateTime") && query.Contains("desc");
                return ReplyJson(new Dictionary<string, object>
                {
                    ["value"] = new[] { new { id = "current", receivedDateTime = threshold },
                        new { id = "older", receivedDateTime = threshold.AddSeconds(-1) } },
                    ["@odata.deltaLink"] = delta
                });
            }
            if (path.EndsWith("/messages"))
            {
                if (++historyPages == 1)
                {
                    beforeQuery = google ? query.Contains("q=before:" + current.RecentSince) && query.Contains("labelIds=INBOX")
                        : query.Contains("$filter=receivedDateTime lt " + boundary);
                    var ids = new[] { new { id = "older", receivedDateTime = threshold.AddDays(-5) } };
                    if (google) return ReplyJson(new { messages = ids, nextPageToken = "follow" });
                    return ReplyJson(new Dictionary<string, object> { ["value"] = ids, ["@odata.nextLink"] = next });
                }
                continued = google ? query.Contains("pageToken=follow") : r.RequestUri.AbsoluteUri == next;
                // Overlap from a shifting server page must never fetch the MIME twice.
                var repeated = new[] { new { id = "older" } };
                return google ? ReplyJson(new { messages = repeated }) : ReplyJson(new { value = repeated });
            }
            if (path.Contains("/messages/"))
            {
                fetched++;
                var bytes = path.Contains("/older") ? oldRaw : raw;
                return google ? ReplyJson(new { labelIds = new[] { "INBOX", "UNREAD" },
                    internalDate = (path.Contains("/older") ? threshold.AddDays(-5) : threshold)
                        .ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
                    raw = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_') }) : ReplyBytes(bytes);
            }
            throw new Exception("Unexpected provider request");
        });
        using var http = new HttpClient(example);
        var api = new ApiClient(account, "test", http);
        async Task Fetch(SyncBatch batch)
        {
            await using IMailTransport provider = google ? new GoogleMail(batch, api) : new GraphMail(batch, api);
            await provider.Pull(CancellationToken.None);
        }
        await Fetch(current);
        var saved = db.Existing(account.Id, "", "current");
        Check(initialQuery && reports == 1 && saved?.Date == threshold && db.Raw(saved.Id)!.SequenceEqual(raw) &&
            fetched == 1 && db.Existing(account.Id, "", "older") == null,
            $"{account.Provider} delivers the first row at once and skips historical MIME on first sync");
        var settings = new Preferences { Rules = [new("rule", "Test", Ids.All, "", "History", Folders.Trash, "", true, true)] };
        SyncBatch History() => new(db, account, settings) { OlderFolder = folder, OlderBefore = current.RecentSince };
        var first = History();
        await Fetch(first);
        var stored = db.Existing(account.Id, "", "older");
        Check(beforeQuery && historyPages == 1 && first.Added.Count == 0 && stored is { Read: false, Flag: false } &&
            stored.Folder == folder && stored.Date == threshold.AddDays(-5) &&
            db.Raw(stored.Id)!.SequenceEqual(oldRaw) && db.PendingFor(account.Id).Count == 0,
            $"{account.Provider} scroll loads an older body without delivery rules, notifications or remote changes");
        await Fetch(History());
        int requests = example.Requests.Count;
        await Fetch(History());
        Check(continued && historyPages == 2 && fetched == 2 && example.Requests.Count == requests &&
            !MailCache.CanExtend(db, account, folder) && MailCache.CanExtend(db, account, Folders.Sent) &&
            db.List(new()).Count == 2 && db.Cursor(account.Id, google ? "history" : "graph:box") == (google ? "1024" : delta),
            $"{account.Provider} preserves the normal sync cursor and remembers the last page separately per folder");
        if (google)
        {
            db.Run("INSERT OR IGNORE INTO rescanning SELECT id FROM letters WHERE account=@0", account.Id);
            db.Cursor(account.Id, "history", "");
            db.Cursor(account.Id, "backfill", "");
            await Fetch(new SyncBatch(db, account, new()));
            Check(db.Raw(stored!.Id)!.SequenceEqual(oldRaw) && db.Value<long>("SELECT COUNT(*) FROM rescanning") == 0,
                "a Gmail rescan confined to six months cannot discard older cached messages");
        }
    }
}
