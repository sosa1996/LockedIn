using MailKit;

namespace LockedIn;

internal readonly record struct CachedUid(long Id, string Key, bool Read, bool Flag);

// Each state byte describes one cached row. The tail contains a missing bit for
// each server UID in its original order, preserving the existing fetch priority.
internal readonly record struct ImapInventory(byte[] Results, int Cached, bool Native)
{
    internal const byte Present = 1, Unread = 2, Flagged = 4;
    internal bool Missing(int index) => Results[Cached + index] != 0;

    static uint ParseUid(string key, string prefix)
    {
        if (!key.StartsWith(prefix, StringComparison.Ordinal))
            return 0;
        var tail = key.AsSpan(prefix.Length);
        if (tail.IsEmpty || tail[0] == '0' || tail[^1] == '\0')
            return 0;
        return uint.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ? uid : 0;
    }

    public static ImapInventory Compare(uint validity, IReadOnlyList<CachedUid> local,
        IList<UniqueId> all, IList<UniqueId> unread, IList<UniqueId> flagged)
    {
        int n = local.Count, m = all.Count;
        long count = (long)n + m + unread.Count + flagged.Count;
        byte[] result = new byte[checked(n + m)];
        if (RustCore.Enabled && result.Length != 0 && count <= 16_000_000)
        {
            var scratch = new ulong[(int)count];
            string prefix = validity.ToString(CultureInfo.InvariantCulture) + ":";
            for (int i = 0; i < n; i++)
                scratch[i] = ((ulong)ParseUid(local[i].Key, prefix) << 32) | (uint)i;
            int at = n;
            // Use enumerators, since some MailKit UID collections are range-backed.
            void Pack(IList<UniqueId> list)
            {
                uint index = 0;
                foreach (var id in list)
                    scratch[at++] = ((ulong)id.Id << 32) | index++;
            }
            Pack(all);
            Pack(unread);
            Pack(flagged);
            if (at == scratch.Length && RustCore.TryInventory(scratch, n, m, unread.Count, result))
                return new(result, n, true);
        }
        // Independent fallback for an unavailable native library or oversized inventory.
        string Key(UniqueId id) => ProtocolMail.UidKey(validity, id.Id);
        var server = all.Select(Key).ToHashSet(StringComparer.Ordinal);
        var old = local.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        var unseen = unread.Select(Key).ToHashSet(StringComparer.Ordinal);
        var stars = flagged.Select(Key).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            string id = local[i].Key;
            result[i] = !server.Contains(id) ? (byte)0 :
                (byte)(Present | (unseen.Contains(id) ? Unread : 0) | (stars.Contains(id) ? Flagged : 0));
        }
        int pos = n;
        foreach (var id in all)
            result[pos++] = (byte)(old.Contains(Key(id)) ? 0 : 1);
        return new(result, n, false);
    }
}
