// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Saving an attachment writes that attachment, never another part of the message.</summary>
public sealed class AttachmentDownloadsTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private MailAccess _access = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        _access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        var processor = new OperationProcessor(_access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _server["INBOX"].Add("With files");
        await new SynchronizeAccount(_access, _db.Mail, processor, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task An_attachment_the_message_does_not_have_is_not_replaced_by_its_first_one()
    {
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var message = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 10, false, Ct)).Single();
        var first = new AttachmentInfo("contract.pdf", "application/pdf", 10, null);
        await _db.Mail.SaveContentAsync(new MessageContent(message.Key, "Body", false, [], [first]), Ct);
        _server.Attachments.Add(first with { PartSpecifier = "2" });
        var downloads = new AttachmentDownloads(_db.Mail, _access);

        using var other = new MemoryStream();
        var refused = await downloads.SaveAsync(_account.Id, message.Key, new AttachmentInfo("other.zip", "application/zip", 10, null), other, Ct);
        Assert.False(refused.Succeeded);
        Assert.Equal(0, other.Length);
        Assert.DoesNotContain(_server.Commands, c => c.StartsWith("PART", StringComparison.Ordinal));

        using var wanted = new MemoryStream();
        Assert.True((await downloads.SaveAsync(_account.Id, message.Key, first, wanted, Ct)).Succeeded);
        Assert.Contains($"PART {message.Uid} 2", _server.Commands);
    }

    [Fact]
    public async Task An_attachment_asked_for_again_comes_from_memory_even_when_the_server_no_longer_has_it()
    {
        var (message, pdf) = await MessageWithPdfAsync();
        var downloads = new AttachmentDownloads(_db.Mail, _access);
        using var first = new MemoryStream();
        Assert.True((await downloads.SaveAsync(_account.Id, message.Key, pdf, first, Ct)).Succeeded);
        var asked = _server.Commands.Count;

        _server["INBOX"].Messages.Remove(message.Uid);
        using var again = new MemoryStream();
        Assert.True((await downloads.SaveAsync(_account.Id, message.Key, pdf, again, Ct)).Succeeded);

        Assert.NotEmpty(first.ToArray());
        Assert.Equal(first.ToArray(), again.ToArray());
        Assert.Equal(asked, _server.Commands.Count);
    }

    [Fact]
    public async Task A_download_that_failed_is_not_kept()
    {
        var (message, pdf) = await MessageWithPdfAsync();
        var downloads = new AttachmentDownloads(_db.Mail, _access);
        Assert.True(_server["INBOX"].Messages.Remove(message.Uid, out var original));
        using var failed = new MemoryStream();
        Assert.False((await downloads.SaveAsync(_account.Id, message.Key, pdf, failed, Ct)).Succeeded);

        _server["INBOX"].Messages[message.Uid] = original;
        using var wanted = new MemoryStream();
        Assert.True((await downloads.SaveAsync(_account.Id, message.Key, pdf, wanted, Ct)).Succeeded);
        Assert.NotEmpty(wanted.ToArray());
    }

    private async Task<(MessageSummary Message, AttachmentInfo Pdf)> MessageWithPdfAsync()
    {
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var message = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 10, false, Ct)).Single();
        var pdf = new AttachmentInfo("contract.pdf", "application/pdf", 10, "2");
        await _db.Mail.SaveContentAsync(new MessageContent(message.Key, "Body", false, [], [pdf]), Ct);
        return (message, pdf);
    }
}
