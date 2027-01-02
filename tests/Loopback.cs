using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Pop3;
using MailKit.Net.Smtp;
using MimeKit;

namespace LockedIn.Tests;

internal static partial class Program
{
    // This peer never listens on an external interface and never changes Windows trust.
    sealed class Peer(X509Certificate2 certificate, CancellationToken ct)
    {
        internal readonly List<string> Commands = [];
        internal readonly List<string> Data = [];
        internal int Transfers;
        internal bool Historical;
        Stream stream = Stream.Null;
        public MailService Client(Type service)
        {
            MailService client = service == typeof(SmtpClient) ? new SmtpClient() :
                service == typeof(ImapClient) ? new ImapClient() : new Pop3Client();
            client.ServerCertificateValidationCallback = (_, presented, _, errors) =>
                presented != null && errors == SslPolicyErrors.RemoteCertificateChainErrors &&
                presented.GetRawCertData().AsSpan().SequenceEqual(certificate.RawData);
            return client;
        }
        async Task Tls()
        {
            var tls = new SslStream(stream, false);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                EnabledSslProtocols = SslProtocols.Tls12,
                ClientCertificateRequired = false
            }, ct);
            stream = tls;
        }
        // Line-at-a-time reads let this test peer switch to TLS without buffering a ClientHello.
        async Task<string> Line()
        {
            var one = new byte[1];
            var b = new List<byte>();
            while (b.Count < 2048)
            {
                if (await stream.ReadAsync(one, ct) != 1)
                    throw new EndOfStreamException();
                if (one[0] == 10)
                    return Encoding.UTF8.GetString(b.ToArray()).TrimEnd('\r');
                b.Add(one[0]);
            }
            throw new FormatException("Long protocol line");
        }
        async Task Send(string line) => await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), ct);
        internal async Task Run(Func<int, Task> client, Func<Task> dialogue, bool implicitTls = true, bool clientAbort = false)
        {
            Commands.Clear();
            Data.Clear();
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            async Task Serve()
            {
                using var socket = await listener.AcceptTcpClientAsync(ct);
                socket.NoDelay = true;
                stream = socket.GetStream();
                try
                {
                    if (implicitTls)
                        await Tls();
                    await dialogue();
                }
                catch (Exception e) when (clientAbort && e is IOException or AuthenticationException) { }
                finally { socket.Close(); stream.Dispose(); }
            }
            var server = Serve();
            try
            {
                await client(port);
            }
            finally { await server; }
        }
        internal async Task Smtp()
        {
            await Send("220 loopback.test ESMTP");
            bool tls = false;
            while (true)
            {
                string line = await Line();
                string command = line.Split(' ')[0];
                Commands.Add(command == "AUTH" ? "AUTH" : line);
                switch (command)
                {
                    case "EHLO":
                        await Send(tls ? "250-loopback.test\r\n250-AUTH PLAIN\r\n250 DSN" : "250-loopback.test\r\n250 STARTTLS");
                        break;
                    case "STARTTLS":
                        await Send("220 Ready for TLS");
                        await Tls();
                        tls = true;
                        break;
                    case "AUTH" when tls:
                        if (!line.StartsWith("AUTH PLAIN "))
                            throw new Exception("Unexpected SMTP mechanism");
                        await Send("235 2.7.0 OK");
                        break;
                    case "MAIL" or "RCPT" when tls:
                        await Send("250 2.1.0 OK");
                        break;
                    case "DATA" when tls:
                        await Send("354 End with dot");
                        while (true)
                        {
                            var text = await Line();
                            if (text == ".")
                                break;
                            Data.Add(text);
                        }
                        Transfers++;
                        await Send("250 Queued locally");
                        break;
                    case "QUIT":
                        await Send("221 Bye");
                        return;
                    default:
                        throw new Exception("Unhandled SMTP verb " + command);
                }
            }
        }
        internal async Task Pop()
        {
            await Send("+OK loopback.test");
            while (true)
            {
                var line = await Line();
                string cmd = line.Split(' ')[0];
                Commands.Add(cmd);
                switch (cmd)
                {
                    case "CAPA":
                        await Send("+OK\r\nUSER\r\nUIDL\r\nTOP\r\n.");
                        break;
                    case "USER" or "PASS":
                        await Send("+OK");
                        break;
                    case "STAT":
                        await Send("+OK 1 500");
                        break;
                    case "UIDL":
                        await Send(line == "UIDL" ? "+OK\r\n1 abc-1\r\n." : "+OK 1 abc-1");
                        break;
                    case "LIST":
                        await Send("+OK 1 500");
                        break;
                    case "RETR":
                        Transfers++;
                        await Send("+OK\r\n" + Encoding.UTF8.GetString(Message("POP message", "pop")) + "\r\n.");
                        break;
                    case "QUIT":
                        await Send("+OK");
                        return;
                    default:
                        throw new Exception("Unhandled POP verb " + cmd);
                }
            }
        }
        internal bool UidPlus = true;
        internal bool Malformed;
        internal bool Moved;
        internal bool Flagged;
        internal async Task Imap()
        {
            var capabilities = "IMAP4rev1 NAMESPACE MOVE" + (UidPlus ? " UIDPLUS" : "");
            await Send("* OK [CAPABILITY " + capabilities + "] loopback.test");
            bool archive = false;
            while (true)
            {
                var line = await Line();
                var tag = line.Split(' ')[0];
                string command = line[(tag.Length + 1)..];
                string verb = command.Split(' ')[0];
                bool present = archive == Moved;
                string uid = archive ? "23" : "11";
                Commands.Add(verb == "LOGIN" ? "LOGIN" : command);
                switch (verb)
                {
                    case "CAPABILITY":
                        await Send("* CAPABILITY " + capabilities);
                        break;
                    case "LOGIN":
                        await Send(tag + " OK [CAPABILITY " + capabilities + "] authenticated");
                        continue;
                    case "NAMESPACE":
                        await Send("* NAMESPACE ((\"\" \"/\")) NIL NIL");
                        break;
                    case "LIST":
                        await Send("* LIST (\\HasNoChildren) \"/\" INBOX");
                        if (!command.EndsWith("INBOX", StringComparison.OrdinalIgnoreCase))
                            await Send("* LIST (\\HasNoChildren) \"/\" Archive");
                        break;
                    case "EXAMINE" or "SELECT":
                        archive = command.Contains("Archive");
                        await Send("* FLAGS (\\Seen \\Deleted \\Flagged)\r\n* " + (archive == Moved ? "1" : "0") + " EXISTS\r\n* 0 RECENT");
                        await Send("* OK [UIDVALIDITY " + (archive ? "9" : "5") + "] UIDs valid");
                        await Send("* OK [UIDNEXT " + (archive ? "24" : "12") + "] next");
                        await Send(tag + " OK [" + (verb == "EXAMINE" ? "READ-ONLY" : "READ-WRITE") + "] selected");
                        continue;
                    case "SEARCH" when command.StartsWith("SEARCH UID "):
                        await Send("* SEARCH" + (present ? " 1" : ""));
                        break;
                    case "UID" when command.StartsWith("UID SEARCH"):
                        bool found = present && (!command.EndsWith("FLAGGED") || Flagged) &&
                            (!Historical || !command.Contains("SINCE "));
                        await Send("* SEARCH" + (found ? " " + uid : ""));
                        break;
                    case "UID" when command.StartsWith("UID STORE"):
                        if (command.Contains("\\Flagged"))
                            Flagged = command.Contains("+FLAGS");
                        break;
                    case "MOVE":
                    case "UID" when command.StartsWith("UID MOVE"):
                        Moved = true;
                        if (UidPlus)
                            await Send("* OK [COPYUID 9 11 23] moved");
                        await Send("* 1 EXPUNGE");
                        break;
                    case "FETCH" or "UID" when command.Contains("FETCH"):
                        var body = Malformed ? "unreadable MIME" : Encoding.UTF8.GetString(Message("IMAP message", "imap"));
                        if (!present)
                            break;
                        if (command.Contains("BODY.PEEK["))
                        {
                            Transfers++;
                            await Send("* 1 FETCH (UID " + uid + " BODY[] {" + body.Length + "}\r\n" + body + ")");
                        }
                        else
                            await Send("* 1 FETCH (UID " + uid + " FLAGS (" + (Flagged ? "\\Flagged" : "") + ")" +
                                (Historical ? " INTERNALDATE \"01-Jan-2019 12:00:00 +0000\"" : "") + " RFC822.SIZE " + body.Length + ")");
                        break;
                    case "CLOSE" or "UNSELECT":
                        break;
                    case "LOGOUT":
                        await Send("* BYE\r\n" + tag + " OK logged out");
                        return;
                    default:
                        throw new Exception("Unhandled IMAP verb " + command);
                }
                await Send(tag + " OK done");
            }
        }
    }
    static async Task LoopbackTests()
    {
        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        csr.CertificateExtensions.Add(names.Build());
        using var temporary = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        // Windows Schannel needs a key handle from the current user provider. Import
        // without PersistKeySet so disposing the test certificate releases this key.
        using var cert = X509CertificateLoader.LoadPkcs12(temporary.Export(X509ContentType.Pfx), "");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        var peer = new Peer(cert, ct);
        var account = new Account
        {
            Email = "tester@example.invalid",
            Provider = Provider.Pop,
            InHost = "127.0.0.1",
            OutHost = "127.0.0.1",
            OutStartTls = true,
            User = "tester",
            SmtpUser = "tester"
        };
        var c = new Credentials("loopback");
        using var db = new Vault(Path.Combine(Root, "loopback"));
        db.SaveAccount(account, c);
        var batch = new SyncBatch(db, account, new Preferences());
        var refused = false;
        await peer.Run(async port =>
        {
            account.InPort = port;
            await using var mail = new ProtocolMail(batch, c);
            try
            {
                await mail.Pull(ct);
            }
            catch (MailKit.Security.SslHandshakeException) { refused = true; }
        }, peer.Pop, clientAbort: true);
        Check(refused && peer.Commands.Count == 0, "default transport refuses the untrusted loopback certificate before login");
        for (int i = 0; i < 2; i++)
        {
            await peer.Run(async port =>
            {
                account.InPort = port;
                await using var mail = new ProtocolMail(batch, c, peer.Client);
                await mail.Pull(ct);
            }, peer.Pop);
        }
        Check(peer.Transfers == 1 && db.List(new(account.Id)).Single().Subject == "POP message" &&
            !peer.Commands.Contains("DELE") && db.SeenPop(account.Id, "abc-1"), "POP3 over TLS, UIDL deduplication, leave mail on server");
        var draft = new Composition
        {
            Account = account.Id,
            From = account.Email,
            To = "to@example.invalid",
            Bcc = "private@example.invalid",
            Subject = "TLS test",
            Plain = "Local body",
            DeliveryReceipt = true
        };
        long id = MailCodec.SaveDraft(db, draft, 0, Words.Now - 1);
        await peer.Run(async port =>
        {
            account.OutPort = port;
            await using var mail = new ProtocolMail(batch, c, peer.Client);
            await MailSync.Deliver(batch, mail, ct);
        }, peer.Smtp, implicitTls: false);
        Check(db.LetterById(id)?.Folder == Folders.Sent && peer.Commands.IndexOf("AUTH") > peer.Commands.IndexOf("STARTTLS") &&
            peer.Commands.Count(x => x.StartsWith("RCPT") && x.Contains("NOTIFY=")) == 2, "SMTP STARTTLS precedes login and DSN covers both recipients");
        Check(peer.Commands.Any(x => x.StartsWith("RCPT") && x.Contains(draft.Bcc)) &&
            !peer.Data.Any(x => x.Contains(draft.Bcc)) && peer.Data.Contains("Local body"), "SMTP envelope includes Bcc while the transmitted MIME omits Bcc");
        var incomingTest = new Peer(cert, ct);
        var outgoingTest = new Peer(cert, ct);
        var personal = MainWindow.GmailMailbox("synthetic@gmail.com");
        var appPassword = MainWindow.GmailAppPassword("abcd efgh ijkl mnop");
        Check(personal.Provider == Provider.Imap && personal.InHost == "imap.gmail.com" && personal.InPort == 993 &&
            !personal.InStartTls && personal.OutHost == "smtp.gmail.com" && personal.OutPort == 587 &&
            personal.OutStartTls && personal.User == personal.Email && personal.SmtpUser == personal.Email &&
            appPassword.Password == "abcdefghijklmnop", "Gmail app password normalization and fixed TLS host pair");
        await incomingTest.Run(async imapPort =>
        {
            await outgoingTest.Run(async smtpPort =>
            {
                var local = personal with { InHost = "127.0.0.1", InPort = imapPort, OutHost = "127.0.0.1", OutPort = smtpPort };
                await using var check = new ProtocolMail(new SyncBatch(db, local, new Preferences()), appPassword, type =>
                    type == typeof(ImapClient) ? incomingTest.Client(type) : outgoingTest.Client(type));
                await check.Verify(ct);
            }, outgoingTest.Smtp, implicitTls: false);
        }, incomingTest.Imap);
        Check(incomingTest.Commands.Contains("LOGIN") && outgoingTest.Commands.Contains("AUTH") &&
            incomingTest.Transfers == 0 && outgoingTest.Transfers == 0 && !db.HasAccount(personal.Id),
            "Gmail-style connection checks both local TLS services before saving, without message transfers");
        var broken = account with
        {
            Id = Ids.New(),
            Provider = Provider.Imap
        };
        db.SaveAccount(broken, c);
        var brokenBatch = new SyncBatch(db, broken, new Preferences());
        peer = new Peer(cert, ct) { Malformed = true };
        await peer.Run(async port =>
        {
            broken.InPort = port;
            await using var mail = new ProtocolMail(brokenBatch, c, peer.Client);
            await mail.Pull(ct);
            await mail.Pull(ct);
            Check(peer.Transfers == 1 && brokenBatch.Issues.Count == 1 && db.List(new(broken.Id)).Count == 0,
                "invalid IMAP MIME is reported once without downloading it on every poll");
        }, peer.Imap);
        var historyAccount = account with { Id = Ids.New(), Provider = Provider.Imap };
        db.SaveAccount(historyAccount, c);
        var recent = new SyncBatch(db, historyAccount, new());
        peer = new Peer(cert, ct) { Historical = true };
        await peer.Run(async port =>
        {
            historyAccount.InPort = port;
            await using var mail = new ProtocolMail(recent, c, peer.Client);
            await mail.Pull(ct);
            Check(peer.Transfers == 0 && db.List(new(historyAccount.Id)).Count == 0 &&
                peer.Commands.Any(x => x.Contains("INTERNALDATE")) && peer.Commands.Any(x => x.Contains("SINCE ")),
                "IMAP skips historical bodies on first sync and limits its inventory to recent missing messages");
        }, peer.Imap);
        var browse = new SyncBatch(db, historyAccount, new()) { OlderFolder = Folders.Inbox, OlderBefore = recent.RecentSince };
        peer = new Peer(cert, ct) { Historical = true };
        await peer.Run(async port =>
        {
            historyAccount.InPort = port;
            await using var mail = new ProtocolMail(browse, c, peer.Client);
            await mail.Pull(ct);
            await mail.Pull(ct);
            Check(peer.Transfers == 1 && peer.Commands.Count(x => x.Contains("BEFORE ")) == 1 &&
                db.List(new(historyAccount.Id)).Single().Remote == "5:11" && browse.Added.Count == 0 &&
                !MailCache.CanExtend(db, historyAccount, Folders.Inbox),
                "IMAP scroll downloads the older body once and stops at the folder end");
            MailCache.CheckUidValidity(db, historyAccount.Id, Folders.Inbox, 6);
            Check(MailCache.CanExtend(db, historyAccount, Folders.Inbox),
                "a new UID validity epoch reopens IMAP paging without removing older cached mail");
        }, peer.Imap);
        foreach (bool uidPlus in new[] { true, false })
        {
            var a = account with
            {
                Id = Ids.New(),
                Provider = Provider.Imap
            };
            db.SaveAccount(a, c);
            var b = new SyncBatch(db, a, new Preferences());
            peer = new Peer(cert, ct) { UidPlus = uidPlus };
            await peer.Run(async port =>
            {
                a.InPort = port;
                await using var mail = new ProtocolMail(b, c, peer.Client);
                await mail.Pull(ct);
                await mail.Pull(ct);
                var incoming = db.List(new(a.Id)).Single();
                Check(incoming is { Subject: "IMAP message", Remote: "5:11" } && peer.Transfers == 1, "IMAP TLS fetch, flags and incremental recheck with UIDPLUS " + uidPlus);
                db.Modify(incoming.Id, Change.Flag, "1");
                db.Modify(incoming.Id, Change.Move, Folders.Archive);
                await MailSync.Flush(b, mail, ct);
                await mail.Pull(ct);
                var archive = db.List(new(a.Id, Folders.Archive));
                Check(peer.Flagged && peer.Moved && !db.PendingFor(incoming.Id) &&
                      archive is [{ Remote: "9:23", Flag: true }] && archive[0].Id == incoming.Id,
                    "IMAP STORE and MOVE preserve local identity with UIDPLUS " + uidPlus);
            }, peer.Imap);
        }
    }
}
