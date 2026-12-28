using System;
using System.Linq;
using System.Threading.Tasks;
using MailKit;

namespace LockedIn.Tests;

internal static partial class Program
{
    static void CoreParity()
    {
        static void Verify(string s, int limit)
        {
            if (Words.Clean(s, limit) != OriginalHeader(s, limit) ||
               MailCodec.Preview(s) != OriginalPreview(s) ||
               SafeContent.NormalizeText(s, false) != OriginalHtml(s) ||
               SafeContent.NormalizeText(s, true) != OriginalHtml(s, true))
                throw new InvalidOperationException($"Text mismatch, length {s.Length}, limit {limit}");
        }
        Verify("", 0);
        Verify(" \u200e\t \u2069\u202a \u2028\u0085\r\n ", -1);
        Verify("عرض المرفقات · 行李 🧑🏽‍🚀\u0000:\ud800\t\udc00", 120);
        foreach (int n in new[] { 1, 283, 284, 285, 286, 719, 720, 721, 767, 768, 769, 4095 })
            Verify(new string('x', n) + "\u2066 \t\u200e🎯", n + 4);
        Check(Words.Clean(null) == "" && Words.Clean("test", -2) == "", "UTF-16 limits, directional controls, surrogates and preview cut-offs");
        // Cover every code unit in short blocks so each is also tested in the preview path.
        for (int offset = 0; offset <= 65535; offset += 128)
        {
            var sample = new string(Enumerable.Range(offset, 128).Select(i => (char)i).ToArray());
            Verify(sample, 128);
        }
        Check(true, "all 65536 UTF-16 code units match the original header, HTML, literal and preview rules");
        var random = new Random(4201);
        const string alphabet = " \u0000\u0001\u200e\u200f\u202e\u2066\ud834\udd1e\t\f\n\r\u00a0\u0085 #سلام!✅\u3000漢aZ@.";
        var samples = new string[700];
        for (int i = 0; i < samples.Length; i++)
        {
            int size = random.Next(0, 2050);
            samples[i] = new string(Enumerable.Range(0, size).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
        }
        Parallel.For(0, samples.Length, i => Verify(samples[i], i % 501));
        Check(true, "concurrent randomized text normalization matches C# with stack and pooled buffers");
        if (RustCore.Enabled)
        {
            var longText = new string('z', 1_999_999) + "\u202e";
            Check(RustCore.Text(longText, longText.Length, RustCore.TextMode.Literal) == longText[..^1] &&
                  RustCore.Text(longText, longText.Length + 1, RustCore.TextMode.Html) == null &&
                  RustCore.Text("a", 1, (RustCore.TextMode)100) == null,
                  "Rust bridge handles the maximum message display length and rejects invalid arguments");
            byte[] sentinel = [99];
            Check(!RustCore.TryInventory([1UL << 32], 1, 1, 0, sentinel) && sentinel[0] == 99 &&
                  !RustCore.TryInventory([0UL], 0, 1, 0, sentinel) && sentinel[0] == 99,
                  "invalid IMAP dimensions and zero server UIDs rejected before applying a plan");
        }
        const uint validity = 229;
        void Compare(string[] local, uint[] server, uint[] unread, uint[] flags)
        {
            var baseline = OriginalInventory(validity, local, server, unread, flags);
            var rows = local.Select((x, i) => new CachedUid(i, x, false, false)).ToArray();
            var next = ImapInventory.Compare(validity, rows, Uids(server), Uids(unread), Uids(flags));
            if (next.Native != (RustCore.Enabled && local.Length + server.Length > 0) ||
               !baseline.State.SequenceEqual(next.Results.Take(local.Length)) ||
               !baseline.Missing.SequenceEqual(next.Results.Skip(local.Length)))
                throw new InvalidOperationException("IMAP plan mismatch");
        }
        Compare([], [], [], []);
        Compare(["229:1", "229:2", "229:10", "229:012", "229:1\0", "228:2", "229:4294967295", "bad"],
            [uint.MaxValue, 12, 1, 1, 2], [2, 2], [1, 12]);
        Compare(["229:13", "229:89"], [], [89], []);
        Compare([], [1, 2], [2], [1]);
        for (int i = 0; i < 350; i++)
        {
            uint[] Ids() => Enumerable.Range(0, random.Next(0, 230)).Select(_ => (uint)random.Next(1, 320)).ToArray();
            var keys = Ids().Select(x => ProtocolMail.UidKey(random.Next(10) == 1 ? 1 : validity, x)).ToArray();
            Compare(keys, Ids(), Ids(), Ids());
        }
        Check(true, "IMAP comparison matches string sets across stale UIDVALIDITY, unsorted and duplicate IDs, empty sets and randomized snapshots");
        var ids = Enumerable.Range(1, 100000).Select(i => (uint)i).ToArray();
        Compare(ids.Reverse().Select(i => ProtocolMail.UidKey(i % 83 == 0 ? 12 : validity, i)).ToArray(), ids,
            ids.Where(x => x % 3 == 0).ToArray(), ids.Where(x => x % 29 == 0).ToArray());
        Check(true, "100000 IMAP rows have identical missing, stale, read and flag results");
    }
}
