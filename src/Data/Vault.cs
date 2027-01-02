using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace LockedIn;

// One serialized, non-pooled connection. No other copy of the message index lives outside
// the encrypted pager. Network and MIME work must never run under the database lock.
public sealed partial class Vault : IDisposable
{
    readonly object gate = new();
    readonly SqliteConnection db;
    SqliteTransaction? tx;
    public string DirectoryPath
    {
        get;
    }
    public string FilePath => IOPath.Combine(DirectoryPath, "mail.db");
    public string Engine
    {
        get;
    }
    public bool Disposed
    {
        get; private set;
    }
    static readonly byte[] Purpose = "LockedIn/profile/v1"u8.ToArray();
    static byte[] Protect(byte[] input) => ProtectedData.Protect(input, Purpose, DataProtectionScope.CurrentUser);
    static byte[] Unprotect(byte[] input) => ProtectedData.Unprotect(input, Purpose, DataProtectionScope.CurrentUser);
    internal void RequireLocalGoogleStorage()
    {
        FileSafety.RequireLocal(FilePath);
        FileSafety.RequireLocal(IOPath.Combine(DirectoryPath, "profile.key"));
        if (new DriveInfo(IOPath.GetPathRoot(FilePath)!).DriveType != DriveType.Fixed)
            throw new UserProblem(L("Keep the Google connection on this PC’s fixed drive.",
                "احتفظ باتصال Google على القرص الثابت لهذا الجهاز."));
    }
    public Vault(string directory, bool setupOnly = false)
    {
        DirectoryPath = IOPath.GetFullPath(directory);
        Directory.CreateDirectory(DirectoryPath);
        if (setupOnly)
            RequireLocalGoogleStorage();
        var keyFile = IOPath.Combine(DirectoryPath, "profile.key");
        if (!File.Exists(keyFile))
        {
            if (File.Exists(FilePath))
                throw new UserProblem(L("The profile key is missing. Restore the original key and database together.", "مفتاح الملف الشخصي مفقود. استعد المفتاح وقاعدة البيانات معًا."));
            var random = RandomNumberGenerator.GetBytes(32);
            try
            {
                using var f = new FileStream(keyFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                f.Write(Protect(random));
                f.Flush(true);
            }
            finally { CryptographicOperations.ZeroMemory(random); }
        }
        byte[] key = Unprotect(File.ReadAllBytes(keyFile));
        try
        {
            if (key.Length != 32)
                throw new CryptographicException();
            db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = FilePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
                Password = Convert.ToHexString(key),
                ForeignKeys = true
            }.ToString());
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        try
        {
            db.Open();
            Engine = Value<string>("SELECT 'SQLite '||sqlite_version()||' / SQLite3MC '||sqlite3mc_version()") ?? throw new CryptographicException();
            var cipher = Value<string>("PRAGMA cipher");
            if (!string.Equals(cipher, "chacha20", StringComparison.OrdinalIgnoreCase))
                throw new CryptographicException("Unexpected encryption provider");
            Run("PRAGMA temp_store=MEMORY; PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; PRAGMA secure_delete=ON; PRAGMA cache_size=-8192; PRAGMA busy_timeout=5000;");
            long schema = Value<long>("PRAGMA user_version");
            if (schema > 3)
                throw new UserProblem(L("This profile requires a newer version of LockedIn.", "يتطلب هذا الملف إصدارًا أحدث."));
            // Never re-run DDL or rewrite the schema version during an ordinary
            // launch. Existing MIME is already valid with the zero default.
            if (schema < 3)
                Atomic(() =>
                {
                    Run(Schema);
                    if (Value<long>("SELECT COUNT(*) FROM pragma_table_info('pending') WHERE name='source'") == 0)
                        Run("ALTER TABLE pending ADD COLUMN source TEXT NOT NULL DEFAULT ''");
                    if (Value<long>("SELECT COUNT(*) FROM pragma_table_info('bodies') WHERE name='raw_bytes'") == 0)
                        Run("ALTER TABLE bodies ADD COLUMN raw_bytes INTEGER NOT NULL DEFAULT 0");
                    Run("PRAGMA user_version=3");
                });
            if (!setupOnly)
                Run("UPDATE letters SET delivery=3,error=@0 WHERE delivery=2", L("Delivery interrupted. Check Sent Items before retrying.", "توقف الإرسال. راجع العناصر المرسلة قبل المحاولة مجددًا."));
        }
        catch { db.Dispose(); throw; }
    }
    const string Schema = """
        CREATE TABLE IF NOT EXISTS kv(
            kind TEXT NOT NULL, id TEXT NOT NULL, data BLOB NOT NULL, PRIMARY KEY(kind,id)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS folders(
            account TEXT NOT NULL,name TEXT NOT NULL COLLATE NOCASE,remote TEXT NOT NULL,
            local INTEGER NOT NULL,PRIMARY KEY(account,name)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS letters(
            id INTEGER PRIMARY KEY AUTOINCREMENT,account TEXT NOT NULL,folder TEXT NOT NULL,
            remote TEXT NOT NULL DEFAULT '',rf TEXT NOT NULL DEFAULT '',mid TEXT NOT NULL,thread TEXT NOT NULL,
            sender TEXT NOT NULL,addr TEXT NOT NULL,recipients TEXT NOT NULL,subject TEXT NOT NULL,
            preview TEXT NOT NULL,stamp INTEGER NOT NULL,seen INTEGER NOT NULL,flag INTEGER NOT NULL,
            pin INTEGER NOT NULL,other INTEGER NOT NULL,files INTEGER NOT NULL,category TEXT NOT NULL,
            snooze INTEGER NOT NULL,reminder INTEGER NOT NULL,delivery INTEGER NOT NULL,
            due INTEGER NOT NULL,error TEXT NOT NULL);
        CREATE UNIQUE INDEX IF NOT EXISTS ux_remote ON letters(account,rf,remote) WHERE remote<>'';
        CREATE INDEX IF NOT EXISTS ix_inbox_page ON letters(folder,other,pin DESC,stamp DESC,id DESC) WHERE snooze=0;
        CREATE INDEX IF NOT EXISTS ix_account_page ON letters(account,folder,pin DESC,stamp DESC,id DESC) WHERE snooze=0;
        CREATE INDEX IF NOT EXISTS ix_all_page ON letters(folder,pin DESC,stamp DESC,id DESC) WHERE snooze=0;
        CREATE INDEX IF NOT EXISTS ix_unread ON letters(account,folder) WHERE snooze=0 AND (seen=0 OR folder IN ('Drafts','Outbox'));
        CREATE INDEX IF NOT EXISTS ix_flag ON letters(account) WHERE flag=1 AND folder NOT IN ('Deleted Items','Junk Email');
        CREATE INDEX IF NOT EXISTS ix_message ON letters(account,mid);
        CREATE INDEX IF NOT EXISTS ix_sender_history ON letters(account,addr COLLATE NOCASE,stamp DESC,id DESC);
        CREATE INDEX IF NOT EXISTS ix_conversations ON letters(account,thread,folder,pin DESC,stamp DESC,id DESC,other,snooze);
        CREATE INDEX IF NOT EXISTS ix_delivery ON letters(delivery,due);
        CREATE INDEX IF NOT EXISTS ix_reminder ON letters(reminder) WHERE reminder>0;
        CREATE INDEX IF NOT EXISTS ix_snooze ON letters(snooze) WHERE snooze>0;
        CREATE TABLE IF NOT EXISTS bodies(
            id INTEGER PRIMARY KEY REFERENCES letters(id) ON DELETE CASCADE,raw BLOB,compose BLOB,
            raw_bytes INTEGER NOT NULL DEFAULT 0);
        CREATE VIRTUAL TABLE IF NOT EXISTS search USING fts5(sender,recipients,subject,body,tokenize='unicode61 remove_diacritics 2',prefix='2 3');
        CREATE TRIGGER IF NOT EXISTS del_search AFTER DELETE ON letters BEGIN
            DELETE FROM search WHERE rowid=old.id;
        END;
        CREATE TABLE IF NOT EXISTS pending(
            id INTEGER PRIMARY KEY AUTOINCREMENT,letter INTEGER NOT NULL,account TEXT NOT NULL,kind INTEGER NOT NULL,val TEXT NOT NULL,source TEXT NOT NULL DEFAULT '');
        CREATE INDEX IF NOT EXISTS ix_pending ON pending(account,letter);
        CREATE TABLE IF NOT EXISTS popseen(account TEXT NOT NULL,uid TEXT NOT NULL,PRIMARY KEY(account,uid)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS labels(
            letter INTEGER NOT NULL REFERENCES letters(id) ON DELETE CASCADE,folder TEXT NOT NULL,
            PRIMARY KEY(letter,folder)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_labels ON labels(folder,letter);
        CREATE TABLE IF NOT EXISTS rescanning(
            letter INTEGER PRIMARY KEY REFERENCES letters(id) ON DELETE CASCADE);
        """;

    SqliteCommand Cmd(string sql, params object?[] args)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        for (int i = 0; i < args.Length; i++)
            cmd.Parameters.AddWithValue("@" + i, args[i] ?? DBNull.Value);
        return cmd;
    }
    internal int Run(string sql, params object?[] args)
    {
        lock (gate)
        {
            using var cmd = Cmd(sql, args);
            return cmd.ExecuteNonQuery();
        }
    }
    internal T? Value<T>(string sql, params object?[] args)
    {
        lock (gate)
        {
            using var cmd = Cmd(sql, args);
            var v = cmd.ExecuteScalar();
            return v is null or DBNull ? default : (T)v;
        }
    }
    internal List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object?[] args)
    {
        lock (gate)
        {
            using var cmd = Cmd(sql, args);
            using var r = cmd.ExecuteReader();
            var list = new List<T>();
            while (r.Read())
                list.Add(map(r));
            return list;
        }
    }
    public void Atomic(Action work)
    {
        lock (gate)
        {
            if (tx != null)
            {
                work();
                return;
            }
            using var current = db.BeginTransaction();
            tx = current;
            try
            {
                work();
                current.Commit();
            }
            finally { tx = null; }
        }
    }
    internal void ReleaseIdleCache()
    {
        lock (gate)
        {
            if (!Disposed) Run("PRAGMA shrink_memory");
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (Disposed)
                return;
            Disposed = true;
            db.Dispose();
        }
    }
    internal void PutBytes(string kind, string id, byte[] bytes) =>
        Run("INSERT INTO kv(kind,id,data) VALUES(@0,@1,@2) ON CONFLICT(kind,id) DO UPDATE SET data=excluded.data", kind, id, bytes);
    public void Put<T>(string kind, string id, T data) => PutBytes(kind, id, JsonSerializer.SerializeToUtf8Bytes(data));
    public T? Get<T>(string kind, string id)
    {
        var b = Value<byte[]>("SELECT data FROM kv WHERE kind=@0 AND id=@1", kind, id);
        return b == null ? default : JsonSerializer.Deserialize<T>(b);
    }
    public List<T> All<T>(string kind) => Query("SELECT data FROM kv WHERE kind=@0", r => JsonSerializer.Deserialize<T>((byte[])r[0])!, kind);
    internal Person? ContactFor(string address)
    {
        // A card needs just one local contact. Don't hydrate the entire
        // address book (including notes and distribution lists) on a click.
        var match = Value<byte[]>("""
            SELECT data FROM kv WHERE kind='person'
            AND json_extract(CAST(data AS TEXT),'$.Email') = @0 COLLATE NOCASE
            AND coalesce(json_array_length(CAST(data AS TEXT),'$.Members'),0)=0
            ORDER BY id LIMIT 1
            """, address);
        return match == null ? null : JsonSerializer.Deserialize<Person>(match);
    }
    public void Remove(string kind, string id) => Run("DELETE FROM kv WHERE kind=@0 AND id=@1", kind, id);
    public Preferences LoadPreferences()
    {
        var prefs = Get<Preferences>("profile", "ui") ?? new();
        prefs.UpdateFolder ??= "";
        if (!prefs.ReadDelayConfigured && prefs.ReadDelay == 2) prefs.ReadDelay = 0;
        // Earlier versions had only a local folder switch. Preserve configured
        // folders and every explicit choice made since online checks shipped.
        if (!prefs.UpdatePolicySet && string.IsNullOrEmpty(prefs.UpdateFolder))
            prefs.CheckUpdates = DesktopIntegration.PublicBuild;
        return prefs;
    }
    public void Save(Preferences p)
    {
        p.ReadDelayConfigured = true;
        p.UpdatePolicySet = true;
        Put("profile", "ui", p);
    }
    public List<Account> Accounts() => All<Account>("account").OrderBy(a => a.Address, StringComparer.OrdinalIgnoreCase).ToList();
    public bool HasAccount(string id) => Value<long>("SELECT 1 FROM kv WHERE kind='account' AND id=@0", id) == 1;
    public void SaveAccount(Account a, Credentials credentials)
    {
        Atomic(() => { Put("account", a.Id, a); SaveSecrets(a.Id, credentials); });
    }
    public void SaveSecrets(string id, Credentials data) => SaveProtected("credential", id, data);
    internal void SaveProtected<T>(string kind, string id, T data)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
        try
        {
            PutBytes(kind, id, Protect(bytes));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public Credentials Secrets(string id) => ReadProtected<Credentials>("credential", id) ?? throw new CryptographicException();
    internal T? ReadProtected<T>(string kind, string id) where T : class
    {
        var b = Value<byte[]>("SELECT data FROM kv WHERE kind=@0 AND id=@1", kind, id);
        if (b == null)
            return null;
        var plain = Unprotect(b);
        try
        {
            return JsonSerializer.Deserialize<T>(plain) ?? throw new CryptographicException();
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    public void RemoveAccount(string id)
    {
        if (id is Ids.Local or Ids.All)
            throw new InvalidOperationException();
        Atomic(() =>
        {
            if (Value<long>("SELECT 1 FROM letters WHERE account=@0 AND folder=@1 LIMIT 1", id, Folders.Outbox) == 1)
                throw new UserProblem(L("Move queued messages to Drafts before removing this account.", "انقل البريد في قائمة الانتظار إلى المسودات قبل إزالة الحساب."));
            Run("DELETE FROM pending WHERE account=@0; DELETE FROM folders WHERE account=@0; DELETE FROM popseen WHERE account=@0", id);
            Run("DELETE FROM letters WHERE account=@0 AND remote<>''", id);
            Run("UPDATE letters SET account='local' WHERE account=@0", id);
            foreach (var kind in new[] { "account", "credential", "status", "lastsync" })
                Remove(kind, id);
            Run("DELETE FROM kv WHERE kind='cursor' AND id GLOB @0", id + ":*");
            foreach (var e in All<AgendaItem>("event").Where(e => e.Account == id))
                Remove("event", e.Id);
        });
    }
    public void BackupPreferences(string path, Preferences p)
    {
        var data = Protect(JsonSerializer.SerializeToUtf8Bytes(new Backup(1, p)));
        File.WriteAllBytes(FileSafety.RequireLocal(path), data);
    }
    public Preferences ReadBackup(string path)
    {
        path = FileSafety.RequireLocal(path);
        if (new FileInfo(path).Length > 8 * 1024 * 1024)
            throw new FormatException();
        var data = JsonSerializer.Deserialize<Backup>(Unprotect(File.ReadAllBytes(path)));
        if (data is not { Version: 1, Settings: not null })
            throw new FormatException();
        return data.Settings;
    }
    sealed record Backup(int Version, Preferences Settings);
    public List<FolderInfo> FolderList(string id) => Query("SELECT account,name,remote,local FROM folders WHERE account=@0 ORDER BY name COLLATE NOCASE", r => new FolderInfo(r.GetString(0), r.GetString(1), r.GetString(2), r.GetBoolean(3)), id);
    public void SaveFolder(FolderInfo f) => Run("INSERT INTO folders VALUES(@0,@1,@2,@3) ON CONFLICT(account,name) DO UPDATE SET remote=excluded.remote,local=excluded.local", f.Account, f.Name, f.Remote, f.LocalOnly);
    public void CreateFolder(string id, string name, bool local)
    {
        Atomic(() =>
        {
            if (FolderList(id).Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new UserProblem(L("This folder already exists.", "هذا المجلد موجود بالفعل."));
            SaveFolder(new(id, name, "", local));
            if (!local)
                Enqueue(0, id, Change.CreateFolder, name);
        });
    }
    public string Cursor(string id, string key) => Get<string>("cursor", id + ":" + key) ?? "";
    public void Cursor(string id, string key, string value) => Put("cursor", id + ":" + key, value);
    public void RememberPop(string id, string uid) => Run("INSERT OR IGNORE INTO popseen VALUES(@0,@1)", id, uid);
    public bool SeenPop(string id, string uid) => Value<long>("SELECT 1 FROM popseen WHERE account=@0 AND uid=@1", id, uid) == 1;
    public long ClearCache()
    {
        long count = 0;
        Atomic(() =>
        {
            if (Value<long>("SELECT COUNT(*) FROM pending") > 0)
                throw new UserProblem(L("Sync pending changes before clearing the cache.", "قم بمزامنة التغييرات المعلقة قبل مسح ذاكرة التخزين المؤقت."));
            foreach (var a in Accounts().Where(a => a.Provider != Provider.Pop))
            {
                count += Run("DELETE FROM letters WHERE account=@0 AND remote<>'' AND folder NOT IN ('Outbox','Drafts')", a.Id);
                Run("DELETE FROM kv WHERE kind='cursor' AND id GLOB @0", a.Id + ":*");
            }
        });
        Run("VACUUM");
        return count;
    }
}
