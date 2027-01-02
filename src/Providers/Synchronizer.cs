using System.Net.NetworkInformation;
using System.Collections.Concurrent;

namespace LockedIn;

public record SyncResult(string Account, int Modified, int NewMail, bool More, string[] Problems, long Completed);

public sealed class Synchronizer(Vault db)
{
    readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new();
    readonly ConcurrentDictionary<string, long> nextAttempt = new();
    public Sessions Sessions { get; } = new(db);
    internal Synchronizer(Vault db, HttpClient transport) : this(db) => Sessions = new(db, transport);
    public bool Running => locks.Values.Any(x => x.CurrentCount == 0);
    public bool Busy(string id) => locks.TryGetValue(id, out var s) && s.CurrentCount == 0;
    public bool Eligible(string id) => !Sessions.NeedsSignIn(id) && (!nextAttempt.TryGetValue(id, out long time) || time < Now);
    internal void Connected(OAuth.Verified result)
    {
        Sessions.Remember(result);
        nextAttempt.TryRemove(result.Session.Account.Id, out _);
    }
    public async Task<SyncResult?> Run(Account account, Preferences prefs, bool pull, bool manual, CancellationToken ct,
        Action? onMail = null, string? olderFolder = null, long before = 0)
    {
        if (prefs.Offline || !account.Enabled || !manual && !Eligible(account.Id))
            return null;
        var gate = locks.GetOrAdd(account.Id, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, ct))
            return null;
        try
        {
            if (!db.HasAccount(account.Id))
                return null;
            bool browsing = olderFolder != null;
            if (browsing && !MailCache.CanExtend(db, account, olderFolder!)) return null;
            var batch = new SyncBatch(db, account, prefs)
            {
                OnMail = browsing ? null : onMail, OlderFolder = olderFolder, OlderBefore = before
            };
            bool first = db.Get<long>("lastsync", account.Id) == 0;
            bool succeeded = false;
            try
            {
                var api = account.OAuth ? await Sessions.Get(account, ct) : null;
                await using IMailTransport provider = account.Provider switch
                {
                    Provider.Microsoft => new GraphMail(batch, api!),
                    Provider.Google => new GoogleMail(batch, api!),
                    _ => new ProtocolMail(batch, db.Secrets(account.Id))
                };
                if (browsing)
                    await provider.Pull(ct);
                else
                {
                    await MailSync.Deliver(batch, provider, ct);
                    if (db.PendingFor(account.Id).Count > 0)
                        await MailSync.Flush(batch, provider, ct);
                }
                if (pull && !browsing)
                {
                    await provider.Pull(ct);
                    if (db.PendingFor(account.Id).Count > 0 && batch.Issues.Count == 0)
                        await MailSync.Flush(batch, provider, ct);
                    if (account.SyncCalendar && api != null && prefs.RemoteCalendar)
                    {
                        try
                        {
                            await CalendarSync.Pull(db, api, ct, manual);
                        }
                        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { batch.Problem(ex); }
                    }
                    db.Put("lastsync", account.Id, Now);
                }
                if (batch.Issues.Count > 0) nextAttempt[account.Id] = Now + 60;
                else nextAttempt.TryRemove(account.Id, out _);
                succeeded = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                nextAttempt[account.Id] = Now + (ex is ProviderFailure p ? Math.Clamp(p.WaitSeconds, 60, 86400) : 60);
                batch.Problem(ex);
            }
            var result = new SyncResult(account.Id, batch.Changes, first ? 0 : batch.Added.Count(m => m.Date.ToUnixTimeSeconds() >= Now - 3600),
                succeeded && batch.More, batch.Issues.Distinct().ToArray(), Now);
            if (!browsing && !ct.IsCancellationRequested && !db.Disposed)
                db.Put("status", account.Id, result);
            return result;
        }
        finally { gate.Release(); }
    }
}

