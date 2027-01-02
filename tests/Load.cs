using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text;
using LockedIn;
namespace LockedIn.Tests;

internal static partial class Program
{
    static partial void LoadTests()
    {
        const int total = 100000, step = 500;
        var dir = Path.Combine(Root, "scale");
        string path;
        using (var db = new Vault(dir))
        {
            path = db.FilePath;
            var timer = Stopwatch.StartNew();
            var startTime = DateTimeOffset.UtcNow;
            for (int n = 0; n < total; n += step)
            {
                db.Atomic(() =>
                {
                    for (int i = n; i < n + step; i++)
                    {
                        var m = new Letter
                        {
                            Sender = "Local test " + (i % 250),
                            Address = "tester" + (i % 250) + "@example.invalid",
                            MessageId = i + "@example.invalid",
                            Subject = "Review notes " + (i % 700),
                            Date = startTime.AddMinutes(-i),
                            Read = i % 2 == 0,
                            Thread = "test" + (i / 3),
                            Preview = "A synthetic test memo for indexed local search."
                        };
                        var text = m.Preview + (i % 500 == 0 ? " unique-keyword Q4 ميزانية" : "");
                        db.Store(m, text, Encoding.UTF8.GetBytes($"Subject: {m.Subject}\r\nMessage-ID: <{m.MessageId}>\r\n\r\n{text}"));
                    }
                });
            }
            Console.WriteLine("BENCH insert 100000 small MIME: " + timer.ElapsedMilliseconds + " ms, file " + new FileInfo(path).Length + " bytes");
        }
        var sw = Stopwatch.StartNew();
        using var clean = new Vault(dir);
        Console.WriteLine("BENCH encrypted reopen: " + sw.ElapsedMilliseconds + " ms");
        void Run(string name, Func<bool> op)
        {
            var measures = new double[5];
            for (int i = 0; i < measures.Length; i++)
            {
                sw.Restart();
                if (!op())
                    throw new Exception("Wrong result " + name);
                measures[i] = Math.Round(sw.Elapsed.TotalMilliseconds, 3);
            }
            Console.WriteLine("BENCH " + name + " ms, first: " + measures[0] + ", median: " + measures.Order().ElementAt(2) + ", max: " + measures.Max());
        }
        Run("inbox page 150", () => clean.List(new()).Count == 150);
        Run("sender cards", () => clean.SenderHistory(new Letter(), "tester25@example.invalid", 4).Count == 4);
        Run("inbox with threads", () => clean.List(new(Threads: true))[0].GroupSize == 3);
        Run("focused with threads", () => clean.List(new(Other: false, Threads: true))[0].GroupSize == 3);
        Run("individual account with threads", () => clean.List(new(Ids.Local, Threads: true))[0].GroupSize == 3);
        Run("deep page", () => clean.List(new(Offset: 99850))[149].Subject == "Review notes " + (99999 % 700));
        var previousPage = clean.List(new(Offset: 99700))[^1];
        Run("deep page by last row", () => clean.List(new(), previousPage)[149].Subject == "Review notes " + (99999 % 700));
        var threadPage = new MailQuery(Threads: true, Offset: 33000);
        var threadAnchor = clean.List(threadPage with { Limit = 1, Offset = 32999 }).Single();
        var target = clean.List(threadPage).Select(x => x.Id).ToArray();
        Run("deep conversation page by offset", () => clean.List(threadPage).Select(x => x.Id).SequenceEqual(target));
        Run("deep conversation page by last row", () =>
            clean.List(threadPage with { Offset = 0 }, threadAnchor).Select(x => x.Id).SequenceEqual(target));
        Run("FTS English + Arabic", () => clean.List(new(Search: "unique-keyword ميزانية", Limit: 300)).Count == 200);
        Run("unified unread counts", () => clean.Counts()[(Ids.All, Folders.Inbox)] == 50000);
        Run("sender suggestions", () => clean.Addresses("tester12").Count > 0);
        Console.WriteLine("BENCH test process peak working set " + Process.GetCurrentProcess().PeakWorkingSet64 + " bytes");
        sw.Restart();
        var selected = clean.MatchingSelection(new(Threads: true));
        var selectMs = sw.ElapsedMilliseconds;
        sw.Restart();
        clean.MarkSelection(selected.Ids, true);
        var markMs = sw.ElapsedMilliseconds;
        Console.WriteLine($"BENCH 100000 local selection {selectMs} ms, bulk mark {markMs} ms");
        Check(selected.Ids.Count == total && clean.Value<long>("SELECT COUNT(*) FROM letters WHERE seen=1") == total &&
            clean.Value<long>("SELECT COUNT(*) FROM pending") == 0, "100,000-message grouped selection marks cached mail without a server queue");
        Check(clean.Value<long>("SELECT COUNT(*) FROM letters") == total && clean.Value<string>("PRAGMA quick_check") == "ok", "100,000-message encrypted cache and index integrity");
    }
}
