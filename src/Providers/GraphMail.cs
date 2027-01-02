using MimeKit;
using static LockedIn.Network;

namespace LockedIn;

public sealed class GraphMail(SyncBatch sync, ApiClient api) : IMailTransport
{
    string Root => api.MailRoot;
    Vault Db => sync.Db;
    string Id => sync.Account.Id;
    static readonly Dictionary<string, string> Standard = new()
    {
        [Folders.Inbox] = "inbox",
        [Folders.Sent] = "sentitems",
        [Folders.Archive] = "archive",
        [Folders.Trash] = "deleteditems",
        [Folders.Junk] = "junkemail",
        [Folders.Drafts] = "drafts"
    };
    string Key(string name) => Db.FolderList(Id).FirstOrDefault(f => f.Name == name)?.Remote ?? Standard.GetValueOrDefault(name, "");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    async Task Discover(CancellationToken ct)
    {
        if (long.TryParse(Db.Cursor(Id, "graph:folders"), out long last) && last > Now - 1800)
            return;
        Dictionary<string, string> known = [];
        foreach (var (name, well) in Standard)
        {
            try
            {
                var entry = await api.Json(Root + "mailFolders/" + well + "?$select=id", ct);
                string id = entry.Str("id");
                if (id.Length == 0)
                    continue;
                known[id] = name;
                Db.SaveFolder(new(Id, name, id));
            }
            catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.NotFound && name != Folders.Inbox) { }
        }
        var queue = new Queue<(string Parent, string Path, int Depth)>();
        queue.Enqueue(("mailFolders", "", 0));
        int visited = 0;
        while (queue.TryDequeue(out var parent) && ++visited <= 150)
        {
            var url = Root + parent.Parent + "?$top=100&$select=id,displayName,childFolderCount";
            int pages = 0;
            while (url.Length > 0 && ++pages <= 30)
            {
                var list = await api.Json(url, ct);
                foreach (var item in list.Arr("value"))
                {
                    var id = item.Str("id");
                    if (id == "")
                        continue;
                    if (!known.TryGetValue(id, out string? name))
                    {
                        name = Clean(item.Str("displayName"), 120).Replace('/', '∕');
                        if (name.Length == 0 || name is "Outbox" or "Conversation History" or "Sync Issues")
                            continue;
                        if (parent.Path.Length == 0 && (Folders.Standard.Contains(name) || Folders.Virtual(name)))
                            name += " (server)";
                        name = parent.Path + name;
                        Db.SaveFolder(new(Id, name, id));
                    }
                    if (item.Str("childFolderCount") != "0" && item.Str("childFolderCount") != "" && parent.Depth < 12)
                        queue.Enqueue(("mailFolders/" + Escape(id) + "/childFolders", name + "/", parent.Depth + 1));
                }
                url = list.Str("@odata.nextLink");
            }
        }
        Db.Cursor(Id, "graph:folders", Now.ToString(CultureInfo.InvariantCulture));
    }
    const string fields = "id,conversationId,receivedDateTime,isRead,flag,inferenceClassification";
    async Task<int> ReceiveChanges(string folder, IEnumerable<JsonElement> changes, CancellationToken ct)
    {
        int fetched = 0;
        foreach (var change in changes)
        {
            await sync.CheckOutbox(this, ct);
            string id = change.Str("id");
            if (id.Length == 0)
                continue;
            if (change.TryGetProperty("@removed", out _))
            {
                Db.RemoteGone(Id, "", id, folder);
                sync.Changes++;
                continue;
            }
            var cached = Db.Existing(Id, "", id);
            if (cached != null)
                Db.Run("DELETE FROM rescanning WHERE letter=@0", cached.Id);
            bool read = change.TryGetProperty("isRead", out _) ? change.Bool("isRead") : cached?.Read ?? false;
            var status = change.Obj("flag").Str("flagStatus");
            bool flag = status == "" ? cached?.Flag ?? false : status == "flagged";
            if (cached != null && sync.Known(folder, "", id, read, flag, cached))
                continue;
            // Keep the unfiltered delta cursor so large folders and old
            // moves/deletions remain accurate. Skip only uncached old MIME.
            bool dated = DateTimeOffset.TryParse(change.Str("receivedDateTime"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var received);
            if (sync.OlderFolder == null && dated && received.ToUnixTimeSeconds() < sync.RecentSince)
                continue;
            try
            {
                byte[] raw = await api.Request(Root + "messages/" + Escape(id) + "/$value", ct, max: FileSafety.MaxMessage);
                sync.Receive(raw, folder, "", id, read, flag, change.Str("inferenceClassification") == "other",
                    change.Str("conversationId"), dated ? received : null);
                fetched++;
            }
            catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.NotFound) { }
            catch (Exception ex) when (ex is FormatException or UserProblem) { sync.Problem(ex); }
        }
        return fetched;
    }

    async Task Older(string folder, CancellationToken ct)
    {
        var page = sync.OlderPage;
        if (page.Done) return;
        string key = Key(folder);
        if (key == "") return;
        string before = DateTimeOffset.FromUnixTimeSeconds(page.Before).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string url = page.Next != "" ? page.Next : Root + "mailFolders/" + Escape(key) + "/messages?$select=" + fields +
            "&$orderby=receivedDateTime%20desc&$filter=receivedDateTime%20lt%20" + Escape(before) +
            "&$top=" + Math.Min(sync.Limit, 100);
        JsonElement list;
        try { list = await api.Json(url, ct); }
        catch (ProviderFailure ex) when (page.Next != "" && ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.Gone)
        {
            sync.OlderCursor(page with { Next = "" });
            throw;
        }
        if (list.Obj("value").ValueKind != JsonValueKind.Array) throw new FormatException();
        await ReceiveChanges(folder, list.Arr("value"), ct);
        string next = list.Str("@odata.nextLink");
        ct.ThrowIfCancellationRequested();
        sync.OlderCursor(page with { Next = next, Done = next == "" });
    }

    public async Task Pull(CancellationToken ct)
    {
        if (sync.OlderFolder is { } folder)
        {
            await Older(folder, ct);
            return;
        }
        await Discover(ct);
        var folders = Db.FolderList(Id).Where(f => !f.LocalOnly && f.Remote.Length > 0).OrderBy(f => f.Name == Folders.Inbox ? 0 : f.Name == Folders.Sent ? 1 : 2).ToList();
        if (folders.Count == 0)
            folders.Add(new(Id, Folders.Inbox, "inbox"));
        int fetched = 0;
        foreach (var f in folders)
        {
            ct.ThrowIfCancellationRequested();
            string cursor = "graph:" + f.Remote;
            string url = Db.Cursor(Id, cursor);
            string list = Root + "mailFolders/" + Escape(f.Remote) + "/messages";
            bool continuing = url.Length != 0;
            if (!continuing)
                url = list + "/delta?$select=" + fields + "&$orderby=receivedDateTime%20desc";
            JsonElement delta;
            try
            {
                delta = await api.Json(url, ct, prefer: "odata.maxpagesize=" + Math.Max(1, Math.Min(100, sync.Limit - fetched)));
            }
            catch (ProviderFailure ex) when (ex.Status is HttpStatusCode.Gone or HttpStatusCode.NotFound)
            {
                Db.Atomic(() =>
                {
                    if (continuing)
                    {
                        Db.Run("INSERT OR IGNORE INTO rescanning SELECT id FROM letters WHERE account=@0 AND folder=@1 AND remote<>''", Id, f.Name);
                        sync.More = true;
                    }
                    Db.Cursor(Id, cursor, "");
                    Db.Cursor(Id, cursor + ":pages", "");
                    Db.Cursor(Id, "graph:folders", "");
                });
                continue;
            }
            if (delta.Obj("value").ValueKind != JsonValueKind.Array)
                throw new FormatException();
            var changes = delta.Arr("value").ToList();
            // During the first large delta traversal, new mail may be absent from the
            // old snapshot. Check the head separately without moving the delta cursor.
            if (f.Name == Folders.Inbox && Db.Cursor(Id, cursor + ":pages") == "1" &&
                (!long.TryParse(Db.Cursor(Id, "graph:recent"), out long lastHead) || Now - lastHead >= 60))
            {
                var top = await api.Json(list + "?$select=" + fields + "&$orderby=receivedDateTime%20desc&$top=" + Math.Min(20, sync.Limit), ct);
                changes.AddRange(top.Arr("value"));
                Db.Cursor(Id, "graph:recent", Now.ToString(CultureInfo.InvariantCulture));
            }
            fetched += await ReceiveChanges(f.Name, changes, ct);
            string next = delta.Str("@odata.nextLink");
            bool more = next.Length > 0;
            if (more)
                sync.More = true;
            else
                next = delta.Str("@odata.deltaLink");
            if (next.Length > 0)
                Db.Atomic(() =>
                {
                    Db.Cursor(Id, cursor, next);
                    Db.Cursor(Id, cursor + ":pages", more ? "1" : "");
                    if (!more)
                    {
                        sync.Changes += Db.Run("""
                        DELETE FROM letters WHERE account=@0 AND folder=@1 AND id IN (SELECT letter FROM rescanning)
                        AND NOT EXISTS(SELECT 1 FROM pending WHERE letter=letters.id)
                        """, Id, f.Name);
                        Db.Run("DELETE FROM rescanning WHERE letter IN (SELECT id FROM letters WHERE account=@0 AND folder=@1)", Id, f.Name);
                    }
                });
            if (fetched >= sync.Limit)
            {
                sync.More = true;
                break;
            }
        }
    }
    public async Task Apply(Pending p, Letter? m, CancellationToken ct)
    {
        if (p.Change == Change.CreateFolder)
        {
            var parts = p.Value.Split('/');
            string url = Root + "mailFolders";
            if (parts.Length > 1)
            {
                var parent = Key(string.Join("/", parts.SkipLast(1)));
                if (parent == "")
                    throw new InvalidOperationException("Parent folder");
                url += "/" + Escape(parent) + "/childFolders";
            }
            var response = await api.Json(url, ct, HttpMethod.Post, new
            {
                displayName = parts[^1]
            });
            var key = response.Str("id");
            if (key == "")
                throw new FormatException();
            Db.Atomic(() => { Db.SaveFolder(new(Id, p.Value, key)); Db.Complete(p); });
            return;
        }
        var endpoint = Root + "messages/" + Escape(m!.Remote);
        if (p.Change == Change.Move)
        {
            string key = Key(p.Value);
            if (key == "")
                throw new UserProblem(L("Destination folder is unavailable.", "مجلد الوجهة غير متاح."));
            var result = await api.Json(endpoint + "/move", ct, HttpMethod.Post, new
            {
                destinationId = key
            });
            string remote = result.Str("id");
            Db.Complete(p, remote == "" ? m.Remote : remote);
            return;
        }
        object patch = p.Change == Change.Read ? new
        {
            isRead = p.Value == "1"
        } : new
        {
            flag = new
            {
                flagStatus = p.Value == "1" ? "flagged" : "notFlagged"
            }
        };
        await api.Json(endpoint, ct, HttpMethod.Patch, patch);
        Db.Complete(p);
    }
    public async Task<Submission> Submit(MimeMessage message, Composition draft, byte[] mimeBytes, Action submitting, CancellationToken ct)
    {
        const int direct = 3 * 1024 * 1024;
        static HttpContent Mime(byte[] bytes) => new StringContent(Convert.ToBase64String(bytes), Encoding.ASCII, "text/plain");
        if (mimeBytes.Length <= direct)
        {
            submitting();
            await api.Request(Root + "sendMail", ct, HttpMethod.Post, Mime(mimeBytes));
            return new();
        }
        using var envelope = MailCodec.Build(draft with
        {
            Files = []
        }, sync.Account);
        byte[] baseBytes = MailCodec.Bytes(envelope);
        if (baseBytes.Length > direct || draft.Files.Count == 0)
            throw new UserProblem(L("The message text exceeds the Microsoft limit.", "يتجاوز نص الرسالة حد Microsoft."));
        // From here, never replay an ambiguous POST. A failed upload can leave a
        // provider draft. The outbox presents the original for explicit review.
        submitting();
        var created = await api.Request(Root + "messages", ct, HttpMethod.Post, Mime(baseBytes), max: 8 * 1024 * 1024);
        var id = JsonSerializer.Deserialize<JsonElement>(created).Str("id");
        if (string.IsNullOrEmpty(id))
            throw new FormatException();
        var path = Root + "messages/" + Escape(id);
        foreach (var file in draft.Files)
        {
            string name = FileSafety.FileName(file.Name);
            string media = ContentType.TryParse(file.Type, out var type) ? type.MimeType : "application/octet-stream";
            var item = new Dictionary<string, object> { { "name", name }, { "contentType", media }, { "isInline", file.Inline } };
            if (file.ContentId.Length != 0)
                item["contentId"] = file.ContentId;
            if (file.Data.Length < direct)
            {
                item["@odata.type"] = "#microsoft.graph.fileAttachment";
                item["contentBytes"] = Convert.ToBase64String(file.Data);
                await api.Json(path + "/attachments", ct, HttpMethod.Post, item);
            }
            else
            {
                item["attachmentType"] = "file";
                item["size"] = file.Data.Length;
                var session = await api.Json(path + "/attachments/createUploadSession", ct, HttpMethod.Post, new
                {
                    AttachmentItem = item
                });
                await api.UploadAttachment(session.Str("uploadUrl"), file.Data, ct);
            }
        }
        await api.Request(path + "/send", ct, HttpMethod.Post);
        return new(id);
    }
}
