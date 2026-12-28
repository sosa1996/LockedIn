using MimeKit;
using OpenMcdf;
using XstReader;
using System.Security.Cryptography;

namespace LockedIn;

// Read-only conversion. Do not activate OLE objects, follow referenced files, or use Outlook.
public static class OutlookFiles
{
    static byte[]? Bytes(Storage root, string property)
    {
        if (!root.TryOpenStream("__substg1.0_" + property, out var stream))
            return null;
        using (stream)
        {
            if (stream.Length > FileSafety.MaxMessage)
                throw new FormatException();
            var data = new byte[checked((int)stream.Length)];
            stream.ReadExactly(data);
            return data;
        }
    }
    static string FieldText(Storage root, string key)
    {
        if (Bytes(root, key + "001F") is { } unicode)
            return Encoding.Unicode.GetString(unicode).TrimEnd('\0');
        if (Bytes(root, key + "001E") is { } ansi)
            return Encoding.GetEncoding(1252).GetString(ansi).TrimEnd('\0');
        return "";
    }
    static void Address(InternetAddressList list, string? name, string? value)
    {
        if (MailboxAddress.TryParse(Clean(value, 320), out var box) && ProviderOptions.AddressValid(box.Address))
            list.Add(new MailboxAddress(Clean(name, 180), box.Address));
    }
    static void AddPart(BodyBuilder builder, string? name, byte[] bytes, string? cid)
    {
        string filename = FileSafety.FileName(name);
        if (name != null && FileSafety.Blocked(name, bytes))
            filename = "blocked-" + filename + ".unsafe";
        if (!string.IsNullOrWhiteSpace(cid) && FileSafety.ImageType(bytes))
        {
            var part = builder.LinkedResources.Add(filename, bytes);
            part.ContentId = Clean(cid, 250).Trim('<', '>');
        }
        else
            builder.Attachments.Add(filename, bytes);
    }
    // MS-OXMSG recipient properties have an 8-byte header followed by 16-byte
    // records. PidTagRecipientType is a fixed-width 32-bit value.
    static int RecipientType(Storage recipient)
    {
        if (!recipient.TryOpenStream("__properties_version1.0", out var stream))
            return 0;
        using (stream)
        {
            if (stream.Length < 8)
                return 0;
            stream.Position = 8;
            Span<byte> entry = stackalloc byte[16];
            for (int n = 0; n < 4096 && stream.Position + 16 <= stream.Length; n++)
            {
                stream.ReadExactly(entry);
                if (BitConverter.ToUInt32(entry) == 0x0C150003)
                    return BitConverter.ToInt32(entry[8..]);
            }
        }
        return 0;
    }
    static DateTimeOffset MsgDate(Storage root)
    {
        if (root.TryOpenStream("__properties_version1.0", out var stream))
        {
            using (stream)
            {
                stream.Position = 32;
                Span<byte> prop = stackalloc byte[16];
                for (int i = 0; i < 4000 && stream.Position + 16 <= stream.Length; i++)
                {
                    stream.ReadExactly(prop);
                    uint tag = BitConverter.ToUInt32(prop);
                    if (tag is 0x0E060040 or 0x00390040)
                    {
                        try
                        {
                            return DateTimeOffset.FromFileTime(BitConverter.ToInt64(prop[8..]));
                        }
                        catch (ArgumentOutOfRangeException) { }
                    }
                }
            }
        }
        return DateTimeOffset.Now;
    }
    public static byte[] Msg(string path)
    {
        using var root = RootStorage.OpenRead(path);
        string subject = Clean(FieldText(root, "0037"), 1500);
        var body = FieldText(root, "1000");
        var binary = Bytes(root, "10130102");
        string html = binary == null ? FieldText(root, "1013") : Encoding.UTF8.GetString(binary).TrimEnd('\0');
        if (subject == "" && body == "" && html == "")
            throw new UserProblem(L("This MSG file does not contain a supported mail body.", "ملف MSG لا يحتوي على محتوى بريد مدعوم."));
        using var msg = new MimeMessage { Subject = subject, Date = MsgDate(root) };
        string id = Clean(FieldText(root, "1035"), 500).Trim('<', '>');
        if (ProviderOptions.AddressValid(id))
            msg.MessageId = id;
        var address = FieldText(root, "5D01");
        if (address == "")
            address = FieldText(root, "0C1F");
        Address(msg.From, FieldText(root, "0C1A"), address);
        var b = new BodyBuilder { TextBody = body, HtmlBody = html == "" ? null : html };
        long total = 0;
        foreach (var item in root.EnumerateEntries().Take(600))
        {
            if (item.Name.StartsWith("__recip_version1.0_", StringComparison.Ordinal))
            {
                var rec = root.OpenStorage(item.Name);
                string smtp = FieldText(rec, "39FE");
                var target = RecipientType(rec) switch
                {
                    1 => msg.To,
                    2 => msg.Cc,
                    3 => msg.Bcc,
                    _ => null
                };
                if (target != null)
                    Address(target, FieldText(rec, "3001"), smtp == "" ? FieldText(rec, "3003") : smtp);
            }
            if (item.Name.StartsWith("__attach_version1.0_", StringComparison.Ordinal))
            {
                var att = root.OpenStorage(item.Name);
                string name = FieldText(att, "3707");
                var data = Bytes(att, "37010102");
                if (data == null)
                    continue;
                if ((total += data.Length) > FileSafety.MaxMessage)
                    throw new FormatException();
                AddPart(b, name.Length == 0 ? FieldText(att, "3704") : name, data, FieldText(att, "3712"));
            }
        }
        if (msg.To.Count == 0 && InternetAddressList.TryParse(FieldText(root, "0E04"), out var to))
            msg.To.AddRange(to);
        msg.Body = b.ToMessageBody();
        return MailCodec.Bytes(msg);
    }
    static byte[] ConvertPst(XstMessage item)
    {
        if (item.IsEncryptedOrSigned)
            throw new FormatException();
        var body = item.Body;
        var plain = body.Format == XstMessageBodyFormat.PlainText ? body.Text : "";
        var html = body.Format == XstMessageBodyFormat.Html ? body.Text : null;
        if (body.Format == XstMessageBodyFormat.Rtf)
            plain = item.Properties.Get(0x1000)?.Value as string ?? "";
        if (plain.Length == 0 && string.IsNullOrWhiteSpace(html) && body.Format == XstMessageBodyFormat.Rtf)
            throw new FormatException();
        var b = new BodyBuilder { TextBody = plain, HtmlBody = html };
        using var mail = new MimeMessage { Subject = Clean(item.Subject, 1500), Date = item.Date ?? DateTime.Now };
        var sender = item.Recipients.Sender ?? item.Recipients.SentRepresenting;
        Address(mail.From, sender?.DisplayName ?? item.From, sender?.Address ?? item.From);
        foreach (var p in item.Recipients.To.Take(500))
            Address(mail.To, p.DisplayName, p.Address);
        foreach (var p in item.Recipients.Cc.Take(500))
            Address(mail.Cc, p.DisplayName, p.Address);
        long total = 0;
        foreach (var a in item.AttachmentsFiles.Take(100))
        {
            if (!a.IsFile || a.Size < 0 || a.Size > FileSafety.MaxMessage)
                continue;
            using var stream = new MemoryStream();
            a.SaveToStream(stream);
            if ((total += stream.Length) > FileSafety.MaxMessage)
                throw new FormatException();
            AddPart(b, a.LongFileName ?? a.FileName, stream.ToArray(), a.ContentId);
        }
        mail.Body = b.ToMessageBody();
        return MailCodec.Bytes(mail);
    }
    public static IEnumerable<(string Folder, byte[]? Raw, bool Read)> Pst(string path, CancellationToken ct)
    {
        using var input = new XstFile(path);
        var root = input.RootFolder;
        var stack = new Stack<(XstFolder Folder, string Path, int Depth)>();
        stack.Push((root, FileSafety.FileName(IOPath.GetFileNameWithoutExtension(path), "Imported"), 0));
        int seen = 0;
        while (stack.TryPop(out var node))
        {
            ct.ThrowIfCancellationRequested();
            if (++seen > 20000 || node.Depth > 64)
                throw new FormatException();
            foreach (var item in node.Folder.Messages)
            {
                ct.ThrowIfCancellationRequested();
                byte[]? raw = null;
                bool read = true;
                try
                {
                    read = item.IsRead;
                    raw = ConvertPst(item);
                }
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { }
                yield return (node.Path, raw, read);
            }
            foreach (var sub in node.Folder.Folders.Take(2000))
                stack.Push((sub, node.Path + "/" + FileSafety.FileName(sub.DisplayName, "Folder"), node.Depth + 1));
        }
    }
}

public sealed record ImportResult(int Added, int Skipped, int Duplicates, string Folder, long Last, string[] Errors);
public static class Importer
{
    public static ImportResult Files(Vault db, IEnumerable<string> paths, CancellationToken ct, IProgress<int>? progress = null)
    {
        int added = 0, skipped = 0, dupes = 0;
        long last = 0;
        string folder = Folders.Inbox;
        var errors = new List<string>();
        void One(byte[] bytes, string key, string dest, bool read)
        {
            if (bytes.Length > FileSafety.MaxMessage)
                throw new FormatException();
            if (db.Existing(Ids.Local, "files", key) is { } prior)
            {
                dupes++;
                last = prior.Id;
                folder = prior.Folder;
                return;
            }
            var parsed = MailCodec.Parse(bytes, false);
            var row = parsed.Summary with
            {
                Account = Ids.Local,
                RemoteFolder = "files",
                Remote = key,
                Folder = dest,
                Read = read
            };
            db.Atomic(() =>
            {
                if (dest != Folders.Inbox)
                {
                    var path = "";
                    foreach (var piece in dest.Split('/'))
                    {
                        path += (path.Length == 0 ? "" : "/") + piece;
                        db.SaveFolder(new(Ids.Local, path, "", true));
                    }
                }
                last = db.Store(row, parsed.Body.Text, bytes);
            });
            folder = dest;
            added++;
            if (added % 10 == 0)
                progress?.Report(added);
        }
        foreach (string path in paths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(FileSafety.RequireLocal(path));
                if (!info.Exists || info.FullName.StartsWith(@"\\", StringComparison.Ordinal))
                    throw new FileNotFoundException();
                string ext = info.Extension.ToLowerInvariant();
                if (ext == ".pst")
                {
                    var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(info.Name + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks)));
                    long n = 0;
                    foreach (var (name, raw, read) in OutlookFiles.Pst(path, ct))
                    {
                        n++;
                        if (raw == null)
                        {
                            skipped++;
                            continue;
                        }
                        try
                        {
                            One(raw, "pst:" + key + ":" + n, "PST/" + name, read);
                        }
                        catch (Exception ex) when (ex is UserProblem or FormatException) { skipped++; }
                    }
                }
                else
                {
                    if (ext is not (".msg" or ".eml") || info.Length > FileSafety.MaxMessage)
                        throw new FormatException();
                    var source = File.ReadAllBytes(path);
                    string key = Convert.ToHexString(SHA256.HashData(source));
                    One(ext == ".eml" ? source : OutlookFiles.Msg(path), key, Folders.Inbox, false);
                }
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                skipped++;
                if (errors.Count < 5)
                    errors.Add(Clean(IOPath.GetFileName(path), 60) + " · " + Problems.Describe(ex));
            }
        }
        return new(added, skipped, dupes, folder, last, errors.ToArray());
    }
}
