using System;
using System.Diagnostics;
using MailKit;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace LockedIn.Tests;

internal static partial class Program
{
    // The pre-migration IMAP audit built four string sets from the UID inventory.
    // Keep that algorithm here for cross-version comparisons on identical data.
    static (byte[] State, byte[] Missing) OriginalInventory(uint validity, string[] local, uint[] all, uint[] unread, uint[] flags)
    {
        string Key(uint id) => ProtocolMail.UidKey(validity, id);
        var exists = all.Select(Key).ToHashSet(StringComparer.Ordinal);
        var seen = local.ToHashSet(StringComparer.Ordinal);
        var pending = unread.Select(Key).ToHashSet(StringComparer.Ordinal);
        var marked = flags.Select(Key).ToHashSet(StringComparer.Ordinal);
        return (local.Select(id => (byte)(!exists.Contains(id) ? 0 : 1 | (pending.Contains(id) ? 2 : 0) | (marked.Contains(id) ? 4 : 0))).ToArray(),
            all.Select(id => (byte)(seen.Contains(Key(id)) ? 0 : 1)).ToArray());
    }
    static readonly Regex HtmlSpaces = new(@"[\r\n\t ]+", RegexOptions.NonBacktracking);
    static string OriginalHtml(string text, bool pre = false) =>
        new string((pre ? text : HtmlSpaces.Replace(text, " ")).Where(c => !Words.IsDirectionControl(c)).ToArray());
    static string OriginalHeader(string? text, int limit = 500) => string.IsNullOrEmpty(text) ? "" : new string(text.Take(limit).Where(c => !char.IsControl(c) && !Words.IsDirectionControl(c)).ToArray()).Trim();
    static string OriginalPreview(string text) => OriginalHeader(Regex.Replace(text[..Math.Min(720, text.Length)], @"\s+", " "), 285);

    static UniqueId[] Uids(uint[] ids) => ids.Select(id => new UniqueId(id)).ToArray();
    static void ProfileMail()
    {
        string line = "Follow up on   invoices · مراجعة الفواتير\tand send the summary 🚀";
        string header = "From: Sender <sender@example.invalid>\r\nTo: Reader <reader@example.invalid>\r\n"
            + "Subject: Quarterly report\r\nDate: Sun, 27 Dec 2026 12:00:00 +0000\r\n"
            + "Message-ID: <bench@example.invalid>\r\nMIME-Version: 1.0\r\n";
        var plain = System.Text.Encoding.UTF8.GetBytes(header + "Content-Type: text/plain; charset=utf-8\r\n\r\n" +
            string.Join("\r\n", Enumerable.Repeat(line, 24)));
        var html = System.Text.Encoding.UTF8.GetBytes(header + "Content-Type: text/html; charset=utf-8\r\n\r\n" +
            string.Concat(Enumerable.Repeat("<p><strong>" + line + "</strong>  " + line + "</p>", 12)));
        Run((RustCore.Enabled ? "hybrid" : "managed") + " MIME 512", () =>
        {
            int sum = 0;
            for (int i = 0; i < 512; i++)
            {
                var mail = MailCodec.Parse(i % 2 == 0 ? plain : html, false);
                sum += mail.Body.Text.Length + mail.Summary.Preview.Length + mail.Summary.Subject.Length;
            }
            return sum;
        });
    }
    static void Run(string name, Func<int> workload)
    {
        for (int i = 0; i < 3; i++)
            GC.KeepAlive(workload());
        var times = new double[9];
        var allocated = new long[9];
        int sum = 0;
        for (int i = 0; i < times.Length; i++)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            sum ^= workload();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            allocated[i] = GC.GetAllocatedBytesForCurrentThread() - bytes;
        }
        Console.WriteLine(FormattableString.Invariant($"PROFILE {name}  {times.Order().ElementAt(4):F3} ms  {allocated.Order().ElementAt(4)} managed bytes  checksum {sum}"));
    }
    static void Profile()
    {
        const uint validity = 123456;
        var all = Enumerable.Range(1, 100000).Select(i => (uint)i).ToArray();
        var local = all.Reverse().Select(i => ProtocolMail.UidKey(i % 83 == 0 ? 12 : validity, i)).ToArray();
        var unread = all.Where(i => i % 3 == 0).ToArray();
        var flagged = all.Where(i => i % 29 == 0).ToArray();
        var subjects = Enumerable.Range(0, 1024).Select(i => $" Re: طلب تقرير  •   Quarterly update {i}\u200E\r\n").ToArray();
        var fragments = subjects.Select(x => string.Concat(Enumerable.Repeat(x, 4))).ToArray();
        var bodies = subjects.Select(x => string.Concat(Enumerable.Repeat(x, 19))).ToArray();
        int Text(string[] source, Func<string, string> apply)
        {
            int sum = 0;
            for (int i = 0; i < 4; i++)
            foreach (var text in source)
                sum += apply(text).Length;
            return sum;
        }
        static int Audit((byte[] State, byte[] Missing) plan) => plan.State.Sum(x => (int)x) + plan.Missing.Sum(x => (int)x);
        Run("original headers 4096", () => Text(subjects, x => OriginalHeader(x)));
        Run("original HTML leaves 4096", () => Text(fragments, x => OriginalHtml(x)));
        Run("original previews 4096", () => Text(bodies, OriginalPreview));
        var cached = local.Select((x, i) => new CachedUid(i, x, false, false)).ToArray();
        var remote = Uids(all);
        var unseen = Uids(unread);
        var stars = Uids(flagged);
        Run("original IMAP UIDs 100000", () => Audit(OriginalInventory(validity, local, all, unread, flagged)));
        Run("hybrid headers 4096", () => Text(subjects, x => Words.Clean(x)));
        Run("hybrid HTML leaves 4096", () => Text(fragments, x => SafeContent.NormalizeText(x, false)));
        Run("hybrid previews 4096", () => Text(bodies, MailCodec.Preview));
        Run("hybrid IMAP UIDs 100000", () =>
        {
            var plan = ImapInventory.Compare(validity, cached, remote, unseen, stars);
            if (!plan.Native)
                throw new Exception("Native plan not used");
            return plan.Results.Sum(x => (int)x);
        });
    }
}
