namespace LockedIn;

public static class SearchSyntax
{
    // Parse user text into a short, literal FTS query. No user string becomes SQL.
    public static string FtsTerm(string s)
    {
        var terms = Regex.Matches(s, @"[\p{L}\p{M}\p{Nd}]+").Take(24).Select(m => "\"" + m.Value + "\"*");
        return string.Join(" AND ", terms);
    }
    public static (string Where, List<object?> Args) Build(MailQuery q)
    {
        List<string> tests = ["1=1"];
        List<object?> args = [];
        string Bind(object o)
        {
            args.Add(o);
            return "@" + (args.Count - 1);
        }
        string FolderConstraint(string value, bool insensitive = false)
        {
            var param = Bind(value) + (insensitive ? " COLLATE NOCASE" : "");
            if (Folders.Standard.Contains(value) && value != Folders.Sent)
                return "folder=" + param;
            return "(folder=" + param + " OR (folder NOT IN ('Deleted Items','Junk Email') AND id IN (SELECT letter FROM labels WHERE folder=" + param + ")))";
        }
        if (q.Account != Ids.All)
            tests.Add("account=" + Bind(q.Account));
        switch (q.Folder)
        {
            case Folders.All:
                break;
            case Folders.Flagged:
                tests.Add("flag=1 AND folder NOT IN ('Deleted Items','Junk Email')");
                break;
            case Folders.Snoozed:
                tests.Add("snooze>0");
                break;
            default:
                tests.Add(FolderConstraint(q.Folder));
                tests.Add("snooze=0");
                break;
        }
        if (q.Other.HasValue && q.Folder == Folders.Inbox)
            tests.Add("other=" + Bind(q.Other.Value));
        tests.Add(q.Filter switch
        {
            Filter.Unread => "seen=0",
            Filter.Flagged => "flag=1",
            Filter.Attachments => "files=1",
            Filter.Pinned => "pin=1",
            Filter.Categorized => "category<>''",
            _ => "1=1"
        });
        List<string> words = [];
        foreach (Match m in Regex.Matches(q.Search[..Math.Min(1024, q.Search.Length)], """(?:(?<field>[A-Za-z]+):)?(?:"(?<text>[^"]*)"|(?<text>\S+))""").Take(32))
        {
            var f = m.Groups["field"].Value.ToLowerInvariant();
            var v = m.Groups["text"].Value;
            if (v.Length == 0)
                continue;
            switch (f)
            {
                case "from":
                case "to":
                case "subject":
                case "body":
                    var expr = FtsTerm(v);
                    if (expr.Length > 0)
                        words.Add((f == "from" ? "sender" : f == "to" ? "recipients" : f) + ":(" + expr + ")");
                    break;
                case "has":
                case "hasattachments":
                    tests.Add(v is "no" or "false" ? "files=0" : "files=1");
                    break;
                case "category":
                    tests.Add("category=" + Bind(v) + " COLLATE NOCASE");
                    break;
                case "folder":
                    tests.Add(FolderConstraint(v, true));
                    break;
                case "is":
                    tests.Add(v.ToLowerInvariant() switch
                    {
                        "read" => "seen=1",
                        "unread" => "seen=0",
                        "flagged" => "flag=1",
                        "pinned" => "pin=1",
                        "snoozed" => "snooze>0",
                        _ => "0=1"
                    });
                    break;
                case "before":
                case "after":
                    if (DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        tests.Add("stamp" + (f == "before" ? "<" : ">=") + Bind(new DateTimeOffset(d).ToUnixTimeSeconds()));
                    else
                        tests.Add("0=1");
                    break;
                default:
                    var plain = FtsTerm(f.Length == 0 ? v : f + " " + v);
                    if (plain.Length > 0)
                        words.Add("(" + plain + ")");
                    break;
            }
        }
        if (words.Count > 0)
            tests.Add("id IN (SELECT rowid FROM search WHERE search MATCH " + Bind(string.Join(" AND ", words)) + ")");
        return (string.Join(" AND ", tests), args);
    }
}
