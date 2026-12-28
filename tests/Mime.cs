using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using LockedIn;
using MimeKit;
namespace LockedIn.Tests;

internal static partial class Program
{
    internal static byte[] Message(string subject, string id = "sample", string html = "<p>Text body</p>", string extra = "") => Encoding.UTF8.GetBytes(
        $"From: Sender <sender@example.invalid>\r\nTo: Tester <tester@example.invalid>\r\nSubject: {subject}\r\nMessage-Id: <{id}@example.invalid>\r\n{extra}MIME-Version: 1.0\r\nContent-Type: text/html; charset=utf-8\r\n\r\n{html}");
    static bool Throws<T>(Action a) where T : Exception
    {
        try
        {
            a();
            return false;
        }
        catch (T) { return true; }
    }
    static IEnumerable<SafeNode> Flat(IEnumerable<SafeNode> items) => items.SelectMany(x => new[] { x }.Concat(Flat(x.Children ?? [])));
    static partial void MailTests()
    {
        var hostile = """<html><head><base href="https://tracker.invalid"><style>p{background:url(x)}</style></head><body onload="bad()"><form action="https://bad.invalid"><input>form</form><p>Welcome <b>home</b></p><script>evil()</script><svg><a href="https://tracker.invalid/">bad</a></svg><div style="display:none">tracking</div><img src="https://track.invalid/x.gif"><a href="javascript:bad()">unsafe</a><img src="cid:real@safe"><iframe srcdoc="steal()"></iframe><a href="https://example.org/hello">site</a><p>مرحبا</p></body></html>""";
        var safe = SafeContent.Parse(hostile);
        Check(safe.Text.Contains("Welcome home") && safe.Text.Contains("مرحبا") && !safe.Text.Contains("evil") && !safe.Text.Contains("tracking"), "safe HTML keeps bilingual text and omits active and hidden branches");
        Check(safe.BlockedImages == 1 && safe.DisabledLinks == 1 && Flat(safe.Nodes).Count(x => x.Tag == "img") == 1 &&
            Flat(safe.Nodes).Where(x => x.Tag == "a").Single().Value == "https://example.org/hello", "only CID image references and eligible HTTPS links reach rendering");
        Check(new[] { "file:///C:/Windows", "data:text/html,bad", "javascript:bad()", "https://user:pass@host.invalid/", "https://localhost/", "https://127.0.0.1/", "http://test.invalid/", "https://a.invalid/\u202e" }.All(u => !SafeContent.Link(u, out _)), "URI policy rejects active, misleading and local destination forms");
        Check(FileSafety.FileName("../../bad:report") == "_.._bad_report" && FileSafety.FileName("CON.txt") == "_CON.txt" &&
            FileSafety.Blocked("budget.pdf.exe") && FileSafety.Blocked("doc\u202etxt") && FileSafety.Blocked("photo.jpg", "MZx"u8.ToArray()), "filenames, device names, bidi overrides and executable signatures");
        var path = Path.Combine(Root, "document.txt");
        FileSafety.Download(path, "invoice"u8.ToArray());
        Check(File.ReadAllText(path) == "invoice" && File.ReadAllText(path + ":Zone.Identifier").Contains("ZoneId=3"), "download content and Mark of the Web");
        FileSafety.Download(path, "replaced"u8.ToArray());
        Check(Throws<UserProblem>(() => FileSafety.Download(path, "MZbad"u8.ToArray())) && File.ReadAllText(path) == "replaced" &&
            File.ReadAllText(path + ":Zone.Identifier").Contains("ZoneId=3") && !Directory.EnumerateFiles(Root, "*.part").Any(),
            "download replacement is marked and a blocked overwrite preserves the previous file");
        Check(Throws<UserProblem>(() => FileSafety.Download(path + ":anything", [])) &&
            Throws<UserProblem>(() => FileSafety.Download("//server/share/doc.txt", [])) && FileSafety.Blocked("system.searchconnector-ms") &&
            FileSafety.Blocked("doc.txt.unsafe"), "reject alternate streams, network destinations and Windows shell file types");
        Check(!SafeContent.Link("https://metadata.local./", out _) && !SafeContent.Link("https://host.localhost./", out _) &&
            !SafeContent.Plain("visible\u202e").Text.Contains('\u202e'), "trailing dot local URLs and plain text bidi override");
        Check(SafeContent.Parse(string.Concat(Enumerable.Repeat("<span>", 50001)), "short version") is { Truncated: true, Text: "short version" },
            "excessive markup uses bounded plaintext fallback before DOM construction");
        var a = new Account { Provider = Provider.Imap, Email = "tester@example.invalid", Aliases = ["alias@example.invalid"], Display = "Tester" };
        var d = new Composition
        {
            Account = a.Id,
            From = a.Aliases[0],
            Subject = "Arabic العربية · 9",
            To = "Mira <mira@example.invalid>; Ravi <ravi@example.invalid>",
            Cc = "cc@example.invalid",
            Bcc = "secret@example.invalid",
            Plain = "draft plain",
            Html = "<p>Hi <strong>Olivia</strong>.</p>",
            ReadReceipt = true,
            DeliveryReceipt = true,
            Files = [new FilePart("brief.txt", "text/plain", "notes"u8.ToArray()), new FilePart("img.png", "image/png", [1, 2, 3], "graphic@lockedin.local", true)]
        };
        using var mime = MailCodec.Build(d, a);
        byte[] raw = MailCodec.Bytes(mime);
        var parsed = MailCodec.Parse(raw);
        Check(parsed.Summary.Address == a.Aliases[0] && parsed.Summary.Subject == d.Subject && mime.To.Count == 2 && parsed.Body.Text == "Hi Olivia.", "MIME alias, multilingual subject, semicolon recipients and HTML");
        Check(parsed.Files.Count == 2 && parsed.Files.Single(x => x.Inline).ContentId == "graphic@lockedin.local" &&
            Encoding.UTF8.GetString(parsed.Files.Single(x => !x.Inline).Data) == "notes", "attachment bytes and inline content ID preserved");
        using var copy = MailCodec.Load(raw);
        using var wire = MailCodec.Load(MailCodec.Bytes(mime, false));
        Check(copy.Bcc.Count == 1 && wire.Bcc.Count == 0 && copy.Headers.Contains("Disposition-Notification-To") && copy.Headers.Contains("Return-Receipt-To"), "Bcc control and receipt request headers");
        Check(Throws<UserProblem>(() => MailCodec.Build(d with { From = "other@example.invalid" }, a)) && Throws<UserProblem>(() => MailCodec.Recipients("x@y.invalid\r\nBcc: other@example.invalid")), "reject unauthorized identity and recipient header injection");
        var reply = MailCodec.Respond(parsed, a, 2, true);
        var forward = MailCodec.Respond(parsed, a, 3, true);
        var toGuest = MailCodec.Respond(parsed with
        {
            Summary = parsed.Summary with
            {
                Folder = Folders.Sent
            }
        }, a, 1, false);
        Check(toGuest.To.Contains("mira@") && !toGuest.To.Contains("secret@") && !toGuest.To.Contains("alias@"), "replying from Sent addresses the original visible recipients");
        Check(reply.ReplyId == mime.MessageId && reply.References.Contains(mime.MessageId) && reply.Cc.Contains("cc@") && !reply.Cc.Contains("secret@") && !reply.Files.Any(), "reply-all headers and Bcc isolation");
        Check(forward.Files.Count == 1 && forward.Subject.StartsWith("Fw:") && forward.To == "" && forward.Plain.Contains("Olivia"), "forward includes regular attachments and quotation");
        var promo = MailCodec.Parse(Message("Promotion", "offer", "<p>Actual offer</p>", "List-Unsubscribe: <mailto:stop@example.invalid>\r\n"));
        var p = new Preferences();
        SyncBatch.SortNew(p, promo.Summary, promo.Newsletter);
        Check(promo.Summary.Other && promo.Summary.Folder == Folders.Inbox, "genuine newsletters stay in the inbox");
        p.Block.Add("@example.invalid");
        var sample = promo.Summary with
        {
            Other = false
        };
        SyncBatch.SortNew(p, sample, false);
        Check(sample.Folder == Folders.Junk, "explicit domain block routes to junk");
        p.Safe.Add("sender@example.invalid");
        p.Rules.Add(new Rule("r", "test", Ids.All, "@example.invalid", "Promotion", Folders.Archive, "Red", true, true));
        sample.Folder = Folders.Inbox;
        SyncBatch.SortNew(p, sample, false);
        Check(sample is { Folder: Folders.Archive, Category: "Red", Read: true, Flag: true }, "safe exact sender overrides domain block and honors local rule");
        using var db = new Vault(Path.Combine(Root, "draft"));
        db.SaveAccount(a, new Credentials("test"));
        var key = MailCodec.SaveDraft(db, d);
        var edit = db.Draft(key)!;
        edit.Plain = "changed";
        var same = MailCodec.SaveDraft(db, edit, key, Words.Now + 3600);
        Check(same == key && !db.HasDue() && db.CancelSend(same) && db.Draft(same) is { Plain: "changed", Files.Count: 2 }, "draft edit, future send and undo retain attachments");
    }
}
