using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenMcdf;
using LockedIn;

namespace LockedIn.Tests;

internal static partial class Program
{
    static void ImportTests()
    {
        using var db = new Vault(Path.Combine(Root, "imports"));
        string eml = Path.Combine(Root, "mail.eml"), msg = Path.Combine(Root, "mail.msg");
        File.WriteAllBytes(eml, Message("Original email"));
        using (var root = RootStorage.Create(msg))
        {
            void Write(Storage store, string key, byte[] data)
            {
                using var s = store.CreateStream("__substg1.0_" + key);
                s.Write(data);
            }
            Write(root, "0037001F", Encoding.Unicode.GetBytes("MSG subject"));
            Write(root, "1000001F", Encoding.Unicode.GetBytes("MSG plain text"));
            Write(root, "0C1A001F", Encoding.Unicode.GetBytes("Rosa"));
            Write(root, "5D01001F", Encoding.Unicode.GetBytes("rosa@example.invalid"));
            Write(root, "1035001F", Encoding.Unicode.GetBytes("<converted@example.invalid>"));
            for (int index = 1; index <= 4; index++)
            {
                var rec = root.CreateStorage("__recip_version1.0_#" + (index - 1).ToString("X8"));
                Write(rec, "39FE001F", Encoding.Unicode.GetBytes("guest" + index + "@example.invalid"));
                using var props = rec.CreateStream("__properties_version1.0");
                var data = new byte[24];
                BitConverter.GetBytes(0x0C150003).CopyTo(data, 8);
                BitConverter.GetBytes(index).CopyTo(data, 16);
                props.Write(data);
            }
            var file = root.CreateStorage("__attach_version1.0_#00000000");
            Write(file, "3707001F", Encoding.Unicode.GetBytes("test.txt"));
            Write(file, "37010102", Encoding.UTF8.GetBytes("sample bytes"));
        }
        var result = Importer.Files(db, [eml, eml, msg], CancellationToken.None);
        Check(result is { Added: 2, Duplicates: 1, Skipped: 0 } && db.Raw(db.List(new(Search: "Original")).Single().Id)!.AsSpan().SequenceEqual(File.ReadAllBytes(eml)), "EML import preserves original bytes and deduplicates local files");
        var parsed = MailCodec.Parse(db.Raw(result.Last)!);
        Check(parsed.Summary.Subject == "MSG subject" && parsed.Summary.Address == "rosa@example.invalid" && parsed.Body.Text.Trim() == "MSG plain text" && parsed.Files.Single().Data.AsSpan().SequenceEqual("sample bytes"u8), "MSG compound file conversion, text, sender and attachment");
        using (var converted = MailCodec.Load(db.Raw(result.Last)!))
        {
            var response = MailCodec.Respond(parsed, null, 2, false);
            Check(converted.To.Count == 1 && parsed.To.Contains("guest1@") && parsed.Cc.Contains("guest2@") &&
                converted.Bcc.Count == 1 && converted.Bcc.ToString().Contains("guest3@") && !response.Cc.Contains("guest3@") &&
                !response.Cc.Contains("guest4@") && response.ReplyId == "converted@example.invalid",
                "MSG recipient table preserves To, Cc and Bcc, omits blind and unknown types from reply-all");
        }
        var pst = Path.GetFullPath(".tools/Apache-test.pst");
        if (File.Exists(pst))
        {
            var original = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(pst));
            if (Convert.ToHexString(original) != "F2A6B1D2CAD00F574E3D1C1211C4B1C854D6526CAEA77213ADC3DA92B7813AE3")
                throw new FormatException();
            var archive = Importer.Files(db, [pst], CancellationToken.None);
            Console.WriteLine($"PST {archive.Added} messages, {archive.Skipped} skipped. " + string.Join(";", archive.Errors));
            Check(archive.Added > 0 && archive.Folder.StartsWith("PST/") &&
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(pst)).AsSpan().SequenceEqual(original), "Apache Tika PST fixture imports locally without altering source");
        }
        else
            Console.WriteLine("SKIP optional external Apache Tika PST fixture");
    }
}
