using Microsoft.Data.Sqlite;

namespace LockedIn;

public sealed partial class Vault
{
    // Keep the select order and mapping together. Raw MIME is never part of a list query.
    const string Columns = "id,account,folder,remote,rf,mid,thread,sender,addr,recipients,subject,preview,stamp,seen,flag,pin,other,files,category,snooze,reminder,delivery,due,error";
    static Letter Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Account = r.GetString(1),
        Folder = r.GetString(2),
        Remote = r.GetString(3),
        RemoteFolder = r.GetString(4),
        MessageId = r.GetString(5),
        Thread = r.GetString(6),
        Sender = r.GetString(7),
        Address = r.GetString(8),
        Recipients = r.GetString(9),
        Subject = r.GetString(10),
        Preview = r.GetString(11),
        Date = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(12)),
        Read = r.GetBoolean(13),
        Flag = r.GetBoolean(14),
        Pin = r.GetBoolean(15),
        Other = r.GetBoolean(16),
        HasFiles = r.GetBoolean(17),
        Category = r.GetString(18),
        Snooze = r.GetInt64(19),
        Reminder = r.GetInt64(20),
        Delivery = (Delivery)r.GetInt32(21),
        Due = r.GetInt64(22),
        Error = r.GetString(23),
        GroupSize = r.FieldCount > 24 ? r.GetInt32(24) : 1
    };
    static readonly string UpsertSql = $"""
        INSERT INTO letters({Columns})
        VALUES({string.Join(",", Enumerable.Range(0, 24).Select(i => "@" + i))})
        ON CONFLICT(id) DO UPDATE SET {string.Join(",", Columns.Split(',').Skip(1).Select(c => c + "=excluded." + c))} RETURNING id
        """;
    internal readonly record struct CachedMime(byte[]? Bytes, int OriginalSize = 0)
    {
        // Use a bounded scratch buffer. Larger media that cannot fit stays
        // unchanged. No decompressed copy is needed to display a list row.
        internal static CachedMime Pack(byte[] raw)
        {
            if (raw.Length is < 1024 or > FileSafety.MaxMessage) return new(raw);
            int capacity = Math.Min(4 * 1024 * 1024, raw.Length - raw.Length / 8);
            // Keep common newsletter buffers reusable, but don't strand a
            // multi-megabyte attachment buffer in each sync worker's pool.
            bool pooled = capacity <= 128 * 1024;
            var buffer = pooled ? System.Buffers.ArrayPool<byte>.Shared.Rent(capacity) :
                GC.AllocateUninitializedArray<byte>(capacity);
            try
            {
                if (System.IO.Compression.BrotliEncoder.TryCompress(raw, buffer.AsSpan(0, capacity),
                    out int written, quality: 1, window: 20))
                    return new(buffer.AsSpan(0, written).ToArray(), raw.Length);
                return new(raw);
            }
            finally
            {
                if (pooled) System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                else System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer);
            }
        }
        internal byte[]? Unpack()
        {
            if (OriginalSize == 0) return Bytes;
            if (Bytes == null || OriginalSize is < 1 or > FileSafety.MaxMessage || Bytes.Length >= OriginalSize)
                throw new InvalidDataException();
            var raw = GC.AllocateUninitializedArray<byte>(OriginalSize);
            if (!System.IO.Compression.BrotliDecoder.TryDecompress(Bytes, raw, out int length) || length != OriginalSize)
                throw new InvalidDataException();
            return raw;
        }
    }
    public long Store(Letter m, string text, byte[]? raw, Composition? edit = null) =>
        StoreCached(m, text, raw != null && edit == null && m.Remote.Length != 0
            ? CachedMime.Pack(raw) : new CachedMime(raw), edit);

    internal long StoreCached(Letter m, string text, CachedMime body, Composition? edit = null)
    {
        Atomic(() =>
        {
            if (m.Thread.Length == 0)
                m.Thread = m.MessageId.Length > 0 ? m.MessageId : Ids.New();
            m.Id = Value<long>(UpsertSql, m.Id == 0 ? null : m.Id, m.Account, m.Folder, m.Remote, m.RemoteFolder, m.MessageId, m.Thread, m.Sender, m.Address, m.Recipients,
                m.Subject, m.Preview, m.Date.ToUnixTimeSeconds(), m.Read, m.Flag, m.Pin, m.Other, m.HasFiles, m.Category, m.Snooze, m.Reminder, (int)m.Delivery, m.Due, m.Error);
            Run("INSERT OR REPLACE INTO bodies(id,raw,compose,raw_bytes) VALUES(@0,@1,@2,@3)",
                m.Id, body.Bytes, edit == null ? null : JsonSerializer.SerializeToUtf8Bytes(edit), body.OriginalSize);
            Run("INSERT OR REPLACE INTO search(rowid,sender,recipients,subject,body) VALUES(@0,@1,@2,@3,@4)", m.Id, m.Sender + " " + m.Address, m.Recipients, m.Subject, text);
        });
        return m.Id;
    }
    public Letter? LetterById(long id) => Query($"SELECT {Columns} FROM letters WHERE id=@0", Map, id).FirstOrDefault();
    public Letter? Existing(string account, string rf, string remote) => Query($"SELECT {Columns} FROM letters WHERE account=@0 AND rf=@1 AND remote=@2 AND remote<>''", Map, account, rf, remote).FirstOrDefault();
    public Letter? ByMessageId(string account, string mid, string folder) => Query($"SELECT {Columns} FROM letters WHERE account=@0 AND mid=@1 AND folder=@2 AND mid<>'' LIMIT 1", Map, account, mid, folder).FirstOrDefault();
    public byte[]? Raw(long id) => Query("SELECT raw,raw_bytes FROM bodies WHERE id=@0",
        r => new CachedMime(r.IsDBNull(0) ? null : (byte[])r[0], r.GetInt32(1)), id).FirstOrDefault().Unpack();
    internal (Composition? Draft, CachedMime Message) ReaderBody(long id)
    {
        // Fetch the active representation in one consistent snapshot. Parse
        // and decompress only after releasing the database lock.
        var row = Query("SELECT compose IS NOT NULL,coalesce(compose,raw),raw_bytes FROM bodies WHERE id=@0",
            r => (Editing: r.GetBoolean(0), Data: r.IsDBNull(1) ? null : (byte[])r[1], Length: r.GetInt32(2)),
            id).FirstOrDefault();
        return row.Editing ? (JsonSerializer.Deserialize<Composition>(row.Data!), default) :
            (null, new CachedMime(row.Data, row.Length));
    }
    public Composition? Draft(long id)
    {
        var data = Value<byte[]>("SELECT compose FROM bodies WHERE id=@0", id);
        return data == null ? null : JsonSerializer.Deserialize<Composition>(data);
    }
    public List<Letter> Conversation(Letter m, int max = 100) => Query($"SELECT {Columns} FROM letters WHERE account=@0 AND thread=@1 AND folder NOT IN ('Junk Email','Deleted Items','Outbox','Drafts') ORDER BY stamp DESC LIMIT @2", Map, m.Account, m.Thread, max);
    // The profile only needs the same metadata already visible in the
    // message list. Page on a stable pair so simultaneous deliveries or
    // identical timestamps cannot make older entries skip or repeat.
    internal sealed record HistoryEntry(long Id, long Stamp, string Subject, string Preview, string Folder, bool Read, bool Files);
    internal List<HistoryEntry> SenderHistory(Letter message, string email, int take, HistoryEntry? before = null, bool withFiles = false)
    {
        if (!ProviderOptions.AddressValid(email) || message.Account == Ids.All) return [];
        return Query("""
            SELECT id, stamp, subject, preview, folder, seen, files FROM letters
            WHERE account=@0 AND addr=@1 COLLATE NOCASE AND id<>@2 AND (stamp,id)<(@3,@4)
              AND folder NOT IN ('Junk Email','Deleted Items','Outbox','Drafts') AND (@5=0 OR files=1)
            ORDER BY stamp DESC, id DESC LIMIT @6
            """, r => new HistoryEntry(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3),
                r.GetString(4), r.GetBoolean(5), r.GetBoolean(6)), message.Account, email, message.Id,
                before?.Stamp ?? long.MaxValue, before?.Id ?? long.MaxValue, withFiles ? 1 : 0, Math.Clamp(take, 1, 11));
    }
    public Dictionary<(string, string), long> Counts()
    {
        // Keep secondary labels on the outer side of the join. A mailbox with no
        // Gmail labels should only scan the partial unread, snooze and flag indexes.
        var rows = Query("""
            SELECT account,folder,COUNT(*) FROM letters WHERE snooze=0 AND (seen=0 OR folder IN ('Drafts','Outbox'))
            GROUP BY account,folder UNION ALL SELECT account,'Snoozed',COUNT(*) FROM letters WHERE snooze>0 GROUP BY account
            UNION ALL SELECT account,'Flagged',COUNT(*) FROM letters WHERE flag=1 AND folder NOT IN ('Deleted Items','Junk Email') GROUP BY account
            UNION ALL SELECT m.account,l.folder,COUNT(*) FROM labels l CROSS JOIN letters m ON m.id=l.letter
              WHERE l.folder<>m.folder AND m.snooze=0 AND m.seen=0 AND m.folder NOT IN ('Deleted Items','Junk Email')
              GROUP BY m.account,l.folder
            """, r => (r.GetString(0), r.GetString(1), r.GetInt64(2)));
        var result = new Dictionary<(string, string), long>();
        foreach (var (a, f, n) in rows)
        {
            result[(a, f)] = result.GetValueOrDefault((a, f)) + n;
            result[(Ids.All, f)] = result.GetValueOrDefault((Ids.All, f)) + n;
        }
        return result;
    }
    public List<string> Addresses(string hint, int limit = 8)
    {
        if (hint.Trim().Length == 0)
            return [];
        var term = SearchSyntax.FtsTerm(hint);
        if (term == "")
            return [];
        return Query("""
            SELECT DISTINCT addr FROM letters WHERE id IN
              (SELECT rowid FROM search WHERE search MATCH @0 LIMIT 150)
              AND folder NOT IN ('Junk Email','Deleted Items') AND addr<>'' ORDER BY stamp DESC LIMIT @1
            """, r => r.GetString(0), "sender:(" + term + ")", limit);
    }
    internal sealed record CachedSelection(List<long> Ids, HashSet<string> Accounts, bool Outbox, bool OnlyTrash, bool Unread);

    internal CachedSelection MatchingSelection(MailQuery q)
    {
        // Freeze the user's current filter and IDs. New mail arriving later
        // must never be acted on just because it also matches the query.
        var (where, args) = SearchSyntax.Build(q);
        HashSet<string> accounts = [];
        bool outbox = false, onlyTrash = true, unread = false;
        var ids = Query($"SELECT id,account,folder,seen FROM letters WHERE {where} ORDER BY id", r =>
        {
            accounts.Add(r.GetString(1));
            string folder = r.GetString(2);
            outbox |= folder == Folders.Outbox;
            onlyTrash &= folder == Folders.Trash;
            unread |= !r.GetBoolean(3);
            return r.GetInt64(0);
        }, args.ToArray());
        return new(ids, accounts, outbox, onlyTrash, unread);
    }

    internal void MarkSelection(IReadOnlyList<long> ids, bool read)
    {
        if (ids.Count == 0) return;
        if (ids.Count == 1)
        {
            Modify(ids[0], Change.Read, read ? "1" : "0");
            return;
        }
        // The selection is a snapshot. Do not re-run the search after delivery,
        // touch message bodies, or deserialize an account for each selected row.
        Atomic(() =>
        {
            Run("CREATE TEMP TABLE mark_mail(id INTEGER PRIMARY KEY)");
            try
            {
                foreach (var part in ids.Chunk(512))
                    Run("""
                        INSERT OR IGNORE INTO temp.mark_mail
                        SELECT id FROM letters WHERE seen<>@0 AND id IN (SELECT value FROM json_each(@1))
                        """, read, JsonSerializer.Serialize(part));
                foreach (var account in Accounts())
                {
                    if (account.Provider == Provider.Pop || account.Id == Ids.Local) continue;
                    Run("""
                        DELETE FROM pending WHERE account=@0 AND kind=@1 AND letter IN (SELECT id FROM temp.mark_mail)
                        """, account.Id, (int)Change.Read);
                    Run("""
                        INSERT INTO pending(letter,account,kind,val,source)
                        SELECT id,account,@1,@2,folder FROM letters
                        WHERE account=@0 AND id IN (SELECT id FROM temp.mark_mail) AND (remote<>'' OR (@3 AND rf<>''))
                        ORDER BY id
                        """, account.Id, (int)Change.Read, read ? "1" : "0", account.Provider == Provider.Imap);
                }
                Run("UPDATE letters SET seen=@0 WHERE id IN (SELECT id FROM temp.mark_mail)", read);
            }
            finally { Run("DROP TABLE temp.mark_mail"); }
        });
    }

    public List<Letter> List(MailQuery q, Letter? after = null)
    {
        var (where, args) = SearchSyntax.Build(q);
        var order = q.Sort switch
        {
            Sort.Newest => "stamp DESC,id DESC",
            Sort.Oldest => "stamp,id",
            Sort.Subject => "subject COLLATE NOCASE,stamp DESC,id",
            _ => "sender COLLATE NOCASE,stamp DESC,id"
        };
        // Seek from the last displayed row. A delivery above it while the user
        // is scrolling must not repeat the last message or skip an older one.
        string boundary = "";
        if (after != null)
        {
            string Bind(object value)
            {
                string slot = "@" + args.Count;
                args.Add(value);
                return slot;
            }
            string pin = Bind(after.Pin ? 1 : 0), time = Bind(after.Date.ToUnixTimeSeconds()), id = Bind(after.Id);
            if (q.Sort == Sort.Newest)
                boundary = $"(pin,stamp,id)<({pin},{time},{id})";
            else
            {
                string tail = $"(stamp,id)>({time},{id})";
                if (q.Sort is Sort.Sender or Sort.Subject)
                {
                    string column = q.Sort == Sort.Subject ? "subject COLLATE NOCASE" : "sender COLLATE NOCASE";
                    string value = Bind(q.Sort == Sort.Subject ? after.Subject : after.Sender);
                    tail = $"({column}>{value} OR ({column}={value} AND (stamp<{time} OR (stamp={time} AND id>{id}))))";
                }
                boundary = $"(pin<{pin} OR (pin={pin} AND {tail}))";
            }
        }
        string pageWhere = boundary == "" ? where : $"{where} AND {boundary}";
        string sql;
        var paging = $" LIMIT @{args.Count} OFFSET @{args.Count + 1}";
        args.Add(Math.Clamp(q.Limit, 1, 2000));
        args.Add(after == null ? Math.Max(q.Offset, 0) : 0);
        if (q.Threads && q.Folder is not (Folders.Drafts or Folders.Outbox))
        {
            // In the usual date view, find heads in page order. The correlated lookups
            // use a covering index, so a small page does not rank the entire mailbox.
            if (q.Sort == Sort.Newest && string.IsNullOrWhiteSpace(q.Search) && q.Filter == Filter.All && Folders.Standard.Contains(q.Folder) && q.Folder != Folders.Sent && !Folders.Virtual(q.Folder))
            {
                string same = "s.account=h.account AND s.thread=h.thread AND s.folder=h.folder AND s.snooze=0";
                if (q.Other.HasValue && q.Folder == Folders.Inbox)
                    same += " AND s.other=h.other";
                sql = $"""
                    SELECT {Columns},(SELECT COUNT(*) FROM letters s WHERE {same})
                    FROM letters h WHERE {pageWhere} AND h.id=(
                       SELECT s.id FROM letters s WHERE {same} ORDER BY s.pin DESC,s.stamp DESC,s.id DESC LIMIT 1)
                    ORDER BY pin DESC,{order}{paging}
                    """;
                return Query(sql, Map, args.ToArray());
            }
            // Rank only the matching rows for search, filters and non-date sorts.
            sql = $"""
                WITH grouped AS (
                  SELECT id,ROW_NUMBER() OVER w AS rn,COUNT(*) OVER (PARTITION BY account,thread) AS n
                  FROM letters WHERE {where}
                  WINDOW w AS (PARTITION BY account,thread ORDER BY pin DESC,{order})
                )
                SELECT {Columns},g.n FROM letters JOIN (SELECT id AS gid,n FROM grouped WHERE rn=1) g ON letters.id=g.gid
                {(boundary == "" ? "" : "WHERE " + boundary)}
                ORDER BY pin DESC,{order}{paging}
                """;
        }
        else
            sql = $"SELECT {Columns} FROM letters WHERE {pageWhere} ORDER BY pin DESC,{order}{paging}";
        return Query(sql, Map, args.ToArray());
    }
    public void SetLocal(long id, string field, object val)
    {
        if (field is not ("pin" or "other" or "snooze" or "reminder" or "category" or "error"))
            throw new ArgumentException(nameof(field));
        Run($"UPDATE letters SET {field}=@0 WHERE id=@1", val, id);
    }
    public bool SetLabels(long id, IEnumerable<string> names)
    {
        bool changed = false;
        var folders = names.ToHashSet(StringComparer.Ordinal);
        Atomic(() =>
        {
            if (PendingFor(id))
                return;
            var old = Query("SELECT folder FROM labels WHERE letter=@0", r => r.GetString(0), id);
            if (folders.SetEquals(old))
                return;
            Run("DELETE FROM labels WHERE letter=@0", id);
            foreach (var folder in folders)
                Run("INSERT INTO labels VALUES(@0,@1)", id, folder);
            changed = true;
        });
        return changed;
    }
    void Enqueue(long letter, string account, Change change, string val, string source = "")
    {
        if (letter != 0 && change == Change.Move)
            source = Value<string>("SELECT source FROM pending WHERE letter=@0 AND kind=@1", letter, (int)change) ?? source;
        if (letter != 0)
            Run("DELETE FROM pending WHERE letter=@0 AND kind=@1", letter, (int)change);
        Run("INSERT INTO pending(letter,account,kind,val,source) VALUES(@0,@1,@2,@3,@4)", letter, account, (int)change, val, source);
    }
    public void Modify(long id, Change change, string val, bool queue = true, string? source = null)
    {
        Atomic(() =>
        {
            var m = LetterById(id);
            if (m == null)
                return;
            string from = m.Folder;
            if (change == Change.Move && source != null && source != from &&
                Value<long>("SELECT 1 FROM labels WHERE letter=@0 AND folder=@1", id, source) == 1)
                from = source;
            if (change == Change.Move && (from == val || Folders.Virtual(val)))
                return;
            if (change == Change.Move && m.Folder is Folders.Outbox or Folders.Drafts && val != Folders.Trash)
                throw new UserProblem(L("Edit or cancel this message first.", "حرر هذه الرسالة أو ألغها أولاً."));
            if (change == Change.Move && m.Delivery == Delivery.Submitting)
                throw new UserProblem(L("This message is being sent.", "جارٍ إرسال هذه الرسالة."));
            switch (change)
            {
                case Change.Read:
                    Run("UPDATE letters SET seen=@0 WHERE id=@1", val == "1", id);
                    break;
                case Change.Flag:
                    Run("UPDATE letters SET flag=@0,reminder=CASE WHEN @0=0 THEN 0 ELSE reminder END WHERE id=@1", val == "1", id);
                    break;
                case Change.Move:
                    Run("UPDATE letters SET folder=@0,snooze=0,delivery=0,due=0,reminder=CASE WHEN @0='Deleted Items' THEN 0 ELSE reminder END WHERE id=@1", val, id);
                    break;
                default:
                    throw new ArgumentException();
            }
            if (change == Change.Move)
                Run("DELETE FROM labels WHERE letter=@0 AND folder=@1", id, from);
            if (queue && m.Account != Ids.Local && Get<Account>("account", m.Account) is Account { Provider: not Provider.Pop } a &&
                (m.Remote.Length > 0 || a.Provider == Provider.Imap && m.RemoteFolder != ""))
                Enqueue(m.Id, m.Account, change, val, from);
        });
    }
    public List<Pending> PendingFor(string id) => Query("SELECT id,letter,account,kind,val,source FROM pending WHERE account=@0 ORDER BY id", r => new Pending(r.GetInt64(0), r.GetInt64(1), r.GetString(2), (Change)r.GetInt32(3), r.GetString(4), r.GetString(5)), id);
    public bool HasPending(Pending p) => Value<long>("SELECT 1 FROM pending WHERE id=@0 AND account=@1", p.Id, p.Account) == 1;
    public void StopRetrying(string account, IReadOnlyList<Pending> expected)
    {
        Atomic(() =>
        {
            if (!PendingFor(account).SequenceEqual(expected))
                throw new UserProblem(L("Changes have moved on. Reopen Activity to review them.", "تغيّرت القائمة. أعد فتح النشاط لمراجعتها."));
            Run("DELETE FROM pending WHERE account=@0", account);
            // Revisit the provider inventory even if it has not produced a new delta.
            Run("DELETE FROM kv WHERE kind='cursor' AND id GLOB @0", account + ":*");
            Run("INSERT OR IGNORE INTO rescanning SELECT id FROM letters WHERE account=@0 AND remote<>''", account);
            Run("DELETE FROM folders WHERE account=@0 AND remote='' AND local=0 AND NOT EXISTS(SELECT 1 FROM letters WHERE account=@0 AND folder=folders.name)", account);
        });
    }
    public bool PendingFor(long letter) => Value<long>("SELECT 1 FROM pending WHERE letter=@0 LIMIT 1", letter) == 1;
    public void Complete(Pending p, string? newRemote = null, string? rf = null)
    {
        Atomic(() =>
        {
            if (newRemote != null)
                Run("UPDATE letters SET remote=@0,rf=COALESCE(@1,rf) WHERE id=@2", newRemote, rf, p.Letter);
            Run("DELETE FROM pending WHERE id=@0", p.Id);
        });
    }
    public void RemoteState(long id, bool read, bool flag, string? folder = null)
    {
        Run("UPDATE letters SET seen=@0,flag=@1,folder=COALESCE(@2,folder) WHERE id=@3 AND NOT EXISTS(SELECT 1 FROM pending WHERE letter=@3)", read, flag, folder, id);
    }
    public int RemoteGone(string account, string rf, string remote, string? folder = null)
    {
        return Run("DELETE FROM letters WHERE account=@0 AND rf=@1 AND remote=@2 AND remote<>'' AND (@3 IS NULL OR folder=@3) AND NOT EXISTS(SELECT 1 FROM pending WHERE letter=letters.id)", account, rf, remote, folder);
    }
    public bool Claim(long id, string account) => Run("UPDATE letters SET delivery=2,error='' WHERE id=@0 AND account=@1 AND folder='Outbox' AND delivery=1 AND due<=@2", id, account, Now) == 1;
    public bool CancelSend(long id) => Run("UPDATE letters SET folder='Drafts',delivery=0,due=0,error='' WHERE id=@0 AND folder='Outbox' AND delivery IN (1,3)", id) == 1;
    public void SendProblem(long id, string message, bool review) => Run("UPDATE letters SET delivery=@0,error=@1,due=@2 WHERE id=@3 AND folder='Outbox' AND delivery=2", review ? 3 : 1, message, Now + 90, id);
    public List<Letter> Due(string account) => Query($"SELECT {Columns} FROM letters WHERE account=@0 AND delivery=1 AND due<=@1 ORDER BY due LIMIT 20", Map, account, Now);
    public bool HasDue() => Value<long>("SELECT 1 FROM letters WHERE delivery=1 AND due<=@0 LIMIT 1", Now) == 1;
    public void Sent(long id, byte[] copy, string remote = "", string rf = "")
    {
        Atomic(() =>
        {
            Run("UPDATE letters SET folder='Sent Items',remote=@0,rf=@1,delivery=0,due=0,error='',stamp=@2,seen=1 WHERE id=@3 AND delivery=2", remote, rf, Now, id);
            Run("UPDATE bodies SET raw=@0,compose=NULL,raw_bytes=0 WHERE id=@1", copy, id);
        });
    }
    public List<Letter> Wake(long unix)
    {
        List<Letter> due = [];
        Atomic(() =>
        {
            due = Query($"SELECT {Columns} FROM letters WHERE (snooze>0 AND snooze<=@0) OR (reminder>0 AND reminder<=@0)", Map, unix);
            if (due.Count > 0)
                Run("UPDATE letters SET snooze=0 WHERE snooze>0 AND snooze<=@0; UPDATE letters SET reminder=0 WHERE reminder>0 AND reminder<=@0", unix);
        });
        return due;
    }
}
