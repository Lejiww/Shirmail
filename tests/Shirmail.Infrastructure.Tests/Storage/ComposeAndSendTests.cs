// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Storage;
using MailboxAddress = Shirmail.Domain.Mail.MailboxAddress;

namespace Shirmail.Infrastructure.Tests.Storage;

public sealed class ComposeAndSendTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private readonly ScriptedSmtp _smtp = new();
    private Account _account = null!;
    private MailAccess _access = null!;
    private OperationProcessor _operations = null!;
    private SqliteDraftStore _drafts = null!;
    private SqliteOutboxStore _outbox = null!;
    private OutboxProcessor _processor = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        _access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        _operations = new OperationProcessor(_access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _drafts = new SqliteDraftStore(_db.Database);
        _outbox = new SqliteOutboxStore(_db.Database);
        _processor = new OutboxProcessor(_outbox, _db.Accounts, TestCredentials.For(new StaticVault("pw")), _smtp, _db.Mail, _db.Operations, _operations, NullLogger<OutboxProcessor>.Instance);
        await new SynchronizeAccount(_access, _db.Mail, _operations, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private Composer Composer() => new(_drafts, _db.Mail, _access, TimeProvider.System);

    private SendMessage Send() => new(_drafts, _outbox, _db.Accounts, new MimeKitComposer(), _processor, TimeProvider.System, NullLogger<SendMessage>.Instance);

    private Draft NewDraft(string to = "bob@example.org", string bcc = "") =>
        Composer().CreateNew(_account) with { To = to, Bcc = bcc, Subject = "Hello", Body = "Line 1\nLine 2" };

    [Fact]
    public async Task Drafts_round_trip_with_attachments_and_can_be_discarded()
    {
        var draft = NewDraft() with { Attachments = [new DraftAttachment("a.txt", "text/plain", "abc"u8.ToArray())] };
        var saved = await Composer().SaveAsync(draft, Ct);
        Assert.False(saved.IsNew);

        var updated = await Composer().SaveAsync(saved with { Subject = "Changed", Attachments = [] }, Ct);
        Assert.Equal(saved.Id, updated.Id);
        var loaded = await Composer().GetAsync(saved.Id, Ct);
        Assert.Equal("Changed", loaded!.Subject);
        Assert.Empty(loaded.Attachments);

        await Composer().DiscardAsync(saved.Id, Ct);
        Assert.Empty(await Composer().ListAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Sending_delivers_with_bcc_only_in_the_envelope_and_archives_a_copy_in_sent()
    {
        var draft = await Composer().SaveAsync(NewDraft(bcc: "hidden@example.org"), Ct);
        var result = await Send().ExecuteAsync(draft, Ct);

        Assert.True(result.Accepted);
        Assert.Equal(1, result.Delivery!.Sent);
        var (_, recipients, mime) = Assert.Single(_smtp.Sent);
        Assert.Equal(["bob@example.org", "hidden@example.org"], recipients);
        var transported = MimeMessage.Load(new MemoryStream(mime), Ct);
        Assert.Empty(transported.Bcc);
        Assert.Equal(draft.MessageId.Trim('<', '>'), transported.MessageId);

        Assert.Empty(await Composer().ListAsync(_account.Id, Ct)); // draft removed
        Assert.Empty(await _outbox.ListAsync(_account.Id, Ct));    // outbox emptied
        Assert.Contains(_server.Commands, c => c.StartsWith("APPEND Sent", StringComparison.Ordinal));
        var archived = _server["Sent"].Messages.Values.Single().Body;
        Assert.Contains("hidden@example.org", archived, StringComparison.Ordinal); // our own copy keeps Bcc
    }

    [Fact]
    public async Task A_sent_copy_replayed_after_a_lost_answer_is_not_made_twice()
    {
        var draft = await Composer().SaveAsync(NewDraft(), Ct);
        await Send().ExecuteAsync(draft, Ct);
        var copy = System.Text.Encoding.UTF8.GetBytes(Assert.Single(_server["Sent"].Messages.Values).Body);

        // The server stored the copy but its answer was lost: the operation is still in the queue.
        await _db.Operations.EnqueueAsync(new PendingOperation(0, _account.Id, OperationKind.Append, "Sent", 0, [], MessageMarks.Seen, MessageMarks.None, null, copy, 0), Ct);
        await _operations.FlushAsync(_account.Id, Ct);

        Assert.Single(_server["Sent"].Messages);
        Assert.Equal(0, await _db.Operations.CountPendingAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Scheduled_draft_stays_a_draft_until_its_time_then_leaves()
    {
        var at = DateTimeOffset.UtcNow.AddHours(2);
        var scheduled = await Composer().SaveAsync(NewDraft() with { ScheduledAt = at }, Ct);
        Assert.Equal(at.ToUnixTimeMilliseconds(), (await Composer().GetAsync(scheduled.Id, Ct))!.ScheduledAt!.Value.ToUnixTimeMilliseconds());

        Assert.Equal(0, await Send().SendDueScheduledAsync(_account.Id, new HashSet<DraftId>(), Ct));
        Assert.Empty(_smtp.Sent);

        var due = await Composer().SaveAsync(scheduled with { ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, Ct);
        Assert.Equal(0, await Send().SendDueScheduledAsync(_account.Id, new HashSet<DraftId> { due.Id }, Ct)); // open in an editor
        Assert.Equal(1, await Send().SendDueScheduledAsync(_account.Id, new HashSet<DraftId>(), Ct));
        Assert.Single(_smtp.Sent);
        Assert.Empty(await Composer().ListAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Due_scheduled_drafts_are_all_queued_before_one_delivery_pass()
    {
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Composer().SaveAsync(NewDraft() with { Subject = "One", ScheduledAt = past }, Ct);
        await Composer().SaveAsync(NewDraft() with { Subject = "Two", ScheduledAt = past.AddSeconds(-1) }, Ct);
        var queuedAtFirstSend = -1;
        _smtp.OnSend = async () =>
        {
            if (queuedAtFirstSend < 0)
            {
                queuedAtFirstSend = (await _outbox.ListAsync(_account.Id, Ct)).Count;
            }
        };

        Assert.Equal(2, await Send().SendDueScheduledAsync(_account.Id, new HashSet<DraftId>(), Ct));

        Assert.Equal(2, queuedAtFirstSend);
        Assert.Equal(2, _smtp.Sent.Count);
        Assert.Empty(await Composer().ListAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Scheduled_draft_that_can_no_longer_leave_stays_an_unscheduled_draft()
    {
        var saved = await Composer().SaveAsync(NewDraft(to: "") with { ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, Ct);
        Assert.Equal(0, await Send().SendDueScheduledAsync(_account.Id, new HashSet<DraftId>(), Ct));
        var kept = Assert.Single(await Composer().ListAsync(_account.Id, Ct));
        Assert.Equal(saved.Id, kept.Id);
        Assert.Null(kept.ScheduledAt);
        Assert.Empty(_smtp.Sent);
    }

    [Fact]
    public async Task Invalid_drafts_are_refused_before_reaching_the_outbox()
    {
        Assert.Equal(SendValidation.NoRecipient, (await Send().ExecuteAsync(NewDraft(to: ""), Ct)).Validation);
        var invalid = await Send().ExecuteAsync(NewDraft(to: "nope"), Ct);
        Assert.Equal(SendValidation.InvalidRecipient, invalid.Validation);
        Assert.Equal(["nope"], invalid.InvalidRecipients);
        var huge = NewDraft() with { Attachments = [new DraftAttachment("big.bin", "application/octet-stream", new byte[(int)ComposeRules.MaxAttachmentBytes + 1])] };
        Assert.Equal(SendValidation.AttachmentsTooLarge, (await Send().ExecuteAsync(huge, Ct)).Validation);
        Assert.Empty(_smtp.Sent);
        Assert.Empty(await _outbox.ListAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Connection_failure_keeps_the_message_queued_and_it_leaves_later()
    {
        _smtp.Next = new SendOutcome(SendStatus.RetryLater, ProbeOutcome.Unreachable);
        var result = await Send().ExecuteAsync(NewDraft(), Ct);
        Assert.Equal(1, result.Delivery!.Waiting);
        Assert.Equal(OutboxState.Queued, (await _outbox.ListAsync(_account.Id, Ct)).Single().State);

        _smtp.Next = new SendOutcome(SendStatus.Sent);
        var later = await _processor.SendPendingAsync(_account.Id, Ct);
        Assert.Equal(1, later.Sent);
        Assert.Single(_smtp.Sent);
    }

    [Fact]
    public async Task Interrupted_transmission_is_never_resent_automatically()
    {
        _smtp.Next = new SendOutcome(SendStatus.Uncertain, null, "IOException");
        await Send().ExecuteAsync(NewDraft(), Ct);
        var item = (await _outbox.ListAsync(_account.Id, Ct)).Single();
        Assert.Equal(OutboxState.Uncertain, item.State);

        _smtp.Next = new SendOutcome(SendStatus.Sent);
        await _processor.SendPendingAsync(_account.Id, Ct);
        Assert.Empty(_smtp.Sent); // still waiting for the user's decision

        var actions = new OutboxActions(_outbox, _processor);
        await actions.RetryAsync(item.Id, Ct);
        Assert.Single(_smtp.Sent);
    }

    [Fact]
    public async Task Retry_only_requeues_a_failed_or_uncertain_message_once()
    {
        _smtp.Next = new SendOutcome(SendStatus.RetryLater, ProbeOutcome.Unreachable);
        await Send().ExecuteAsync(NewDraft(), Ct);
        var queued = (await _outbox.ListAsync(_account.Id, Ct)).Single();
        var actions = new OutboxActions(_outbox, _processor);

        Assert.Null(await actions.RetryAsync(queued.Id, Ct)); // still queued: not a retry
        Assert.False(await _outbox.TryRequeueAsync(queued.Id, Ct));

        await _outbox.SetStateAsync(queued.Id, OutboxState.Uncertain, 3, "IOException", Ct);
        Assert.True(await _outbox.TryRequeueAsync(queued.Id, Ct));
        Assert.False(await _outbox.TryRequeueAsync(queued.Id, Ct)); // a second retry finds it queued
        var requeued = (await _outbox.ListAsync(_account.Id, Ct)).Single();
        Assert.Equal((OutboxState.Queued, 0, (string?)null), (requeued.State, requeued.Attempts, requeued.LastError));
    }

    [Fact]
    public async Task A_message_sent_while_the_caller_cancels_leaves_the_outbox_and_its_copy_is_queued()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var smtp = new CancellingSmtp(cancel);
        var processor = new OutboxProcessor(_outbox, _db.Accounts, TestCredentials.For(new StaticVault("pw")), smtp, _db.Mail, _db.Operations, _operations, NullLogger<OutboxProcessor>.Instance);
        await _outbox.AddAsync(new OutboxItem(0, _account.Id, "<late@example.org>", "S", "bob@example.org", "me@example.org", ["bob@example.org"], [1], [1], null, OutboxState.Queued, 0, null, DateTimeOffset.UtcNow), Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processor.SendPendingAsync(_account.Id, cancel.Token));

        Assert.Equal(1, smtp.Calls);
        Assert.Empty(await _outbox.ListAsync(_account.Id, Ct)); // never sent twice
        Assert.Equal(1, await _db.Operations.CountPendingAsync(_account.Id, Ct)); // the Sent copy waits
    }

    /// <summary>The server takes the message while the caller gives up.</summary>
    private sealed class CancellingSmtp(CancellationTokenSource cancel) : ISmtpSender
    {
        public int Calls { get; private set; }

        public Task<SendOutcome> SendAsync(Account account, MailCredentials credentials, string envelopeFrom, IReadOnlyList<string> recipients, byte[] mime, CancellationToken cancellationToken)
        {
            Calls++;
            cancel.Cancel();
            return Task.FromResult(new SendOutcome(SendStatus.Sent));
        }
    }

    [Fact]
    public async Task Crash_while_sending_marks_the_message_uncertain()
    {
        await _outbox.AddAsync(new OutboxItem(0, _account.Id, "<crash@example.org>", "S", "bob@example.org", "me@example.org", ["bob@example.org"], [1], [1], null, OutboxState.Sending, 1, null, DateTimeOffset.UtcNow), Ct);
        Assert.Equal(1, await _outbox.RecoverInterruptedAsync(Ct));
        Assert.Equal(OutboxState.Uncertain, (await _outbox.ListAsync(_account.Id, Ct)).Single().State);
    }

    [Fact]
    public async Task Permanent_refusal_is_failed_and_kept_for_the_user()
    {
        _smtp.Next = new SendOutcome(SendStatus.Rejected, null, "550 MailboxUnavailable");
        var result = await Send().ExecuteAsync(NewDraft(), Ct);
        Assert.Equal(1, result.Delivery!.NeedsAttention);
        var item = (await _outbox.ListAsync(_account.Id, Ct)).Single();
        Assert.Equal(OutboxState.Failed, item.State);
        Assert.Contains("550", item.LastError, StringComparison.Ordinal);
        Assert.True(await new OutboxActions(_outbox, _processor).DiscardAsync(item.Id, Ct));
        Assert.Empty(await _outbox.ListAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Reply_threads_the_message_and_flags_the_original_as_answered()
    {
        _server["INBOX"].Add("Question");
        await new SynchronizeAccount(_access, _db.Mail, _operations, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var original = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 10, false, Ct)).Single();

        var reply = Composer().CreateReply(_account, original, null, replyAll: false, new QuoteTexts("On Monday, Sender wrote:", "fwd"));
        Assert.Equal("Re: Question", reply.Subject);
        Assert.Equal("Sender <sender@example.org>", reply.To);
        Assert.Equal(original.MessageIdHeader, reply.InReplyTo);

        await Send().ExecuteAsync(reply, Ct);
        var mime = MimeMessage.Load(new MemoryStream(_smtp.Sent.Single().Mime), Ct);
        Assert.Equal(original.MessageIdHeader!.Trim('<', '>'), mime.InReplyTo);
        Assert.True(_server["INBOX"].Messages[original.Uid].Message.Flags.HasFlag(MessageMarks.Answered));
    }

    [Fact]
    public async Task A_reply_carries_the_whole_conversation_chain_on()
    {
        var uid = _server["INBOX"].Add("Re: Question");
        var (message, body) = _server["INBOX"].Messages[uid];
        _server["INBOX"].Messages[uid] = (message with { InReplyTo = "<second@example.org>", References = ["<first@example.org>", "<second@example.org>"] }, body);
        await new SynchronizeAccount(_access, _db.Mail, _operations, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var original = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 10, false, Ct)).Single();

        var reply = await Composer().CreateReplyAsync(_account, original, null, replyAll: false, new QuoteTexts("Sender wrote:", "fwd"), Ct);

        Assert.Equal(["<first@example.org>", "<second@example.org>", original.MessageIdHeader!], reply.References);
        Assert.Equal("RE : Bonjour", ComposeRules.ReplySubject("RE : Bonjour"));
    }

    [Fact]
    public async Task A_forward_says_which_attachments_could_not_come()
    {
        _server["INBOX"].Add("With files", body: "file-content");
        await new SynchronizeAccount(_access, _db.Mail, _operations, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var original = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 10, false, Ct)).Single();
        var gone = new AttachmentInfo("gone.pdf", "application/pdf", 12, null); // the server no longer lists it
        var content = new MessageContent(original.Key, "Body", false, [], [new AttachmentInfo("report.pdf", "application/pdf", 12, "2"), gone]);

        var forward = await Composer().PrepareForwardAsync(_account, original, content, new QuoteTexts("r", "Forwarded"), Ct);

        Assert.True(forward.Report.Succeeded);
        Assert.Equal("report.pdf", Assert.Single(forward.Draft.Attachments).FileName);
        Assert.Equal([gone], forward.Missing);
        Assert.False(forward.IsComplete);

        _server["INBOX"].Reset(newValidity: 4242); // rebuilt: the UID may be another message
        var rebuilt = await Composer().PrepareForwardAsync(_account, original, content, new QuoteTexts("r", "Forwarded"), Ct);
        Assert.False(rebuilt.Report.Succeeded);
        Assert.Equal(2, rebuilt.Missing.Count);
        Assert.Empty(rebuilt.Draft.Attachments);

        var huge = content with { Attachments = [new AttachmentInfo("big.iso", "application/octet-stream", ComposeRules.MaxAttachmentBytes + 1, "2")] };
        var tooLarge = await Composer().PrepareForwardAsync(_account, original, huge, new QuoteTexts("r", "Forwarded"), Ct);
        Assert.True(tooLarge.AttachmentsTooLarge);
        Assert.Single(tooLarge.Missing);
    }

    [Fact]
    public async Task Forward_carries_the_original_attachments()
    {
        _server["INBOX"].Add("With file", body: "file-content");
        await new SynchronizeAccount(_access, _db.Mail, _operations, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var original = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 10, false, Ct)).Single();
        var content = new MessageContent(original.Key, "Body", false, [], [new AttachmentInfo("report.pdf", "application/pdf", 12, "2")]);

        var forward = await Composer().CreateForwardAsync(_account, original, content, new QuoteTexts("r", "---------- Forwarded message ----------"), Ct);

        Assert.Equal("Fwd: With file", forward.Subject);
        var attachment = Assert.Single(forward.Attachments);
        Assert.Equal("report.pdf", attachment.FileName);
        Assert.Equal("file-content", System.Text.Encoding.UTF8.GetString(attachment.Content));
    }

    [Fact]
    public void Mime_composer_writes_threading_headers_utf8_text_and_attachments()
    {
        var message = new OutgoingMessage(
            new MailboxAddress("Hélène", "me@example.org"),
            [new MailboxAddress("Ada", "ada@example.org")],
            [],
            [new MailboxAddress(null, "secret@example.org")],
            "Résumé",
            "Bonjour,\nÇa va ?",
            [new OutgoingAttachment("../evil/report.pdf", "application/pdf", [1, 2, 3])],
            "<id1@example.org>",
            "<parent@example.org>",
            ["<root@example.org>", "<parent@example.org>"],
            new DateTimeOffset(2026, 10, 25, 10, 0, 0, TimeSpan.Zero));
        var (transport, archive) = new MimeKitComposer().Compose(message);

        var sent = MimeMessage.Load(new MemoryStream(transport), Ct);
        Assert.Equal("Résumé", sent.Subject);
        Assert.Equal("id1@example.org", sent.MessageId);
        Assert.Equal("parent@example.org", sent.InReplyTo);
        Assert.Equal(["root@example.org", "parent@example.org"], sent.References);
        Assert.Empty(sent.Bcc);
        Assert.Equal("Bonjour,\nÇa va ?", sent.TextBody!.Replace("\r\n", "\n", StringComparison.Ordinal));

        // On the wire every line ends with CRLF (RFC 5322), whatever the operating system.
        for (var i = 0; i < transport.Length; i++)
        {
            Assert.False(transport[i] == (byte)'\n' && (i == 0 || transport[i - 1] != (byte)'\r'), $"bare LF at byte {i}");
        }
        Assert.Equal("report.pdf", sent.Attachments.Single().ContentDisposition!.FileName);
        Assert.Single(MimeMessage.Load(new MemoryStream(archive), Ct).Bcc);
    }

    [Fact]
    public async Task Refused_password_fails_the_message_but_a_refused_token_is_renewed_at_the_next_pass()
    {
        _smtp.Next = new SendOutcome(SendStatus.RetryLater, ProbeOutcome.AuthenticationFailed);
        await Send().ExecuteAsync(NewDraft(), Ct);
        Assert.Equal(OutboxState.Failed, (await _outbox.ListAsync(_account.Id, Ct)).Single().State);

        var oauthAccount = Account.CreateOAuth(OAuthProvider.Google, "Ada", "ada@gmail.com", DateTimeOffset.UtcNow);
        await _db.Accounts.AddAsync(oauthAccount, Ct);
        var oauth = new CountingOAuth();
        var credentials = new AccountCredentials(new StaticVault("refresh"), oauth, TimeProvider.System, NullLogger<AccountCredentials>.Instance);
        var processor = new OutboxProcessor(_outbox, _db.Accounts, credentials, _smtp, _db.Mail, _db.Operations, _operations, NullLogger<OutboxProcessor>.Instance);
        var send = new SendMessage(_drafts, _outbox, _db.Accounts, new MimeKitComposer(), processor, TimeProvider.System, NullLogger<SendMessage>.Instance);

        await send.ExecuteAsync(Composer().CreateNew(oauthAccount) with { To = "bob@example.org", Subject = "Hi", Body = "x" }, Ct);
        Assert.Equal(OutboxState.Queued, (await _outbox.ListAsync(oauthAccount.Id, Ct)).Single().State);
        Assert.Equal(1, oauth.Refreshes);

        _smtp.Next = new SendOutcome(SendStatus.Sent);
        Assert.Equal(1, (await processor.SendPendingAsync(oauthAccount.Id, Ct)).Sent);
        Assert.Equal(2, oauth.Refreshes); // the refused token was forgotten and renewed
    }

    [Fact]
    public async Task Formatted_messages_are_sent_as_text_and_html_with_pasted_images_inline()
    {
        const string pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGD4DwABBAEAwS2OUAAAAABJRU5ErkJggg==";
        var draft = await Composer().SaveAsync(NewDraft() with
        {
            HtmlBody = $"<p>Line <strong>bold</strong></p><p><img src=\"data:image/png;base64,{pixel}\"></p>",
            Body = "Line bold",
            Attachments = [new DraftAttachment("plan.pdf", "application/pdf", [1, 2, 3])],
        }, Ct);
        Assert.StartsWith("<p>Line", (await Composer().GetAsync(draft.Id, Ct))!.HtmlBody, StringComparison.Ordinal);

        var result = await Send().ExecuteAsync(draft, Ct);
        Assert.True(result.Accepted);

        var sent = MimeMessage.Load(new MemoryStream(Assert.Single(_smtp.Sent).Mime), Ct);
        Assert.Equal("Line bold", sent.TextBody!.Trim());
        Assert.Contains("<strong>bold</strong>", sent.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("data:image", sent.HtmlBody, StringComparison.Ordinal);
        var image = Assert.Single(sent.BodyParts.OfType<MimePart>(), p => p.ContentType.MediaType == "image");
        Assert.Contains($"cid:{image.ContentId}", sent.HtmlBody, StringComparison.Ordinal);
        Assert.Equal("plan.pdf", Assert.Single(sent.Attachments).ContentDisposition!.FileName);
        Assert.Contains(sent.BodyParts, p => p.ContentType.IsMimeType("text", "plain"));
    }

    [Fact]
    public void Replies_quote_the_original_html_in_a_blockquote()
    {
        var original = new MessageSummary(
            new MessageKey(1), new FolderId(1), 1, 1, "Hi", new MailboxAddress("Ada", "ada@example.org"), [], DateTimeOffset.UtcNow, "Hello", MessageMarks.Seen, false, 10);
        var content = new MessageContent(original.Key, "Hello", true, [], [], "<p>Hello <b>you</b></p>");
        var reply = Composer().CreateReply(_account, original, content, replyAll: false, new QuoteTexts("On Monday, Ada wrote:", "Forwarded"));

        Assert.Contains("<div data-shirmail-quote=\"\"><p>On Monday, Ada wrote:</p><blockquote", reply.HtmlBody, StringComparison.Ordinal);
        Assert.EndsWith("><p>Hello <b>you</b></p></blockquote></div>", reply.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("> Hello", reply.Body, StringComparison.Ordinal);
    }

    private sealed class CountingOAuth : IOAuthClient
    {
        public int Refreshes { get; private set; }

        public bool IsConfigured(OAuthProvider provider) => true;

        public Task<OAuthAuthorization> AuthorizeAsync(OAuthProvider provider, string? loginHint, OAuthBrowserPage page, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<OAuthTokens> RefreshAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken)
        {
            Refreshes++;
            return Task.FromResult(new OAuthTokens($"access-{Refreshes}", DateTimeOffset.UtcNow.AddHours(1), null));
        }
    }

    [Fact]
    public async Task The_signature_of_the_account_is_stored_and_added_to_new_messages_and_replies_when_wanted()
    {
        var signed = _account with { Signature = "Ada Lovelace\nAnalyst" };
        await _db.Accounts.UpdateAsync(signed, Ct);
        var stored = (await _db.Accounts.GetAsync(_account.Id, Ct))!;
        Assert.Equal("Ada Lovelace\nAnalyst", stored.Signature);
        Assert.True(stored.SignatureOnReplies);

        var fresh = Composer().CreateNew(stored);
        Assert.Equal("\n\n-- \nAda Lovelace\nAnalyst", fresh.Body);
        Assert.Contains("Ada Lovelace<br>Analyst", fresh.HtmlBody, StringComparison.Ordinal);

        var original = new MessageSummary(new MessageKey(1), new FolderId(1), 1, 1, "Hello", new MailboxAddress("Bob", "bob@example.org"), [], DateTimeOffset.UtcNow, "Hi", MessageMarks.Seen, false, 10);
        var texts = new QuoteTexts("Bob wrote:", "Forwarded message");
        var reply = Composer().CreateReply(stored, original, null, replyAll: false, texts);
        Assert.StartsWith("\n\n-- \nAda Lovelace\nAnalyst\n\nBob wrote:", reply.Body, StringComparison.Ordinal);

        // Not on replies: only new messages get it; and no signature at all leaves the body empty.
        var newOnly = stored with { SignatureOnReplies = false };
        Assert.DoesNotContain("Ada Lovelace", Composer().CreateReply(newOnly, original, null, replyAll: false, texts).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Ada Lovelace", (await Composer().CreateForwardAsync(newOnly, original, null, texts, Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(string.Empty, Composer().CreateNew(_account).Body);
    }

    [Fact]
    public async Task A_message_waiting_for_its_undo_delay_is_not_sent_and_can_be_taken_back_until_it_is_claimed()
    {
        var draft = await Composer().SaveAsync(Composer().CreateNew(_account) with { To = "bob@example.org", Subject = "Later", Body = "Text" }, Ct);

        var result = await Send().ExecuteAsync(draft, Ct, TimeSpan.FromHours(1));
        Assert.True(result.Accepted);
        Assert.Null(result.Delivery);
        var waiting = Assert.Single(await _outbox.ListAsync(_account.Id, Ct));
        Assert.NotNull(waiting.NotBefore);

        // The automatic pass leaves it alone until its time.
        var pass = await _processor.SendPendingAsync(_account.Id, Ct);
        Assert.Equal(0, pass.Sent);
        Assert.Equal(1, pass.Waiting);

        var restored = await Send().UndoAsync(waiting, draft, Ct);
        Assert.Equal("Later", restored!.Subject);
        Assert.Empty(await _outbox.ListAsync(_account.Id, Ct));
        Assert.Contains(await Composer().ListAsync(_account.Id, Ct), d => d.Subject == "Later");

        // Once a pass has claimed a message for sending, it can no longer be taken back.
        var again = await Send().ExecuteAsync(restored, Ct, TimeSpan.FromHours(1));
        Assert.True(await _outbox.TryClaimAsync(again.Item!.Id, 1, Ct));
        Assert.Null(await Send().UndoAsync(again.Item, restored, Ct));
        Assert.False(await _outbox.TryClaimAsync(again.Item.Id, 1, Ct));
    }
}
