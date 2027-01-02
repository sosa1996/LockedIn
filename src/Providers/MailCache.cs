namespace LockedIn;

// Each server page has a stable, account- and folder-specific boundary. Tokens
// are stored next to the other encrypted sync cursors and cleared with them.
internal sealed record OlderMailPage(long Before, string Next = "", bool Done = false, uint UidValidity = 0);

internal static class MailCache
{
    internal static long Since(DateTimeOffset now) =>
        new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddMonths(-6).ToUnixTimeSeconds();

    internal static List<Account> SyncTargets(IEnumerable<Account> accounts, IReadOnlySet<string>? unfinished) =>
        accounts.Where(a => a.Enabled && (unfinished == null || unfinished.Contains(a.Id))).ToList();

    static string Key(string account, string folder) => account + ":older:" + folder;
    internal static OlderMailPage Page(Vault db, string account, string folder, long before) =>
        db.Get<OlderMailPage>("cursor", Key(account, folder)) ?? new(before);
    internal static void Save(Vault db, string account, string folder, OlderMailPage page) =>
        db.Put("cursor", Key(account, folder), page);

    internal static void CheckUidValidity(Vault db, string account, string folder, uint validity)
    {
        var key = Key(account, folder);
        if (db.Get<OlderMailPage>("cursor", key) is { } page && page.UidValidity != validity)
            db.Remove("cursor", key);
    }

    internal static bool CanExtend(Vault db, Account a, string folder)
    {
        if (!a.Enabled || a.Provider == Provider.Pop || Folders.Virtual(folder) || folder == Folders.Outbox)
            return false;
        if (!Folders.Standard.Contains(folder) && !db.FolderList(a.Id).Any(f => !f.LocalOnly && f.Name == folder))
            return false;
        return !Page(db, a.Id, folder, 0).Done;
    }
}
