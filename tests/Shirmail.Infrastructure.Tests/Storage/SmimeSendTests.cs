// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using MimeKit.Cryptography;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Application.Smime;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Mail.Smime;
using Shirmail.Infrastructure.Storage;
using Shirmail.Infrastructure.Tests.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>
/// Sending with S/MIME through the real outbox: drafts keep the choice, every Bcc recipient gets a copy of their own,
/// nothing ever leaves unprotected after a failure, and the copy kept in Sent can be read back.
/// </summary>
public sealed class SmimeSendTests : IAsyncLifetime
{
    private const string Bob = "bob@example.org";
    private const string Hidden = "hidden@example.org";

    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private readonly ScriptedSmtp _smtp = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "shirmail-smime-send-" + Guid.NewGuid().ToString("N"));
    private readonly SmimeTestPki _pki = new();
    private readonly MemoryVault _vault = new();
    private readonly AccountId _bobAccount = AccountId.New();
    private readonly AccountId _hiddenAccount = AccountId.New();
    private FileSmimeKeyStore _keys = null!;
    private MimeKitSmime _smime = null!;
    private Account _account = null!;
    private MailAccess _access = null!;
    private SqliteDraftStore _drafts = null!;
    private SqliteOutboxStore _outbox = null!;
    private OutboxProcessor _processor = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        _access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        var operations = new OperationProcessor(_access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _drafts = new SqliteDraftStore(_db.Database);
        _outbox = new SqliteOutboxStore(_db.Database);
        _processor = new OutboxProcessor(_outbox, _db.Accounts, TestCredentials.For(new StaticVault("pw")), _smtp, _db.Mail, _db.Operations, operations, NullLogger<OutboxProcessor>.Instance);
        await new SynchronizeAccount(_access, _db.Mail, operations, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);

        _keys = new FileSmimeKeyStore(_directory, _vault);
        _smime = new MimeKitSmime(_keys);
        await _keys.AddAuthorityAsync(_pki.AuthorityDer, Ct);
        await _keys.AddIdentityAsync(_account.Id, _pki.Issue(_account.EmailAddress).Pfx, SmimeTestPki.Password, Ct);
        foreach (var (id, address) in new[] { (_bobAccount, Bob), (_hiddenAccount, Hidden) })
        {
            var issued = _pki.Issue(address);
            await _keys.AddIdentityAsync(id, issued.Pfx, SmimeTestPki.Password, Ct);
            await _keys.AddRecipientAsync(address, issued.PublicDer, replace: false, Ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _keys.Dispose();
        _pki.Dispose();
        await _db.DisposeAsync();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private Composer Composer() => new(_drafts, _db.Mail, _access, TimeProvider.System);

    private SendMessage Send() => new(_drafts, _outbox, _db.Accounts, new MimeKitComposer(), _processor, TimeProvider.System, NullLogger<SendMessage>.Instance, _smime, _keys);

    private Task<Draft> DraftAsync(SmimeChoice? smime, string bcc = "", bool quotesEncrypted = false) =>
        Composer().SaveAsync(Composer().CreateNew(_account) with
        {
            To = Bob,
            Bcc = bcc,
            Subject = "Quarterly figures",
            Body = "The figures are attached.",
            Smime = smime,
            QuotesEncrypted = quotesEncrypted,
        }, Ct);

    private Task<SmimeReadResult> ReadAsync(AccountId reader, byte[] raw) => _smime.ReadAsync(reader, raw, _account.EmailAddress, Ct);

    private byte[] SentCopy() => System.Text.Encoding.UTF8.GetBytes(Assert.Single(_server["Sent"].Messages.Values).Body);

    [Fact]
    public async Task The_choice_is_kept_with_the_draft()
    {
        var saved = await DraftAsync(new SmimeChoice(Sign: true, Encrypt: false), quotesEncrypted: true);
        var loaded = await Composer().GetAsync(saved.Id, Ct);

        Assert.Equal(new SmimeChoice(true, false), loaded!.Smime);
        Assert.True(loaded.QuotesEncrypted);
        Assert.Null((await Composer().GetAsync((await DraftAsync(null)).Id, Ct))!.Smime);
    }

    [Fact]
    public async Task Encrypted_with_a_bcc_each_bcc_recipient_gets_a_copy_of_their_own()
    {
        var draft = await DraftAsync(new SmimeChoice(Sign: true, Encrypt: true), bcc: Hidden);
        var result = await Send().ExecuteAsync(draft, Ct);

        Assert.True(result.Accepted);
        Assert.Equal(2, _smtp.Sent.Count);
        var main = Assert.Single(_smtp.Sent, s => s.Recipients.SequenceEqual([Bob]));
        var hidden = Assert.Single(_smtp.Sent, s => s.Recipients.SequenceEqual([Hidden]));

        // Bob reads his copy, which does not name the hidden recipient; the hidden copy is not encrypted for Bob.
        var bobReads = await ReadAsync(_bobAccount, main.Mime);
        Assert.Equal(SmimeEncryptionState.Decrypted, bobReads.Encryption);
        Assert.Equal(SmimeSignatureState.Valid, Assert.Single(bobReads.Signatures).State);
        Assert.Contains("The figures are attached.", bobReads.Content!.PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain(Hidden, System.Text.Encoding.ASCII.GetString(main.Mime), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SmimeEncryptionState.NoKey, (await ReadAsync(_bobAccount, hidden.Mime)).Encryption);
        Assert.Equal(SmimeEncryptionState.Decrypted, (await ReadAsync(_hiddenAccount, hidden.Mime)).Encryption);

        // The copy in Sent is encrypted for the sender only, who can read it back.
        var archived = SentCopy();
        Assert.Equal(SmimeEncryptionState.Decrypted, (await ReadAsync(_account.Id, archived)).Encryption);
        Assert.Equal(SmimeEncryptionState.NoKey, (await ReadAsync(_bobAccount, archived)).Encryption);
        Assert.Empty(await _outbox.ListAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task A_missing_certificate_keeps_the_message_back_and_says_for_whom()
    {
        var draft = await DraftAsync(new SmimeChoice(Sign: false, Encrypt: true)) is var d ? d with { Cc = "nocert@example.org" } : null!;
        var result = await Send().ExecuteAsync(await Composer().SaveAsync(draft, Ct), Ct);

        Assert.Equal(SendValidation.SmimeNotReady, result.Validation);
        var issue = Assert.Single(result.SmimeIssues);
        Assert.Equal(SmimeProblem.NoRecipientCertificate, issue.Problem);
        Assert.Equal("nocert@example.org", issue.Address);
        Assert.Empty(_smtp.Sent);
        Assert.Empty(await _outbox.ListAsync(_account.Id, Ct));
        Assert.Single(await Composer().ListAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Locked_keys_never_let_a_signed_message_leave_unsigned()
    {
        var draft = await DraftAsync(new SmimeChoice(Sign: true, Encrypt: false));
        _vault.Locked = true;

        var result = await Send().ExecuteAsync(draft, Ct);

        Assert.Equal(SendValidation.SmimeNotReady, result.Validation);
        Assert.Contains(result.SmimeIssues, i => i.Problem == SmimeProblem.KeysLocked);
        Assert.Empty(_smtp.Sent);
        Assert.Empty(_server["Sent"].Messages);
    }

    [Fact]
    public async Task The_account_defaults_apply_when_the_message_has_no_choice_of_its_own()
    {
        await _keys.SetDefaultsAsync(_account.Id, new SmimeDefaults(Sign: true, Encrypt: false), Ct);
        var result = await Send().ExecuteAsync(await DraftAsync(null), Ct);

        Assert.True(result.Accepted);
        var sent = MimeMessage.Load(new MemoryStream(Assert.Single(_smtp.Sent).Mime), Ct);
        Assert.IsType<MultipartSigned>(sent.Body);

        // A message can still turn it off.
        _smtp.Sent.Clear();
        Assert.True((await Send().ExecuteAsync(await DraftAsync(new SmimeChoice(Sign: false, Encrypt: false)), Ct)).Accepted);
        Assert.IsNotType<MultipartSigned>(MimeMessage.Load(new MemoryStream(Assert.Single(_smtp.Sent).Mime), Ct).Body);
    }

    [Fact]
    public async Task An_answer_to_an_encrypted_message_leaves_unencrypted_only_once_confirmed()
    {
        var draft = await DraftAsync(new SmimeChoice(Sign: false, Encrypt: false), quotesEncrypted: true);

        Assert.Equal(SendValidation.UnprotectedQuote, (await Send().ExecuteAsync(draft, Ct)).Validation);
        Assert.Empty(_smtp.Sent);

        Assert.True((await Send().ExecuteAsync(draft with { UnprotectedQuoteConfirmed = true }, Ct)).Accepted);
        Assert.Single(_smtp.Sent);
    }

    [Fact]
    public async Task Undoing_takes_back_every_copy_at_once()
    {
        var draft = await DraftAsync(new SmimeChoice(Sign: false, Encrypt: true), bcc: Hidden);
        var result = await Send().ExecuteAsync(draft, Ct, TimeSpan.FromHours(1));
        Assert.True(result.Accepted);
        Assert.Equal(2, (await _outbox.ListAsync(_account.Id, Ct)).Count);

        var restored = await Send().UndoAsync(result.Item!, draft, Ct);

        Assert.NotNull(restored);
        Assert.Equal(new SmimeChoice(false, true), restored.Smime);
        Assert.Empty(await _outbox.ListAsync(_account.Id, Ct));
        Assert.Empty(_smtp.Sent);
    }

    [Fact]
    public async Task A_scheduled_message_that_cannot_be_encrypted_is_kept_and_reported()
    {
        var draft = await Composer().SaveAsync(
            (await DraftAsync(new SmimeChoice(Sign: false, Encrypt: true))) with { To = "nocert@example.org", ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, Ct);
        var refused = new List<DraftId>();

        Assert.Equal(0, await Send().SendDueScheduledAsync(_account.Id, new HashSet<DraftId>(), Ct, refused));

        Assert.Equal([draft.Id], refused);
        Assert.Empty(_smtp.Sent);
        var kept = Assert.Single(await Composer().ListAsync(_account.Id, Ct));
        Assert.Null(kept.ScheduledAt);
    }
}
