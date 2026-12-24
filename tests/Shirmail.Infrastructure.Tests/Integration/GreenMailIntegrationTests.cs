// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Storage;
using Shirmail.Infrastructure.Tests.Storage;
using SpecialFolder = Shirmail.Domain.Mail.SpecialFolder;

namespace Shirmail.Infrastructure.Tests.Integration;

/// <summary>End-to-end checks against a real IMAP/SMTP server (GreenMail in Docker).</summary>
public sealed class GreenMailIntegrationTests(GreenMailFixture server) : IClassFixture<GreenMailFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly MailConnectionOptions Options = new() { ProbeTimeout = TimeSpan.FromSeconds(20) };

    private void RequireServer()
    {
        if (server.UnavailableReason is { } reason)
        {
            Assert.Skip(reason);
        }
    }

    private ServerEndpoint Imaps(string? pin = null) => new("localhost", server.ImapsPort, TransportSecurity.SslOnConnect, pin);

    private ServerEndpoint Smtps(string? pin = null) => new("localhost", server.SmtpsPort, TransportSecurity.SslOnConnect, pin);

    private static MailKitServerProbe Probe() => new(Options, NullLogger<MailKitServerProbe>.Instance);

    private static MailCredentials Credentials(string password = GreenMailFixture.Password) => new(GreenMailFixture.User, password);

    private async Task<string> PinAsync()
    {
        var rejected = await Probe().ProbeImapAsync(Imaps(), Credentials(), Ct);
        return rejected.RejectedCertificate!.Sha256Fingerprint;
    }

    [Fact]
    public async Task Self_signed_server_is_refused_until_its_exact_certificate_is_pinned()
    {
        RequireServer();
        var rejected = await Probe().ProbeImapAsync(Imaps(), Credentials(), Ct);
        Assert.Equal(ProbeOutcome.CertificateRejected, rejected.Outcome);
        Assert.Matches("^[0-9A-F]{64}$", rejected.RejectedCertificate!.Sha256Fingerprint);
        Assert.False(string.IsNullOrEmpty(rejected.RejectedCertificate.Subject));

        var pin = rejected.RejectedCertificate.Sha256Fingerprint;
        Assert.Equal(ProbeOutcome.Success, (await Probe().ProbeImapAsync(Imaps(pin), Credentials(), Ct)).Outcome);
        var smtpPin = (await Probe().ProbeSmtpAsync(Smtps(), Credentials(), Ct)).RejectedCertificate!.Sha256Fingerprint;
        Assert.Equal(ProbeOutcome.Success, (await Probe().ProbeSmtpAsync(Smtps(smtpPin), Credentials(), Ct)).Outcome);

        var wrongPin = new string('0', 64);
        Assert.Equal(ProbeOutcome.CertificateRejected, (await Probe().ProbeImapAsync(Imaps(wrongPin), Credentials(), Ct)).Outcome);
    }

    [Fact]
    public async Task Idle_reports_a_new_message_as_soon_as_it_is_delivered()
    {
        RequireServer();
        var pin = await PinAsync();
        var account = Account.Create(
            new ManualAccountSettings("Ada", GreenMailFixture.Address, GreenMailFixture.User, Imaps(pin), Smtps()),
            DateTimeOffset.UtcNow);
        await using var session = await new MailKitImapSessionFactory(Options, NullLogger<MailKitImapSessionFactory>.Instance)
            .OpenAsync(account, Credentials(), Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        var waiting = session.WaitForInboxChangeAsync(new InboxWatch(TimeSpan.FromMinutes(5)), timeout.Token);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        Assert.False(waiting.IsCompleted);
        await DeliverAsync(Plain($"Idle {Guid.NewGuid():N}", "Arrived while idle."));

        Assert.Equal(InboxChange.Changed, (await waiting).Change);
    }

    [Fact]
    public async Task Wrong_password_is_reported_as_authentication_failure()
    {
        RequireServer();
        var outcome = await Probe().ProbeImapAsync(Imaps(await PinAsync()), Credentials("wrong"), Ct);
        Assert.Equal(ProbeOutcome.AuthenticationFailed, outcome.Outcome);
    }

    [Fact]
    public async Task Real_messages_are_synchronized_read_as_safe_text_and_follow_server_changes()
    {
        RequireServer();
        var marker = Guid.NewGuid().ToString("N")[..8];
        await DeliverAsync(Plain($"Plain {marker}", "Bonjour Ada,\nLigne deux."));
        await DeliverAsync(Html($"Html {marker}", """<p>Hi <b>Ada</b></p><a href="https://evil.example/x">https://bank.example</a><script>alert(1)</script>"""));
        await DeliverAsync(WithAttachment($"Attachment {marker}"));

        await using var db = new TempDatabase();
        var pin = await PinAsync();
        var account = Account.Create(
            new ManualAccountSettings("Ada", GreenMailFixture.Address, GreenMailFixture.User, Imaps(pin), Smtps()),
            DateTimeOffset.UtcNow);
        await db.Accounts.AddAsync(account, Ct);
        var access = new MailAccess(db.Accounts, TestCredentials.For(new StaticVault(GreenMailFixture.Password)), new MailKitImapSessionFactory(Options, NullLogger<MailKitImapSessionFactory>.Instance), NullLogger<MailAccess>.Instance);
        var sync = new SynchronizeAccount(access, db.Mail, new OperationProcessor(access, db.Operations, db.Mail, NullLogger<OperationProcessor>.Instance), NullLogger<SynchronizeAccount>.Instance);
        var queries = new MailQueries(db.Mail, access);

        var report = await sync.ExecuteAsync(account.Id, null, Ct);
        Assert.True(report.Succeeded, report.ToString());

        var inbox = (await db.Mail.GetFoldersAsync(account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var mine = (await queries.GetMessagesAsync(inbox.Id, 0, 500, Ct)).Where(m => m.Subject.EndsWith(marker, StringComparison.Ordinal)).ToList();
        Assert.Equal(3, mine.Count);
        var plain = mine.Single(m => m.Subject.StartsWith("Plain", StringComparison.Ordinal));
        Assert.Equal("sender@example.org", plain.From!.Address);
        Assert.StartsWith("Bonjour Ada,", plain.Preview, StringComparison.Ordinal);
        Assert.True(mine.Single(m => m.Subject.StartsWith("Attachment", StringComparison.Ordinal)).HasAttachments);
        Assert.All(mine, m => Assert.True(m.IsUnread));

        // Single-part messages: the body only, never the headers (section 1, not the whole message).
        var plainContent = await queries.GetContentAsync(account.Id, plain.Key, Ct);
        Assert.Equal("Bonjour Ada,\nLigne deux.", plainContent.Content!.PlainText.Trim().ReplaceLineEndings("\n"));

        var html = await queries.GetContentAsync(account.Id, mine.Single(m => m.Subject.StartsWith("Html", StringComparison.Ordinal)).Key, Ct);
        Assert.Equal(ContentStatus.Loaded, html.Status);
        Assert.True(html.Content!.HadHtml);
        Assert.Contains("https://bank.example <https://evil.example/x>", html.Content.PlainText, StringComparison.Ordinal);
        Assert.Contains("<b>Ada</b>", html.Content.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("Return-Path", html.Content.Html!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("script", html.Content.Html!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alert", html.Content.PlainText, StringComparison.Ordinal);

        var attachment = await queries.GetContentAsync(account.Id, mine.Single(m => m.Subject.StartsWith("Attachment", StringComparison.Ordinal)).Key, Ct);
        var file = Assert.Single(attachment.Content!.Attachments);
        Assert.Equal("report.pdf", file.FileName);

        // Reading a message, whole or part by part, must not mark it as read on the server (BODY.PEEK):
        // the flags are read back from the server.
        Assert.True((await sync.ExecuteAsync(account.Id, null, Ct)).Succeeded);
        Assert.All(
            (await queries.GetMessagesAsync(inbox.Id, 0, 500, Ct)).Where(m => m.Subject.EndsWith(marker, StringComparison.Ordinal)),
            m => Assert.True(m.IsUnread, m.Subject));

        // Server-side changes by another client: flag one, expunge another.
        await ModifyOnServerAsync(pin, plain.Uid, mine.Single(m => m.Subject.StartsWith("Html", StringComparison.Ordinal)).Uid);
        await sync.ExecuteAsync(account.Id, null, Ct);
        var after = (await queries.GetMessagesAsync(inbox.Id, 0, 500, Ct)).Where(m => m.Subject.EndsWith(marker, StringComparison.Ordinal)).ToList();
        Assert.Equal(2, after.Count);
        Assert.True(after.Single(m => m.Key == plain.Key).IsFlagged);
        Assert.False(after.Single(m => m.Key == plain.Key).IsUnread);
    }

    [Fact]
    public async Task Flags_moves_and_deletion_reach_the_real_server()
    {
        RequireServer();
        var marker = Guid.NewGuid().ToString("N")[..8];
        await DeliverAsync(Plain($"Act {marker}", "Action test."));
        var pin = await PinAsync();
        var archiveName = "Archive" + marker;
        await CreateFolderAsync(pin, archiveName);

        await using var db = new TempDatabase();
        var account = Account.Create(new ManualAccountSettings("Ada", GreenMailFixture.Address, GreenMailFixture.User, Imaps(pin), Smtps()), DateTimeOffset.UtcNow);
        await db.Accounts.AddAsync(account, Ct);
        var access = new MailAccess(db.Accounts, TestCredentials.For(new StaticVault(GreenMailFixture.Password)), new MailKitImapSessionFactory(Options, NullLogger<MailKitImapSessionFactory>.Instance), NullLogger<MailAccess>.Instance);
        var processor = new OperationProcessor(access, db.Operations, db.Mail, NullLogger<OperationProcessor>.Instance);
        var sync = new SynchronizeAccount(access, db.Mail, processor, NullLogger<SynchronizeAccount>.Instance);
        var actions = new MessageActions(db.Mail, db.Operations, processor);
        await sync.ExecuteAsync(account.Id, null, Ct);

        var inbox = (await db.Mail.GetFoldersAsync(account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var message = (await db.Mail.GetMessagesAsync(inbox.Id, 0, 500, false, Ct)).Single(m => m.Subject == $"Act {marker}");

        Assert.Equal(ActionStatus.Applied, (await actions.MarkReadAsync(account.Id, [message.Key], true, Ct)).Status);
        Assert.Equal(ActionStatus.Applied, (await actions.SetFlaggedAsync(account.Id, [message.Key], true, Ct)).Status);
        await actions.WhenSentAsync(account.Id); // the server gets the changes in the background
        var flags = await ServerFlagsAsync(pin, "INBOX", message.Uid);
        Assert.True(flags.HasFlag(MailKit.MessageFlags.Seen));
        Assert.True(flags.HasFlag(MailKit.MessageFlags.Flagged));

        var archive = (await db.Mail.GetFoldersAsync(account.Id, Ct)).Single(f => f.Path == archiveName);
        Assert.Equal(ActionStatus.Applied, (await actions.MoveAsync(account.Id, [message.Key], archive.Id, Ct)).Status);
        await actions.WhenSentAsync(account.Id);
        Assert.Equal(1, await ServerCountAsync(pin, archiveName));

        await sync.ExecuteAsync(account.Id, archive.Id, Ct);
        var moved = (await db.Mail.GetMessagesAsync(archive.Id, 0, 10, false, Ct)).Single();
        Assert.True(moved.IsFlagged);

        // The account has no Trash folder: deleting is permanent and needs a confirmation.
        Assert.Equal(ActionStatus.ConfirmationRequired, (await actions.DeleteAsync(account.Id, [moved.Key], false, Ct)).Status);
        Assert.Equal(ActionStatus.Applied, (await actions.DeleteAsync(account.Id, [moved.Key], true, Ct)).Status);
        await actions.WhenSentAsync(account.Id);
        Assert.Equal(0, await ServerCountAsync(pin, archiveName));
    }

    [Fact]
    public async Task Composed_message_is_sent_over_smtps_received_and_archived_in_sent()
    {
        RequireServer();
        var marker = Guid.NewGuid().ToString("N")[..8];
        var imapPin = await PinAsync();
        var smtpPin = (await Probe().ProbeSmtpAsync(Smtps(), Credentials(), Ct)).RejectedCertificate!.Sha256Fingerprint;
        var sentName = "Sent";
        try
        {
            await CreateFolderAsync(imapPin, sentName);
        }
        catch (ImapCommandException)
        {
            // Already created by a previous test run in the same container.
        }

        var sentBefore = await ServerCountAsync(imapPin, sentName);
        await using var db = new TempDatabase();
        var account = Account.Create(new ManualAccountSettings("Ada", GreenMailFixture.Address, GreenMailFixture.User, Imaps(imapPin), Smtps(smtpPin)), DateTimeOffset.UtcNow);
        await db.Accounts.AddAsync(account, Ct);
        var vault = new StaticVault(GreenMailFixture.Password);
        var access = new MailAccess(db.Accounts, TestCredentials.For(vault), new MailKitImapSessionFactory(Options, NullLogger<MailKitImapSessionFactory>.Instance), NullLogger<MailAccess>.Instance);
        var operations = new OperationProcessor(access, db.Operations, db.Mail, NullLogger<OperationProcessor>.Instance);
        var sync = new SynchronizeAccount(access, db.Mail, operations, NullLogger<SynchronizeAccount>.Instance);
        await sync.ExecuteAsync(account.Id, null, Ct);
        var drafts = new SqliteDraftStore(db.Database);
        var outbox = new SqliteOutboxStore(db.Database);
        var processor = new OutboxProcessor(outbox, db.Accounts, TestCredentials.For(vault), new MailKitSmtpSender(Options, NullLogger<MailKitSmtpSender>.Instance), db.Mail, db.Operations, operations, NullLogger<OutboxProcessor>.Instance);
        var composer = new Composer(drafts, db.Mail, access, TimeProvider.System);
        var send = new SendMessage(drafts, outbox, db.Accounts, new MimeKitComposer(), processor, TimeProvider.System, NullLogger<SendMessage>.Instance);

        var draft = composer.CreateNew(account) with
        {
            To = GreenMailFixture.Address,
            Subject = $"Sent by Shirmail {marker}",
            Body = "Bonjour,\nCeci est un envoi réel.",
            Attachments = [new DraftAttachment("note.txt", "text/plain", "pièce jointe"u8.ToArray())],
        };
        var result = await send.ExecuteAsync(await composer.SaveAsync(draft, Ct), Ct);

        Assert.True(result.Accepted);
        Assert.Equal(1, result.Delivery!.Sent);
        Assert.Empty(await outbox.ListAsync(account.Id, Ct));
        Assert.Equal(sentBefore + 1, await ServerCountAsync(imapPin, sentName));

        await sync.ExecuteAsync(account.Id, null, Ct);
        var inbox = (await db.Mail.GetFoldersAsync(account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var received = (await db.Mail.GetMessagesAsync(inbox.Id, 0, 500, false, Ct)).Single(m => m.Subject == $"Sent by Shirmail {marker}");
        Assert.True(received.HasAttachments);
        Assert.Equal(GreenMailFixture.Address, received.From!.Address);

        // Download the attachment back from the server, byte for byte.
        var queries = new MailQueries(db.Mail, access);
        var content = await queries.GetContentAsync(account.Id, received.Key, Ct);
        var attachment = Assert.Single(content.Content!.Attachments);

        // Small message: read in one request, its part number is asked from the server only now.
        Assert.Null(attachment.PartSpecifier);
        using var downloaded = new MemoryStream();
        var saved = await new AttachmentDownloads(db.Mail, access).SaveAsync(account.Id, received.Key, attachment, downloaded, Ct);
        Assert.True(saved.Succeeded, saved.ToString() + " part=" + attachment.PartSpecifier);
        Assert.Equal("pièce jointe"u8.ToArray(), downloaded.ToArray());
    }

    private async Task<ImapClient> ConnectAsync(string pin)
    {
        var imap = new ImapClient();
        imap.ServerCertificateValidationCallback = (_, cert, _, _) => cert is not null && SecureConnectionTestAccess.Fingerprint(cert) == pin;
        await imap.ConnectAsync("localhost", server.ImapsPort, SecureSocketOptions.SslOnConnect, Ct);
        await imap.AuthenticateAsync(GreenMailFixture.User, GreenMailFixture.Password, Ct);
        return imap;
    }

    private async Task CreateFolderAsync(string pin, string name)
    {
        using var imap = await ConnectAsync(pin);
        var root = imap.GetFolder(imap.PersonalNamespaces[0]);
        await root.CreateAsync(name, true, Ct);
        await imap.DisconnectAsync(true, Ct);
    }

    private async Task<MailKit.MessageFlags> ServerFlagsAsync(string pin, string folder, uint uid)
    {
        using var imap = await ConnectAsync(pin);
        var mailbox = folder == "INBOX" ? imap.Inbox : await imap.GetFolderAsync(folder, Ct);
        await mailbox.OpenAsync(FolderAccess.ReadOnly, Ct);
        var summary = (await mailbox.FetchAsync([new UniqueId(uid)], MessageSummaryItems.Flags, Ct)).Single();
        await imap.DisconnectAsync(true, Ct);
        return summary.Flags ?? MailKit.MessageFlags.None;
    }

    private async Task<int> ServerCountAsync(string pin, string folder)
    {
        using var imap = await ConnectAsync(pin);
        var mailbox = await imap.GetFolderAsync(folder, Ct);
        await mailbox.StatusAsync(StatusItems.Count, Ct);
        var count = mailbox.Count;
        await imap.DisconnectAsync(true, Ct);
        return count;
    }

    private static MimeMessage Plain(string subject, string text) => new(
        [new MimeKit.MailboxAddress("Sender", "sender@example.org")],
        [new MimeKit.MailboxAddress("Ada", GreenMailFixture.Address)],
        subject,
        new TextPart("plain") { Text = text });

    private static MimeMessage Html(string subject, string html) => new(
        [new MimeKit.MailboxAddress("Sender", "sender@example.org")],
        [new MimeKit.MailboxAddress("Ada", GreenMailFixture.Address)],
        subject,
        new TextPart("html") { Text = html });

    private static MimeMessage WithAttachment(string subject)
    {
        var builder = new BodyBuilder { TextBody = "See attached." };
        builder.Attachments.Add("report.pdf", "%PDF-1.4 test"u8.ToArray(), new ContentType("application", "pdf"));
        return new MimeMessage(
            [new MimeKit.MailboxAddress("Sender", "sender@example.org")],
            [new MimeKit.MailboxAddress("Ada", GreenMailFixture.Address)],
            subject,
            builder.ToMessageBody());
    }

    private async Task DeliverAsync(MimeMessage message)
    {
        // Test-only delivery over GreenMail's plain SMTP port; Shirmail itself never allows clear text.
        using var smtp = new SmtpClient();
        await smtp.ConnectAsync("127.0.0.1", server.PlainSmtpPort, SecureSocketOptions.None, Ct);
        await smtp.SendAsync(message, Ct);
        await smtp.DisconnectAsync(true, Ct);
    }

    private async Task ModifyOnServerAsync(string pin, uint flagUid, uint expungeUid)
    {
        using var imap = new ImapClient();
        imap.ServerCertificateValidationCallback = (_, cert, _, _) => cert is not null && SecureConnectionTestAccess.Fingerprint(cert) == pin;
        await imap.ConnectAsync("localhost", server.ImapsPort, SecureSocketOptions.SslOnConnect, Ct);
        await imap.AuthenticateAsync(GreenMailFixture.User, GreenMailFixture.Password, Ct);
        await imap.Inbox.OpenAsync(FolderAccess.ReadWrite, Ct);
        await imap.Inbox.AddFlagsAsync(new UniqueId(flagUid), MailKit.MessageFlags.Flagged | MailKit.MessageFlags.Seen, true, Ct);
        await imap.Inbox.AddFlagsAsync(new UniqueId(expungeUid), MailKit.MessageFlags.Deleted, true, Ct);
        await imap.Inbox.ExpungeAsync(Ct);
        await imap.DisconnectAsync(true, Ct);
    }
}

internal static class SecureConnectionTestAccess
{
    public static string Fingerprint(System.Security.Cryptography.X509Certificates.X509Certificate certificate) =>
        SecureConnection.Sha256Fingerprint(certificate);
}
