using MimeKit;
using static LockedIn.Network;

namespace LockedIn;

public sealed class GoogleMail(SyncBatch sync, ApiClient api) : IMailTransport
{
    string Root => api.MailRoot;
    string Id => sync.Account.Id;
    Vault Db => sync.Db;
    static readonly Dictionary<string, string> SystemLabels = new()
    {
        [Folders.Inbox] = "INBOX",
        [Folders.Junk] = "SPAM",
        [Folders.Trash] = "TRASH",
        [Folders.Drafts] = "DRAFT",
        [Folders.Sent] = "SENT",
        [Folders.Archive] = ""
    };
    Dictionary<string, string> userLabels = [];
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    async Task Labels(CancellationToken ct)
    {
        if (!long.TryParse(Db.Cursor(Id, "labels"), out var t) || t < Now - 1800)
        {
            var response = await api.Json(Root + "labels", ct);
            foreach (var f in response.Arr("labels").Where(x => x.Str("type") == "user"))
            {
                var name = Clean(f.Str("name"), 200);
                var id = f.Str("id");
                if (name == "" || id == "")
                    continue;
                if (Folders.Standard.Contains(name) || Folders.Virtual(name))
                    name += " (label)";
                Db.SaveFolder(new(Id, name, id));
            }
            Db.Cursor(Id, "labels", Now.ToString(CultureInfo.InvariantCulture));
        }
        userLabels = Db.FolderList(Id).Where(f => !f.LocalOnly && f.Remote.Length > 0).GroupBy(f => f.Remote).ToDictionary(g => g.Key, g => g.First().Name);
    }
    string Folder(HashSet<string> labels)
    {
        if (labels.Contains("TRASH"))
            return Folders.Trash;
        if (labels.Contains("SPAM"))
            return Folders.Junk;
        if (labels.Contains("DRAFT"))
            return Folders.Drafts;
        if (labels.Contains("INBOX"))
            return Folders.Inbox;
        foreach (string id in labels)
        if (userLabels.TryGetValue(id, out string? name))
            return name;
        if (labels.Contains("SENT"))
            return Folders.Sent;
        return Folders.Archive;
    }
    // Parse only the fields needed by the mail store. Retaining a JsonDocument
    // for a large base64 payload can leave a similarly sized rented metadata
    // buffer in the shared pool, even when the message has only a few fields.
    internal static (HashSet<string> Labels, string Thread, byte[]? Mime, DateTimeOffset? Received) ParseResponse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 32 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
        HashSet<string>? labels = null;
        byte[]? raw = null;
        string? thread = null;
        DateTimeOffset? received = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool content = reader.ValueTextEquals("raw"u8);
            bool ids = reader.ValueTextEquals("labelIds"u8);
            bool conversation = reader.ValueTextEquals("threadId"u8);
            bool date = reader.ValueTextEquals("internalDate"u8);
            if (!reader.Read()) throw new JsonException();
            if (content)
            {
                if (raw != null || reader.TokenType != JsonTokenType.String) throw new JsonException();
                if (!reader.ValueIsEscaped)
                    raw = DecodeMessage(reader.ValueSpan);
                else
                {
                    var buffer = new byte[reader.ValueSpan.Length];
                    int n = reader.CopyString(buffer);
                    raw = DecodeMessage(buffer.AsSpan(0, n));
                }
            }
            else if (ids)
            {
                if (labels != null || reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
                labels = [];
                while (reader.Read() && reader.TokenType == JsonTokenType.String)
                {
                    if (reader.ValueSpan.Length > 4096 || labels.Count >= 10000) throw new JsonException();
                    labels.Add(reader.GetString()!);
                }
                if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException();
            }
            else if (conversation)
            {
                if (thread != null || reader.TokenType != JsonTokenType.String || reader.ValueSpan.Length > 4096)
                    throw new JsonException();
                thread = reader.GetString();
            }
            else if (date && reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length <= 20 &&
                long.TryParse(reader.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds) &&
                milliseconds is >= -62135596800000 and <= 253402300799999)
                received = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
            else reader.Skip();
        }
        if (reader.TokenType != JsonTokenType.EndObject || reader.Read()) throw new JsonException();
        return (labels ?? [], thread ?? "", raw, received);
    }

    async Task Get(string id, bool history, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;
        var cached = Db.Existing(Id, "", id);
        if (!history && cached != null && Db.Value<long>("SELECT 1 FROM rescanning WHERE letter=@0", cached.Id) != 1)
            return;
        try
        {
            var bytes = await api.Request(Root + "messages/" + Escape(id) + "?format=" + (cached == null ? "raw" : "minimal"), ct, max: 68 * 1024 * 1024);
            var (labels, threadId, mime, received) = ParseResponse(bytes);
            string folder = Folder(labels);
            bool read = !labels.Contains("UNREAD"), flag = labels.Contains("STARRED");
            if (!sync.Known(folder, "", id, read, flag, cached))
            {
                bool? other = labels.Contains("CATEGORY_PROMOTIONS") || labels.Contains("CATEGORY_SOCIAL") || labels.Contains("CATEGORY_FORUMS") ? true :
                    labels.Contains("CATEGORY_PERSONAL") ? false : null;
                sync.Receive(mime ?? throw new FormatException(), folder, "", id, read, flag, other, threadId, received);
            }
            var stored = cached ?? Db.Existing(Id, "", id);
            if (stored != null)
            {
                var names = labels.Where(userLabels.ContainsKey).Select(key => userLabels[key]).ToList();
                if (labels.Contains("SENT"))
                    names.Add(Folders.Sent);
                if (Db.SetLabels(stored.Id, names))
                    sync.Changes++;
                if (cached != null)
                    Db.Run("DELETE FROM rescanning WHERE letter=@0", stored.Id);
            }
        }
        catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.NotFound) { Db.RemoteGone(Id, "", id); sync.Changes++; }
        catch (Exception ex) when (ex is UserProblem or FormatException) { sync.Problem(ex); }
    }
    async Task History(string cursor, CancellationToken ct)
    {
        string page = Db.Cursor(Id, "historyPage");
        string url = Root + "history?startHistoryId=" + Escape(cursor) + "&maxResults=" + sync.Limit;
        if (page.Length > 0)
            url += "&pageToken=" + Escape(page);
        var history = await api.Json(url, ct);
        var changed = new HashSet<string>();
        foreach (var entry in history.Arr("history"))
        {
            foreach (var m in entry.Arr("messages"))
                changed.Add(m.Str("id"));
            foreach (var property in new[] { "messagesAdded", "labelsAdded", "labelsRemoved", "messagesDeleted" })
                foreach (var row in entry.Arr(property))
                    changed.Add(row.Obj("message").Str("id"));
        }
        foreach (var id in changed)
        {
            await sync.CheckOutbox(this, ct);
            await Get(id, true, ct);
        }
        var next = history.Str("nextPageToken");
        Db.Atomic(() =>
        {
            Db.Cursor(Id, "historyPage", next);
            if (next == "" && history.Str("historyId") != "")
                Db.Cursor(Id, "history", history.Str("historyId"));
        });
        if (next != "")
            sync.More = true;
    }
    async Task Older(string folder, CancellationToken ct)
    {
        var page = sync.OlderPage;
        if (page.Done) return;
        string? label = SystemLabels.TryGetValue(folder, out var system)
            ? system : userLabels.FirstOrDefault(pair => pair.Value == folder).Key;
        if (label == null) return;
        string query = "before:" + page.Before.ToString(CultureInfo.InvariantCulture);
        if (folder == Folders.Archive) query += " -in:inbox -in:sent -in:drafts -in:spam -in:trash";
        var url = Root + "messages?includeSpamTrash=true&maxResults=" + sync.Limit + "&q=" + Escape(query);
        if (label != "") url += "&labelIds=" + Escape(label);
        if (page.Next != "") url += "&pageToken=" + Escape(page.Next);
        JsonElement list;
        try { list = await api.Json(url, ct); }
        catch (ProviderFailure ex) when (page.Next != "" && ex.Status == HttpStatusCode.BadRequest)
        {
            sync.OlderCursor(page with { Next = "" });
            throw;
        }
        if (list.Obj("messages").ValueKind != JsonValueKind.Array && list.Str("resultSizeEstimate") != "0")
            throw new FormatException();
        foreach (var m in list.Arr("messages"))
        {
            ct.ThrowIfCancellationRequested();
            await Get(m.Str("id"), false, ct);
        }
        string next = list.Str("nextPageToken");
        ct.ThrowIfCancellationRequested();
        sync.OlderCursor(page with { Next = next, Done = next == "" });
    }
    public async Task Pull(CancellationToken ct)
    {
        await Labels(ct);
        if (sync.OlderFolder is { } folder)
        {
            await Older(folder, ct);
            return;
        }
        string cursor = Db.Cursor(Id, "history");
        if (cursor != "")
        {
            try
            {
                await History(cursor, ct);
            }
            catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.NotFound)
            {
                // A history identifier can expire. Keep the old snapshot available until
                // every page of a fresh provider inventory has been processed.
                cursor = "";
                Db.Atomic(() =>
                {
                    // A recent-only inventory cannot establish that an older
                    // message is gone. Keep older copies available offline.
                    Db.Run("DELETE FROM rescanning WHERE letter IN (SELECT id FROM letters WHERE account=@0)", Id);
                    Db.Run("INSERT OR IGNORE INTO rescanning SELECT id FROM letters WHERE account=@0 AND remote<>'' AND stamp>=@1",
                        Id, sync.RecentSince);
                    Db.Cursor(Id, "history", "");
                    Db.Cursor(Id, "historyPage", "");
                    Db.Cursor(Id, "backfill", "");
                });
            }
        }
        if (cursor == "")
        {
            var profile = await api.Json(Root + "profile", ct);
            Db.Cursor(Id, "history", profile.Str("historyId"));
        }
        string page = Db.Cursor(Id, "backfill");
        if (page == "done")
            return;
        // Pin the six-calendar-month boundary for all pages in this traversal.
        // Tokens from the old unbounded request cannot be reused with a new q.
        if (page == "" || !long.TryParse(Db.Cursor(Id, "recent-start"), out long since) || since <= 0)
        {
            since = sync.RecentSince;
            if (page != "") Db.Cursor(Id, "backfill", "");
            page = "";
            // A reset (including an interrupted upgrade or stopping retries)
            // may have marked all mail for reconciliation. This snapshot only
            // establishes which messages are present inside its date range.
            Db.Run("DELETE FROM rescanning WHERE letter IN (SELECT id FROM letters WHERE account=@0 AND stamp<@1)", Id, since);
            Db.Cursor(Id, "recent-start", since.ToString(CultureInfo.InvariantCulture));
        }
        string url = Root + "messages?includeSpamTrash=true&maxResults=" + sync.Limit +
            "&q=" + Escape("after:" + (since - 1).ToString(CultureInfo.InvariantCulture));
        if (page != "")
            url += "&pageToken=" + Escape(page);
        JsonElement snapshot;
        try
        {
            snapshot = await api.Json(url, ct);
        }
        catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.BadRequest && page != "") { Db.Cursor(Id, "backfill", ""); throw; }
        if (snapshot.Obj("messages").ValueKind != JsonValueKind.Array && snapshot.Str("resultSizeEstimate") != "0")
            throw new FormatException();
        foreach (var m in snapshot.Arr("messages"))
        {
            await sync.CheckOutbox(this, ct);
            await Get(m.Str("id"), false, ct);
        }
        var next = snapshot.Str("nextPageToken");
        Db.Atomic(() =>
        {
            if (next.Length == 0)
            {
                sync.Changes += Db.Run("""
                    DELETE FROM letters WHERE account=@0 AND stamp>=@1 AND id IN (SELECT letter FROM rescanning)
                    AND NOT EXISTS(SELECT 1 FROM pending WHERE letter=letters.id)
                    """, Id, since);
                Db.Run("DELETE FROM rescanning WHERE letter IN (SELECT id FROM letters WHERE account=@0)", Id);
            }
            Db.Cursor(Id, "backfill", next.Length > 0 ? next : "done");
        });
        if (next.Length > 0)
            sync.More = true;
    }
    public async Task Apply(Pending p, Letter? m, CancellationToken ct)
    {
        if (p.Change == Change.CreateFolder)
        {
            var data = await api.Json(Root + "labels", ct, HttpMethod.Post, new
            {
                name = p.Value,
                labelListVisibility = "labelShow",
                messageListVisibility = "show"
            });
            string key = data.Str("id");
            if (key == "")
                throw new FormatException();
            Db.Atomic(() => { Db.SaveFolder(new(Id, p.Value, key)); Db.Complete(p); });
            return;
        }
        var url = Root + "messages/" + Escape(m!.Remote);
        var add = new List<string>();
        var remove = new List<string>();
        if (p.Change == Change.Read)
            (p.Value == "1" ? remove : add).Add("UNREAD");
        else if (p.Change == Change.Flag)
            (p.Value == "1" ? add : remove).Add("STARRED");
        else if (p.Change == Change.Move)
        {
            if (p.Value == Folders.Trash)
            {
                await api.Json(url + "/trash", ct, HttpMethod.Post);
                Db.Complete(p);
                return;
            }
            var current = await api.Json(url + "?format=minimal", ct);
            var ids = current.Arr("labelIds").Select(x => x.GetString() ?? "").ToHashSet();
            if (ids.Contains("TRASH"))
                await api.Json(url + "/untrash", ct, HttpMethod.Post);
            string? key = SystemLabels.GetValueOrDefault(p.Value) ?? Db.FolderList(Id).FirstOrDefault(f => f.Name == p.Value)?.Remote;
            if (key == null || key == "" && p.Value != Folders.Archive)
                throw new UserProblem(L("Gmail label is unavailable.", "تصنيف Gmail غير متاح."));
            if (key != "")
                add.Add(key);
            if (key != "INBOX")
                remove.Add("INBOX");
            if (key != "SPAM" && ids.Contains("SPAM"))
                remove.Add("SPAM");
            // The source the user saw is durable. Gmail can return the other label
            // ids in any order, including during an offline series of moves.
            var source = Db.FolderList(Id).FirstOrDefault(f => f.Name == p.Source)?.Remote;
            if (!string.IsNullOrEmpty(source) && source != key && ids.Contains(source))
                remove.Add(source);
        }
        await api.Json(url + "/modify", ct, HttpMethod.Post, new
        {
            addLabelIds = add,
            removeLabelIds = remove
        });
        Db.Complete(p);
    }
    public async Task<Submission> Submit(MimeMessage message, Composition draft, byte[] mimeBytes, Action submitting, CancellationToken ct)
    {
        var data = new Dictionary<string, string>();
        if (draft.ReplyId.Length > 0)
        {
            var thread = Db.Value<string>("SELECT thread FROM letters WHERE account=@0 AND mid=@1 AND remote<>'' LIMIT 1", Id, draft.ReplyId);
            if (!string.IsNullOrEmpty(thread))
                data["threadId"] = thread;
        }
        if (mimeBytes.Length > 4 * 1024 * 1024)
        {
            const string url = "https://gmail.googleapis.com/upload/gmail/v1/users/me/messages/send?uploadType=";
            var media = new ByteArrayContent(mimeBytes);
            media.Headers.ContentType = new("message/rfc822");
            HttpContent content = media;
            if (data.Count != 0)
            {
                content = new MultipartContent("related"){
                    new StringContent(JsonSerializer.Serialize(data),Encoding.UTF8,"application/json"),media
                };
            }
            submitting();
            var reply = await api.Request(url + (content == media ? "media" : "multipart"), ct, HttpMethod.Post, content, max: 1024 * 1024);
            return new(JsonSerializer.Deserialize<JsonElement>(reply).Str("id"));
        }
        data["raw"] = B64(mimeBytes);
        submitting();
        var result = await api.Json(Root + "messages/send", ct, HttpMethod.Post, data);
        return new(result.Str("id"));
    }
}
