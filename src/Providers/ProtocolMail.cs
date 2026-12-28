using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Pop3;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using System.Security.Authentication;

namespace LockedIn;

public sealed partial class ProtocolMail(SyncBatch batch, Credentials secrets) : IMailTransport
{
    // Clients are short-lived. The integration tests supply preconfigured loopback clients.
    readonly Func<Type, MailService>? clients;
    internal ProtocolMail(SyncBatch batch, Credentials secrets, Func<Type, MailService> clients) : this(batch, secrets)
    {
        this.clients = clients;
    }
    Account A => batch.Account;
    Vault Db => batch.Db;
    ImapClient? imap;
    readonly Dictionary<string, IMailFolder> folders = new(StringComparer.OrdinalIgnoreCase);
    static SecureSocketOptions Tls(bool startTls) => startTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect;
    T Secure<T>() where T : MailService, new()
    {
        T c = clients == null ? new T() : (T)clients(typeof(T));
        c.Timeout = 45000;
        c.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        c.CheckCertificateRevocation = true;
        return c;
    }
    public async Task Verify(CancellationToken ct)
    {
        ProviderOptions.Validate(A, secrets, true);
        if (A.Provider == Provider.Pop)
        {
            using var pop = Secure<Pop3Client>();
            await PopConnect(pop, ct);
            if (!pop.SupportsUids)
                throw new UserProblem(L("The POP server must support UIDL to avoid duplicate downloads.", "يجب أن يدعم خادم POP ميزة UIDL لتجنب تكرار الرسائل."));
            await pop.DisconnectAsync(true, ct);
        }
        else
            await Connect(ct, false);
        using var smtp = Secure<SmtpClient>();
        await SmtpConnect(smtp, ct);
        await smtp.DisconnectAsync(true, ct);
    }
    async Task SmtpConnect(SmtpClient smtp, CancellationToken ct)
    {
        smtp.LocalDomain = "lockedin.local";
        await smtp.ConnectAsync(A.OutHost, A.OutPort, Tls(A.OutStartTls), ct);
        if (!smtp.IsSecure)
            throw new System.Security.Authentication.AuthenticationException();
        await smtp.AuthenticateAsync(A.SmtpUser, secrets.OutPassword.Length == 0 ? secrets.Password : secrets.OutPassword, ct);
    }
    async Task PopConnect(Pop3Client pop, CancellationToken ct)
    {
        await pop.ConnectAsync(A.InHost, A.InPort, Tls(A.InStartTls), ct);
        if (!pop.IsSecure)
            throw new System.Security.Authentication.AuthenticationException();
        await pop.AuthenticateAsync(A.User, secrets.Password, ct);
    }
    public async Task<Submission> Submit(MimeMessage message, Composition draft, byte[] mimeBytes, Action submitting, CancellationToken ct)
    {
        using var smtp = Secure<SmtpClient>();
        await SmtpConnect(smtp, ct);
        var request = new SmtpSendRequest(message);
        if (draft.DeliveryReceipt && smtp.Capabilities.Contains("DSN"))
        {
            request.DeliveryStatusNotificationType = DeliveryStatusNotificationType.HeadersOnly;
            request.DeliveryStatusNotifications = DeliveryStatusNotification.Success | DeliveryStatusNotification.Failure | DeliveryStatusNotification.Delay;
        }
        // The envelope (including blind recipients) is built from the complete message.
        // The DATA section must omit both kinds of blind recipient headers.
        var format = FormatOptions.Default.Clone();
        format.HiddenHeaders.Add(HeaderId.Bcc);
        format.HiddenHeaders.Add(HeaderId.ResentBcc);
        submitting();
        await smtp.SendAsync(format, request, ct);
        // A 2xx final DATA response is final. Never retry if QUIT or the optional Sent copy fails.
        try
        {
            await smtp.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        if (A.Provider == Provider.Imap && !A.OutHost.Equals("smtp.gmail.com", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await Connect(ct);
                if (folders.TryGetValue(Folders.Sent, out var sent))
                {
                    var uid = await sent.AppendAsync(new AppendRequest(message, MessageFlags.Seen), ct);
                    if (uid.HasValue)
                        return new(UidKey(sent.UidValidity, uid.Value.Id), sent.FullName);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return new(Warning: L("SMTP accepted the message. The Sent copy is local only.", "تم قبول الرسالة. النسخة المرسلة محلية فقط."));
            }
        }
        return new();
    }
    public async ValueTask DisposeAsync()
    {
        if (imap == null)
            return;
        try
        {
            using var timeout = new CancellationTokenSource(3000);
            if (imap.IsConnected)
                await imap.DisconnectAsync(true, timeout.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { imap.Dispose(); }
    }
    static async Task<byte[]> Limited(Stream stream, CancellationToken ct)
    {
        if (stream.CanSeek && stream.Length > FileSafety.MaxMessage)
            throw TooLarge();
        using var sink = new MemoryStream();
        byte[] buffer = new byte[65536];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) != 0)
        {
            if (n + sink.Length > FileSafety.MaxMessage)
                throw TooLarge();
            sink.Write(buffer, 0, n);
        }
        return sink.ToArray();
    }
    static UserProblem TooLarge() => new(L("Skipped a message larger than 48 MB. It remains on the server.", "تم تخطي رسالة أكبر من ٤٨ ميغابايت. ما زالت على الخادم."));
    async Task Pop(CancellationToken ct)
    {
        using var pop = Secure<Pop3Client>();
        await PopConnect(pop, ct);
        var uids = await pop.GetMessageUidsAsync(ct);
        var old = Db.Query("SELECT uid FROM popseen WHERE account=@0", r => r.GetString(0), A.Id).ToHashSet(StringComparer.Ordinal);
        int count = 0;
        for (int i = uids.Count - 1; i >= 0; i--)
        {
            await batch.CheckOutbox(this, ct);
            var uid = uids[i];
            if (old.Contains(uid))
                continue;
            if (count++ >= batch.Limit)
            {
                batch.More = true;
                break;
            }
            try
            {
                if (await pop.GetMessageSizeAsync(i, ct) > FileSafety.MaxMessage)
                    throw TooLarge();
                using var stream = await pop.GetStreamAsync(i, false, ct);
                var data = await Limited(stream, ct);
                Db.Atomic(() => { batch.Receive(data, Folders.Inbox, "POP", uid, false, false); Db.RememberPop(A.Id, uid); });
            }
            catch (Exception ex) when (ex is FormatException or UserProblem)
            {
                batch.Problem(ex);
                Db.RememberPop(A.Id, uid);
            }
        }
        // There is deliberately no POP delete command.
        await pop.DisconnectAsync(true, ct);
    }
    public async Task Pull(CancellationToken ct)
    {
        if (A.Provider == Provider.Pop)
            await Pop(ct);
        else
            await PullImap(ct);
    }
}
