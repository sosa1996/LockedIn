using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using System.Security.Authentication;

namespace LockedIn;

public sealed partial class ProtocolMail
{
    internal static string UidKey(uint validity, uint id) => validity.ToString(CultureInfo.InvariantCulture) + ":" + id.ToString(CultureInfo.InvariantCulture);
    static string Map(IMailFolder folder)
    {
        var attr = folder.Attributes;
        if (attr.HasFlag(FolderAttributes.Inbox) || folder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase))
            return Folders.Inbox;
        if (attr.HasFlag(FolderAttributes.Sent))
            return Folders.Sent;
        if (attr.HasFlag(FolderAttributes.Drafts))
            return Folders.Drafts;
        if (attr.HasFlag(FolderAttributes.Trash))
            return Folders.Trash;
        if (attr.HasFlag(FolderAttributes.Junk))
            return Folders.Junk;
        if (attr.HasFlag(FolderAttributes.Archive))
            return Folders.Archive;
        var n = folder.FullName.Replace(folder.DirectorySeparator, '/');
        return n.ToLowerInvariant() switch
        {
            "sent" or "sent messages" or "sent items" or "inbox/sent" => Folders.Sent,
            "trash" or "deleted" or "deleted items" or "deleted messages" or "inbox/trash" => Folders.Trash,
            "junk" or "spam" or "bulk mail" or "junk email" or "inbox/junk" => Folders.Junk,
            "drafts" or "inbox/drafts" => Folders.Drafts,
            "archive" => Folders.Archive,
            _ => Folders.Virtual(n) || n == Folders.Outbox ? n + " (server)" : n
        };
    }
    async Task Connect(CancellationToken ct, bool saveFolders = true)
    {
        if (imap?.IsAuthenticated == true)
            return;
        imap?.Dispose();
        imap = Secure<ImapClient>();
        await imap.ConnectAsync(A.InHost, A.InPort, Tls(A.InStartTls), ct);
        if (!imap.IsSecure)
            throw new AuthenticationException();
        await imap.AuthenticateAsync(A.User, secrets.Password, ct);
        folders.Clear();
        folders[Folders.Inbox] = imap.Inbox;
        foreach (var ns in imap.PersonalNamespaces)
        {
            foreach (var f in await imap.GetFoldersAsync(ns, StatusItems.None, false, ct))
            {
                if ((f.Attributes & (FolderAttributes.NoSelect | FolderAttributes.NonExistent | FolderAttributes.All | FolderAttributes.Flagged | FolderAttributes.Important)) != 0)
                    continue;
                string name = Map(f);
                if (name == "" || name == Folders.Inbox)
                    continue;
                if (folders.ContainsKey(name))
                    name = f.FullName + " (server)";
                folders[name] = f;
            }
        }
        if (saveFolders && Db.HasAccount(A.Id))
            Db.Atomic(() =>
            {
                foreach (var (name, f) in folders)
                    Db.SaveFolder(new(A.Id, name, f.FullName));
            });
    }
    async Task<IMailFolder> Create(string name, CancellationToken ct)
    {
        if (folders.TryGetValue(name, out var f))
            return f;
        int idx = name.LastIndexOf('/');
        IMailFolder parent = idx >= 0 ? await Create(name[..idx], ct) : imap!.GetFolder(imap.PersonalNamespaces[0]);
        var created = await parent.CreateAsync(name[(idx + 1)..], true, ct) ?? throw new FolderNotFoundException(name);
        folders[name] = created;
        Db.SaveFolder(new(A.Id, name, created.FullName));
        return created;
    }
    public async Task Apply(Pending p, Letter? m, CancellationToken ct)
    {
        await Connect(ct);
        if (p.Change == Change.CreateFolder)
        {
            await Create(p.Value, ct);
            Db.Complete(p);
            return;
        }
        var f = folders.Values.FirstOrDefault(x => x.FullName.Equals(m!.RemoteFolder, StringComparison.Ordinal));
        if (f == null)
            throw new UserProblem(L("Source folder is no longer available.", "مجلد المصدر لم يعد متاحًا."));
        if (!f.IsOpen || f.Access != FolderAccess.ReadWrite)
            await f.OpenAsync(FolderAccess.ReadWrite, ct);
        var parts = m!.Remote.Split(':');
        if (parts.Length != 2 || !uint.TryParse(parts[0], out var validity) || f.UidValidity != validity || !uint.TryParse(parts[1], out var number))
            throw new UserProblem(L("The server changed folder identifiers. Changes were held to protect your mail.", "غيّر الخادم معرّفات المجلد. تم تعليق التغييرات لحماية بريدك."));
        var uid = new UniqueId(number);
        if (p.Change == Change.Move)
        {
            var to = await Create(p.Value, ct);
            if (to.FullName == f.FullName)
            {
                Db.Complete(p);
                return;
            }
            var moved = await f.MoveToAsync(uid, to, ct);
            if (moved.HasValue)
            {
                uint v = moved.Value.Validity;
                if (v == 0)
                    v = to.UidValidity;
                if (v == 0)
                {
                    await to.StatusAsync(StatusItems.UidValidity, ct);
                    v = to.UidValidity;
                }
                Db.Complete(p, UidKey(v, moved.Value.Id), to.FullName);
            }
            else
            {
                // UIDPLUS is optional. Keep the cached item until a matching destination copy arrives.
                Db.Complete(p, "", to.FullName);
                batch.Issues.Add(L("The IMAP server did not return the destination UID. A local copy was retained.", "لم يُرجع الخادم معرّف الوجهة. تم الاحتفاظ بنسخة محلية."));
            }
            return;
        }
        var flags = p.Change == Change.Read ? MessageFlags.Seen : MessageFlags.Flagged;
        await f.StoreAsync(uid, new StoreFlagsRequest(p.Value == "1" ? StoreAction.Add : StoreAction.Remove, flags) { Silent = true }, ct);
        Db.Complete(p);
    }
    async Task PullImap(CancellationToken ct)
    {
        await Connect(ct);
        int fetched = 0;
        foreach (var (name, f) in folders.OrderBy(x => x.Key == Folders.Inbox ? 0 : x.Key == Folders.Sent ? 1 : 2))
        {
            ct.ThrowIfCancellationRequested();
            if (batch.OlderFolder != null && name != batch.OlderFolder) continue;
            if (fetched >= batch.Limit)
            {
                batch.More = true;
                break;
            }
            if (!f.IsOpen)
                await f.OpenAsync(FolderAccess.ReadOnly, ct);
            string key = "imap:" + f.FullName + ":" + f.UidValidity + ":";
            MailCache.CheckUidValidity(Db, A.Id, name, f.UidValidity);
            if (f.Count == 0)
            {
                if (batch.OlderFolder != null)
                {
                    batch.OlderCursor(batch.OlderPage with { Done = true, UidValidity = f.UidValidity });
                    return;
                }
                batch.Changes += Db.Run("DELETE FROM letters WHERE account=@0 AND rf=@1 AND remote<>'' AND NOT EXISTS(SELECT 1 FROM pending WHERE letter=letters.id)", A.Id, f.FullName);
                continue;
            }
            const MessageSummaryItems items = MessageSummaryItems.UniqueId | MessageSummaryItems.Flags |
                MessageSummaryItems.Size | MessageSummaryItems.InternalDate;
            async Task Fetch(IEnumerable<IMessageSummary> set)
            {
                foreach (var s in set)
                {
                    await batch.CheckOutbox(this, ct);
                    if (!s.UniqueId.IsValid || s.Flags == null)
                        continue;
                    string remote = UidKey(f.UidValidity, s.UniqueId.Id);
                    if (s.Flags.Value.HasFlag(MessageFlags.Deleted))
                    {
                        batch.Changes += Db.RemoteGone(A.Id, f.FullName, remote);
                        continue;
                    }
                    bool seen = s.Flags.Value.HasFlag(MessageFlags.Seen), flag = s.Flags.Value.HasFlag(MessageFlags.Flagged);
                    if (batch.Known(name, f.FullName, remote, seen, flag))
                        continue;
                    if (batch.OlderFolder == null && s.InternalDate is { } date &&
                        date.ToUnixTimeSeconds() < batch.RecentSince) continue;
                    string skip = key + "skipped:" + remote;
                    if (Db.Cursor(A.Id, skip) == "1")
                        continue;
                    try
                    {
                        if (s.Size is > FileSafety.MaxMessage)
                            throw TooLarge();
                        using var stream = await f.GetStreamAsync(s.UniqueId, ct);
                        batch.Receive(await Limited(stream, ct), name, f.FullName, remote, seen, flag, received: s.InternalDate);
                        fetched++;
                    }
                    catch (Exception ex) when (ex is FormatException or UserProblem or MessageNotFoundException)
                    {
                        // A UID is immutable for a given UIDVALIDITY. Avoid fetching the
                        // same oversized or invalid message at every poll.
                        if (ex is not MessageNotFoundException)
                            Db.Cursor(A.Id, skip, "1");
                        batch.Problem(ex);
                    }
                }
            }

            if (batch.OlderFolder != null)
            {
                var page = batch.OlderPage;
                if (page.Done) return;
                // IMAP BEFORE has day precision. Overlap the boundary day and
                // rely on UIDVALIDITY and UID to avoid a duplicate body fetch.
                DateTime before = DateTimeOffset.FromUnixTimeSeconds(page.Before).UtcDateTime.Date.AddDays(1);
                SearchQuery range = SearchQuery.DeliveredBefore(before).And(SearchQuery.NotDeleted);
                if (page.Next.Split(':') is [var valid, var lastUid] &&
                    uint.TryParse(valid, out uint epoch) && epoch == f.UidValidity && uint.TryParse(lastUid, out uint stop) && stop > 1)
                    range = range.And(SearchQuery.Uids(new UniqueIdRange(new UniqueId(1), new UniqueId(stop - 1))));
                var found = await f.SearchAsync(range, ct);
                var pageIds = found.Where(uid => uid.IsValid).OrderByDescending(uid => uid.Id).Take(batch.Limit).ToList();
                if (pageIds.Count > 0)
                    await Fetch(await f.FetchAsync(pageIds, new FetchRequest(items), ct));
                ct.ThrowIfCancellationRequested();
                batch.OlderCursor(page with {
                    UidValidity = f.UidValidity,
                    Next = pageIds.Count == 0 ? "" : UidKey(f.UidValidity, pageIds[^1].Id),
                    Done = pageIds.Count == 0 || found.Count <= pageIds.Count || pageIds[^1].Id <= 1
                });
                return;
            }
            int amount = Math.Min(batch.Limit - fetched, f.Count);
            int head = Math.Max(0, f.Count - amount);
            var top = await f.FetchAsync(head, -1, new FetchRequest(items), ct);
            var summaries = top.Where(s => s.UniqueId.IsValid).OrderByDescending(s => s.UniqueId.Id).ToList();
            if (summaries.Count == 0)
                continue;
            uint max = summaries[0].UniqueId.Id;
            bool hasHigh = uint.TryParse(Db.Cursor(A.Id, key + "high"), out uint high);
            if (hasHigh && high + 1 < summaries[^1].UniqueId.Id)
            {
                var missed = await f.SearchAsync(SearchQuery.Uids(new UniqueIdRange(new UniqueId(high + 1), new UniqueId(summaries[^1].UniqueId.Id - 1))), ct);
                if (missed.Count > 0)
                {
                    var uids = missed.Take(amount).ToList();
                    var missing = await f.FetchAsync(uids, new FetchRequest(items), ct);
                    summaries = missing.Concat(summaries).DistinctBy(s => s.UniqueId.Id).ToList();
                    if (missed.Count > amount)
                    {
                        max = uids[^1].Id;
                        batch.More = true;
                    }
                }
            }
            string lowKey = key + "low";
            bool knownLow = int.TryParse(Db.Cursor(A.Id, lowKey), out int low);
            if (!knownLow)
                low = head;
            else
                low = Math.Min(low, head);
            await Fetch(summaries);
            if (fetched < batch.Limit && low > 0)
            {
                var start = Math.Max(0, low - (batch.Limit - fetched));
                var previous = await f.FetchAsync(start, low - 1, new FetchRequest(items), ct);
                await Fetch(previous);
                // Stop walking old headers. The periodic SINCE reconciliation
                // below still finds recent deliveries with out-of-order UIDs.
                low = previous.Count != 0 && previous.All(s => s.InternalDate is { } date &&
                    date.ToUnixTimeSeconds() < batch.RecentSince) ? 0 : start;
            }
            if (low > 0)
                batch.More = true;
            Db.Cursor(A.Id, key + "high", max.ToString(CultureInfo.InvariantCulture));
            Db.Cursor(A.Id, lowKey, low.ToString(CultureInfo.InvariantCulture));
            // Reconcile stale UIDs and older flags periodically without downloading bodies again.
            if (low == 0 && (!long.TryParse(Db.Cursor(A.Id, key + "audit"), out var last) || last < Now - 3600))
            {
                var all = await f.SearchAsync(SearchQuery.NotDeleted, ct);
                var unread = await f.SearchAsync(SearchQuery.NotSeen, ct);
                var flagged = await f.SearchAsync(SearchQuery.Flagged, ct);
                var cached = Db.Query("SELECT id,remote,seen,flag FROM letters WHERE account=@0 AND rf=@1 AND remote<>''",
                    r => new CachedUid(r.GetInt64(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3)), A.Id, f.FullName);
                var plan = ImapInventory.Compare(f.UidValidity, cached, all, unread, flagged);
                ct.ThrowIfCancellationRequested();
                Db.Atomic(() =>
                {
                    for (int i = 0; i < cached.Count; i++)
                    {
                        var row = cached[i];
                        byte status = plan.Results[i];
                        if ((status & ImapInventory.Present) == 0)
                        {
                            batch.Changes += Db.RemoteGone(A.Id, f.FullName, row.Key);
                            continue;
                        }
                        bool read = (status & ImapInventory.Unread) == 0;
                        bool star = (status & ImapInventory.Flagged) != 0;
                        if (row.Read != read || row.Flag != star)
                        {
                            Db.RemoteState(row.Id, read, star);
                            batch.Changes++;
                        }
                    }
                });
                var missing = all.Where((_, i) => plan.Missing(i)).ToList();
                if (missing.Count > 0)
                {
                    var recent = await f.SearchAsync(SearchQuery.DeliveredAfter(
                        DateTimeOffset.FromUnixTimeSeconds(batch.RecentSince).UtcDateTime), ct);
                    var eligible = recent.Select(uid => uid.Id).ToHashSet();
                    missing = missing.Where(uid => eligible.Contains(uid.Id)).OrderByDescending(uid => uid.Id)
                        .Where(uid => Db.Cursor(A.Id, key + "skipped:" + UidKey(f.UidValidity, uid.Id)) != "1")
                        .Take(batch.Limit + 1).ToList();
                }
                bool moreMissing = missing.Count > batch.Limit;
                if (moreMissing) { batch.More = true; missing.RemoveAt(batch.Limit); }
                if (missing.Count > 0)
                    await Fetch(await f.FetchAsync(missing, new FetchRequest(items), ct));
                if (!moreMissing) Db.Cursor(A.Id, key + "audit", Now.ToString(CultureInfo.InvariantCulture));
            }
        }
    }
}
