using MimeKit;
using MimeKit.Utils;
using MimeKit.Text;

namespace LockedIn;

public sealed record ParsedMail(Letter Summary, SafeBody Body, string From, string To, string Cc, string ReplyTo,
    string[] References, List<FilePart> Files, string Calendar, string Headers, bool Newsletter, bool SenderMismatch)
{
    internal List<StoredAttachment> Deferred { get; init; } = [];
    internal string? Authentication { get; init; }
    internal bool ProviderWarning { get; init; }
}

// Keep identifiers only in the reader. In particular, do not retain the raw
// message, an open MIME stream or a delegate that closes over either of them.
internal sealed record StoredAttachment(int Index, string Name, string Type, string ContentId);

public static class MailCodec
{
    public static MimeMessage Load(byte[] raw)
    {
        if (raw.Length == 0 || raw.Length > FileSafety.MaxMessage)
            throw new UserProblem(L("The message is empty or exceeds 48 MB.", "الرسالة فارغة أو تتجاوز ٤٨ ميغابايت."));
        var options = ParserOptions.Default.Clone();
        options.MaxMimeDepth = 32;
        options.MaxAddressGroupDepth = 3;
        options.MaxHeaderLength = 256 * 1024;
        // This seekable, immutable buffer outlives all part reads. MimeKit can
        // use bounded slices without duplicating the whole encoded message.
        var message = MimeMessage.Load(options, new MemoryStream(raw, false), MimeContentStorage.Source);
        if (!message.Headers.Any())
        {
            message.Dispose();
            throw new FormatException();
        }
        return message;
    }
    public static string Preview(string text) =>
        RustCore.Text(text, Math.Min(720, text.Length), RustCore.TextMode.Preview) ?? Clean(Regex.Replace(text[..Math.Min(720, text.Length)], @"\s+", " "), 285);
    public static string HeaderAddresses(InternetAddressList people) => Clean(people.ToString(), 4000);
    static StoredAttachment Describe(MimeEntity part, int index, bool embedded, bool invitation)
    {
        string? filename = (part as MimePart)?.FileName ?? part.ContentDisposition?.FileName ?? part.ContentType.Name;
        var safe = FileSafety.FileName(filename, invitation ? "invitation.ics" : part is MessagePart ? "message.eml" : embedded ? "image" : "attachment.bin");
        if (filename != null && FileSafety.Blocked(filename))
            safe = "blocked-" + safe + ".unsafe";
        return new(index, safe, part.ContentType.MimeType, Clean(part.ContentId, 255));
    }

    static byte[] DecodePart(MimeEntity part, int remaining)
    {
        using var stream = new MemoryStream();
        if (part is MimePart { Content: { } content })
            content.DecodeTo(stream);
        else if (part is MessagePart { Message: { } nested })
            nested.WriteTo(stream);
        else
            throw new FormatException();
        if (stream.Length > remaining) throw new FormatException();
        return stream.ToArray();
    }

    internal static FilePart ReadAttachment(byte[] raw, StoredAttachment expected)
    {
        using var message = Load(raw);
        if (expected.Index is < 0 or >= 400 ||
            message.BodyParts.ElementAtOrDefault(expected.Index) is not { } part ||
            Describe(part, expected.Index, false, false) != expected)
            throw new FormatException();
        return new(expected.Name, expected.Type, DecodePart(part, FileSafety.MaxMessage), expected.ContentId);
    }

    public static ParsedMail Parse(byte[] raw, bool files = true, bool forReader = false)
    {
        using var m = Load(raw);
        var sender = m.From.Mailboxes.FirstOrDefault() ?? m.Sender;
        string address = Clean(sender?.Address, 320);
        string name = Clean(sender?.Name, 250);
        var parts = m.BodyParts.Take(401).ToList();
        if (parts.Count > 400)
            throw new UserProblem(L("This message has too many parts to preview.", "تحتوي الرسالة على أجزاء كثيرة جدًا للمعاينة."));
        string? html = m.HtmlBody;
        var body = SafeContent.ParseMessage(html, m, forReader ? parts : null);
        var attachments = new List<FilePart>();
        var deferred = new List<StoredAttachment>();
        string calendar = "";
        bool hasFiles = false;
        int size = 0;
        for (int index = 0; index < parts.Count; ++index)
        {
            var part = parts[index];
            bool invitation = part.ContentType.IsMimeType("text", "calendar") || part.ContentType.IsMimeType("application", "ics");
            string? filename = (part as MimePart)?.FileName ?? part.ContentDisposition?.FileName ?? part.ContentType.Name;
            string? local = null;
            bool referenced = body.ReferencedParts?.TryGetValue(index, out local) == true;
            bool embedded = !part.IsAttachment && (referenced || part.ContentId != null && part.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase));
            if (part is Multipart || !part.IsAttachment && filename == null && !embedded && !invitation && part is not MessagePart)
                continue;
            if (!embedded)
                hasFiles = true;
            if (!files || part is not (MimePart { Content: not null } or MessagePart { Message: not null }))
                continue;
            var info = Describe(part, index, embedded, invitation);
            if (local != null) info = info with { ContentId = local };
            if (forReader && !embedded && !invitation && !referenced && raw.Length >= 256 * 1024)
            {
                deferred.Add(info);
                continue;
            }
            var data = DecodePart(part, FileSafety.MaxMessage - size);
            size += data.Length;
            if (invitation && data.Length < 1024 * 1024)
                calendar = Encoding.UTF8.GetString(data);
            attachments.Add(new FilePart(info.Name, info.Type, data, info.ContentId, embedded));
        }
        var refs = m.References.Take(128).Select(x => Clean(x, 500)).ToArray();
        var reply = Clean(m.InReplyTo, 500);
        var id = Clean(m.MessageId, 500);
        var thread = refs.FirstOrDefault() ?? (reply.Length > 0 ? reply : id);
        var row = new Letter
        {
            Sender = name,
            Address = address,
            Subject = Clean(m.Subject, 1500),
            Recipients = HeaderAddresses(m.To),
            Date = m.Date.Year is >= 1900 and <= 9998 ? m.Date : DateTimeOffset.Now,
            Preview = Preview(body.Text),
            HasFiles = hasFiles,
            MessageId = id,
            Thread = thread
        };
        var replyTo = m.ReplyTo.Count > 0 ? m.ReplyTo : m.From;
        bool mismatch = replyTo.Mailboxes.Any(r => !string.Equals(r.Address, address, StringComparison.OrdinalIgnoreCase));
        mismatch |= name.Contains('@') && !name.Equals(address, StringComparison.OrdinalIgnoreCase);
        string headers = files ? string.Join("\r\n", m.Headers.Select(h => h.Field + ": " + h.Value)) : "";
        return new(row, body, HeaderAddresses(m.From), HeaderAddresses(m.To), HeaderAddresses(m.Cc), HeaderAddresses(replyTo),
            refs, attachments, calendar, headers, m.Headers.Contains("List-Unsubscribe") || m.Headers.Contains("List-Id") ||
            m.Headers["Precedence"]?.ToLowerInvariant() is "list" or "bulk", mismatch)
        {
            Deferred = deferred,
            ProviderWarning = forReader && RemotePictures.Warning(m.Headers),
            Authentication = forReader && m.From.Mailboxes.Take(2).Count() == 1 &&
                m.Headers.Count(h => h.Id == HeaderId.From) == 1
                ? m.Headers["Authentication-Results"] : null
        };
    }
    public static InternetAddressList Recipients(string text, bool required = false)
    {
        InternetAddressList result = [];
        if (string.IsNullOrWhiteSpace(text))
        {
            if (required)
                throw new UserProblem(L("Add a recipient.", "أضف مستلمًا."));
            return result;
        }
        if (text.Any(c => char.IsControl(c) || IsDirectionControl(c)) || !InternetAddressList.TryParse(text.Replace(';', ','), out var list)
            || list.Count == 0 || list.Any(a => a is not MailboxAddress m || !ProviderOptions.AddressValid(m.Address)))
            throw new UserProblem(L("Check the recipient addresses. Separate addresses with a comma.", "تحقق من عناوين المستلمين وافصل بينها بفواصل."));
        foreach (var a in list.Mailboxes.DistinctBy(a => a.Address, StringComparer.OrdinalIgnoreCase))
            result.Add(a);
        return result;
    }
    public static MimeMessage Build(Composition d, Account? sender, bool sending = true)
    {
        var m = new MimeMessage { Date = DateTimeOffset.Now, Subject = Clean(d.Subject, 1500) };
        if (sending)
        {
            if (sender == null || d.Account != sender.Id || !sender.Aliases.Append(sender.Address).Contains(d.From, StringComparer.OrdinalIgnoreCase))
                throw new UserProblem(L("Select an authorized sending address.", "اختر عنوان إرسال مصرحًا به."));
            if (d.Files.Sum(f => (long)f.Data.Length) > FileSafety.MaxCompose)
                throw new UserProblem(L("Attachments exceed the 25 MB limit.", "تتجاوز المرفقات حد ٢٥ ميغابايت."));
        }
        if (ProviderOptions.AddressValid(d.From))
            m.From.Add(new MailboxAddress(Clean(sender?.Display, 150), d.From));
        m.To.AddRange(Recipients(d.To));
        m.Cc.AddRange(Recipients(d.Cc));
        m.Bcc.AddRange(Recipients(d.Bcc));
        if (sending && m.To.Count + m.Cc.Count + m.Bcc.Count == 0)
            throw new UserProblem(L("Add a recipient.", "أضف مستلمًا."));
        if (d.ReplyId.Length > 0)
            m.InReplyTo = d.ReplyId;
        foreach (var id in d.References.Where(r => r.Length > 0).Distinct().TakeLast(100))
            m.References.Add(id);
        if (string.IsNullOrEmpty(d.MessageId))
            d.MessageId = MimeUtils.GenerateMessageId("lockedin.local");
        m.MessageId = d.MessageId;
        if (d.ReadReceipt && m.From.Count > 0)
            m.Headers.Add("Disposition-Notification-To", d.From);
        if (d.DeliveryReceipt && m.From.Count > 0)
            m.Headers.Add("Return-Receipt-To", d.From);
        var b = new BodyBuilder { TextBody = d.Plain, HtmlBody = string.IsNullOrWhiteSpace(d.Html) ? null : d.Html };
        foreach (var file in d.Files)
        {
            string fileName = FileSafety.FileName(file.Name);
            var target = file.Inline ? b.LinkedResources : b.Attachments;
            var entity = ContentType.TryParse(file.Type, out var type) ? target.Add(fileName, file.Data, type) : target.Add(fileName, file.Data);
            if (file.ContentId.Length > 0)
                entity.ContentId = file.ContentId;
            if (file.Inline)
                entity.ContentDisposition = new ContentDisposition(ContentDisposition.Inline);
        }
        m.Body = b.ToMessageBody();
        if (d.CalendarData.Length > 0 && d.CalendarMethod is "REQUEST" or "REPLY" or "CANCEL")
        {
            var invitation = new TextPart("calendar") { Text = d.CalendarData, ContentTransferEncoding = ContentEncoding.Base64 };
            invitation.ContentType.Parameters["method"] = d.CalendarMethod;
            invitation.ContentType.Charset = "utf-8";
            if (m.Body is MultipartAlternative alt)
                alt.Add(invitation);
            else
                m.Body = new MultipartAlternative { m.Body, invitation };
        }
        return m;
    }
    public static byte[] Bytes(MimeMessage message, bool includeBcc = true)
    {
        var format = FormatOptions.Default.Clone();
        format.NewLineFormat = NewLineFormat.Dos;
        if (includeBcc)
            format.HiddenHeaders.Remove(HeaderId.Bcc);
        else
            format.HiddenHeaders.Add(HeaderId.Bcc);
        using var s = new MemoryStream();
        message.WriteTo(format, s);
        return s.ToArray();
    }
    public static long SaveDraft(Vault vault, Composition d, long existing = 0, long? due = null)
    {
        if (d.MessageId.Length == 0)
            d.MessageId = MimeUtils.GenerateMessageId("lockedin.local");
        var summary = new Letter
        {
            Id = existing,
            Account = d.Account,
            Folder = due.HasValue ? Folders.Outbox : Folders.Drafts,
            Address = d.From,
            Recipients = d.To,
            Subject = d.Subject,
            Preview = Preview(d.Plain),
            Date = DateTimeOffset.Now,
            HasFiles = d.Files.Count != 0,
            Read = true,
            MessageId = d.MessageId,
            Thread = d.References.FirstOrDefault() ?? d.MessageId,
            Delivery = due.HasValue ? Delivery.Waiting : Delivery.None,
            Due = due ?? 0
        };
        vault.Atomic(() =>
        {
            if (existing > 0 && vault.LetterById(existing) is not { Folder: Folders.Drafts, Remote: "" })
                throw new UserProblem(L("This draft is no longer editable.", "لم تعد هذه المسودة قابلة للتحرير."));
            vault.Store(summary, d.Plain, null, d);
        });
        return summary.Id;
    }
    public static Composition Respond(ParsedMail original, Account? a, int mode, bool quote)
    {
        if (mode == 3 && original.Deferred.Count > 0)
            throw new InvalidOperationException("Load attachments before forwarding.");
        var row = original.Summary;
        string prefix = mode == 3 ? "Fw: " : "Re: ";
        string subject = Regex.IsMatch(row.Subject, mode == 3 ? @"(?i)^fw(d)?:" : @"(?i)^re:") ? row.Subject : prefix + row.Subject;
        var d = new Composition { Account = a?.Id ?? Ids.Local, From = a?.Address ?? "", Subject = subject };
        if (mode != 3)
        {
            bool fromSelf = row.Folder == Folders.Sent && a != null && a.Aliases.Append(a.Address).Append(a.Email).Contains(row.Address, StringComparer.OrdinalIgnoreCase);
            d.To = fromSelf ? original.To : original.ReplyTo;
            d.ReplyId = row.MessageId;
            d.References = original.References.Append(row.MessageId).Where(x => x.Length > 0).Distinct().ToArray();
            if (mode == 2)
            {
                var own = (a?.Aliases ?? []).Append(a?.Address ?? "").Append(a?.Email ?? "").Concat(Recipients(d.To).Mailboxes.Select(x => x.Address)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                d.Cc = string.Join(", ", Recipients(original.To).Mailboxes.Concat(Recipients(original.Cc).Mailboxes).Where(x => own.Add(x.Address)).Select(x => x.ToString()));
            }
        }
        else
        {
            d.Files = original.Files.Where(x => !x.Inline && !FileSafety.Blocked(x.Name, x.Data) && !x.Name.EndsWith(".unsafe", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (quote || mode == 3)
        {
            d.Plain = $"\n\n______________________________\n{L("From", "من")}: {original.From}\n{L("Sent", "أُرسل")}: {row.Date.LocalDateTime:f}\n{L("To", "إلى")}: {original.To}\n{L("Subject", "الموضوع")}: {row.Subject}\n\n{original.Body.Text}";
        }
        return d;
    }
}
