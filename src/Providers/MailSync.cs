using MimeKit;

namespace LockedIn;

public sealed class SyncBatch(Vault vault, Account account, Preferences preferences)
{
    public Vault Db { get; } = vault;
    public Account Account { get; } = account;
    public Preferences Settings { get; } = preferences;
    internal long RecentSince { get; } = MailCache.Since(DateTimeOffset.UtcNow);
    internal string? OlderFolder { get; init; }
    internal long OlderBefore { get; init; }
    internal OlderMailPage OlderPage => MailCache.Page(Db, Account.Id, OlderFolder!,
        Math.Max(RecentSince, Math.Min(Now + 1, OlderBefore)));
    internal void OlderCursor(OlderMailPage page) => MailCache.Save(Db, Account.Id, OlderFolder!, page);
    internal Action? OnMail { get; init; }
    long nextReport;
    public int Limit => Math.Clamp(Settings.BatchSize, 10, 250);
    public List<Letter> Added { get; } = [];
    public int Changes
    {
        get; set;
    }
    public bool More
    {
        get; set;
    }
    public List<string> Issues { get; } = [];
    long nextCheck = Now + 2;
    internal async Task CheckOutbox(IMailTransport transport, CancellationToken token)
    {
        // A multi-minute first download must not block a queued or scheduled send.
        token.ThrowIfCancellationRequested();
        if (OlderFolder != null || Now < nextCheck)
            return;
        nextCheck = Now + 2;
        if (Db.HasDue() && Db.Due(Account.Id).Count != 0)
            await MailSync.Deliver(this, transport, token).ConfigureAwait(false);
    }
    public void Problem(Exception ex)
    {
        if (Issues.Count < 6)
            Issues.Add(Problems.Describe(ex));
    }
    public static bool Match(IEnumerable<string> list, string address) => list.Any(s =>
        s.Equals(address, StringComparison.OrdinalIgnoreCase) || s.StartsWith('@') && address.EndsWith(s, StringComparison.OrdinalIgnoreCase));
    public static void SortNew(Preferences p, Letter m, bool newsletter, bool? providerOther = null)
    {
        if (m.Folder != Folders.Inbox)
            return;
        bool safe = Match(p.Safe, m.Address);
        if (!safe && Match(p.Block, m.Address))
        {
            m.Folder = Folders.Junk;
            return;
        }
        m.Other = Match(p.OtherSenders, m.Address) ||
            !Match(p.FocusedSenders, m.Address) && !safe && (providerOther ?? newsletter);
        foreach (var rule in p.Rules)
        {
            if (!rule.Enabled || (rule.Account != Ids.All && rule.Account != m.Account))
                continue;
            if (rule.Sender.Length > 0 && !Match([rule.Sender], m.Address))
                continue;
            if (!m.Subject.Contains(rule.Subject, StringComparison.OrdinalIgnoreCase))
                continue;
            if (rule.Folder.Length > 0)
                m.Folder = rule.Folder;
            if (rule.Category.Length > 0)
                m.Category = rule.Category;
            if (rule.Flag)
                m.Flag = true;
            if (rule.Read)
                m.Read = true;
            break;
        }
    }
    public bool Known(string folder, string rf, string remote, bool read, bool flag, Letter? cached = null)
    {
        var m = cached ?? Db.Existing(Account.Id, rf, remote);
        if (m == null)
            return false;
        if (m.Read != read || m.Flag != flag || m.Folder != folder)
        {
            Db.RemoteState(m.Id, read, flag, folder);
            Changes++;
        }
        return true;
    }
    public void Receive(byte[] raw, string folder, string rf, string remote, bool read, bool flag, bool? other = null,
        string? thread = null, DateTimeOffset? received = null)
    {
        var parsed = MailCodec.Parse(raw, false);
        var incoming = parsed.Summary with
        {
            Account = Account.Id,
            Folder = folder,
            RemoteFolder = rf,
            Remote = remote,
            // Keep sorting and pagination on the same clock as the provider.
            // The original Date header remains untouched in the saved message.
            Date = received is { Year: >= 1900 and <= 9998 } time ? time : parsed.Summary.Date,
            Read = read,
            Flag = flag
        };
        if (!string.IsNullOrEmpty(thread))
            incoming.Thread = thread;
        var body = Vault.CachedMime.Pack(raw);
        Db.Atomic(() =>
        {
            if (!Db.HasAccount(Account.Id))
                throw new OperationCanceledException();
            if (Known(folder, rf, remote, read, flag))
                return;
            if (Account.Provider == Provider.Imap && rf.Length > 0)
            {
                // MOVE without UIDPLUS returns no destination key. Match the exact bytes
                // and destination before adopting a new UID. A Message-Id alone is forgeable.
                var candidates = Db.Query("SELECT id FROM letters WHERE account=@0 AND remote='' AND rf=@1 AND mid=@2 LIMIT 8",
                    row => row.GetInt64(0), Account.Id, rf, incoming.MessageId);
                foreach (long match in candidates)
                {
                    if (!raw.AsSpan().SequenceEqual(Db.Raw(match)))
                        continue;
                    Db.Run("UPDATE letters SET remote=@0 WHERE id=@1", remote, match);
                    Db.RemoteState(match, read, flag, folder);
                    Changes++;
                    return;
                }
            }
            if (folder == Folders.Sent && incoming.MessageId.Length > 0 && Db.ByMessageId(Account.Id, incoming.MessageId, folder) is { Remote.Length: 0 } existing)
            {
                Db.Run("UPDATE letters SET remote=@0,rf=@1,thread=@2 WHERE id=@3", remote, rf, incoming.Thread, existing.Id);
                Changes++;
                return;
            }
            var sorted = incoming with
            {
            };
            // Browsing the archive must not run first-delivery rules on
            // historical mail or queue changes to the provider.
            if (OlderFolder == null)
                SortNew(Settings, sorted, parsed.Newsletter, other);
            else if (folder == Folders.Inbox)
                sorted.Other = Match(Settings.OtherSenders, sorted.Address) ||
                    !Match(Settings.FocusedSenders, sorted.Address) && !Match(Settings.Safe, sorted.Address) &&
                    (other ?? parsed.Newsletter);
            // Never allow a rule to target a virtual or transactional folder.
            if (!Folders.Destinations.Contains(sorted.Folder) && sorted.Folder != folder && !Db.FolderList(Account.Id).Any(f => f.Name == sorted.Folder))
                sorted.Folder = folder;
            incoming.Other = sorted.Other;
            incoming.Category = sorted.Category;
            Db.StoreCached(incoming, parsed.Body.Text, body);
            if (sorted.Folder != folder)
                Db.Modify(incoming.Id, Change.Move, sorted.Folder);
            if (sorted.Read != read)
                Db.Modify(incoming.Id, Change.Read, sorted.Read ? "1" : "0");
            if (sorted.Flag != flag)
                Db.Modify(incoming.Id, Change.Flag, sorted.Flag ? "1" : "0");
            if (OlderFolder == null && sorted.Folder == Folders.Inbox && !sorted.Read)
                Added.Add(incoming);
            Changes++;
        });
        // Deliver the first visible row promptly and coalesce subsequent redraws.
        if (OnMail != null && Environment.TickCount64 >= nextReport)
        {
            nextReport = Environment.TickCount64 + 1000;
            OnMail();
        }
    }
}

public interface IMailTransport : IAsyncDisposable
{
    Task Pull(CancellationToken ct);
    Task Apply(Pending operation, Letter? m, CancellationToken ct);
    Task<Submission> Submit(MimeMessage message, Composition draft, byte[] mimeBytes, Action submitting, CancellationToken ct);
}
public sealed record Submission(string Remote = "", string Folder = "", string Warning = "");

public static class MailSync
{
    public static async Task Flush(SyncBatch batch, IMailTransport provider, CancellationToken ct)
    {
        var db = batch.Db;
        HashSet<long> held = [];
        List<string> unavailable = [];
        int failures = 0;
        foreach (var p in db.PendingFor(batch.Account.Id))
        {
            ct.ThrowIfCancellationRequested();
            if (held.Contains(p.Letter) || !db.HasPending(p))
                continue;
            if (p.Change is Change.CreateFolder or Change.Move &&
                unavailable.Any(parent => p.Value == parent || p.Value.StartsWith(parent + "/", StringComparison.Ordinal)))
            {
                if (p.Letter != 0)
                    held.Add(p.Letter);
                continue;
            }
            try
            {
                // Discovery may confirm an earlier create whose reply was lost.
                if (p.Change == Change.CreateFolder && db.FolderList(p.Account).Any(f => f.Name == p.Value && f.Remote.Length != 0))
                {
                    db.Complete(p);
                    batch.Changes++;
                    continue;
                }
                var m = p.Letter == 0 ? null : db.LetterById(p.Letter);
                if (p.Letter > 0 && m == null)
                    db.Complete(p);
                else
                    await provider.Apply(p, m, ct).ConfigureAwait(false);
                batch.Changes++;
            }
            catch (Exception ex) when (ex is UserProblem or MailKit.CommandException or MailKit.FolderNotFoundException ||
                ex is ProviderFailure f && (int)f.Status is 400 or 403 or 404 or 409 or 410 or 412 or 422)
            {
                // Unrelated messages can still sync. A later operation on this item
                // may depend on a server ID returned by the failed request.
                batch.Problem(ex);
                if (p.Change == Change.CreateFolder)
                    unavailable.Add(p.Value);
                else
                    held.Add(p.Letter);
                if (++failures >= 12)
                    break;
            }
        }
    }
    public static async Task Deliver(SyncBatch batch, IMailTransport provider, CancellationToken ct)
    {
        var db = batch.Db;
        foreach (var m in db.Due(batch.Account.Id))
        {
            ct.ThrowIfCancellationRequested();
            // Reserve the current account's row before reading it. An Undo/edit/requeue
            // can reuse an id while another message is going over the network.
            if (!db.Claim(m.Id, batch.Account.Id))
                continue;
            bool submitted = false;
            try
            {
                var draft = db.Draft(m.Id) ?? throw new FormatException();
                using var message = MailCodec.Build(draft, batch.Account);
                var copy = MailCodec.Bytes(message);
                var result = await provider.Submit(message, draft, copy, () => submitted = true, ct).ConfigureAwait(false);
                db.Sent(m.Id, copy, result.Remote, result.Folder);
                if (result.Warning.Length > 0)
                    batch.Issues.Add(result.Warning);
                batch.Changes++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A broken connection after issuing DATA or POST is ambiguous. Avoid duplicates.
                bool review = submitted || ex is UserProblem or FormatException or JsonException or ArgumentException or MailKit.Security.AuthenticationException;
                db.SendProblem(m.Id, Problems.Describe(ex), review);
                if (ex is OperationCanceledException)
                    throw;
                batch.Problem(ex);
            }
        }
    }
}
