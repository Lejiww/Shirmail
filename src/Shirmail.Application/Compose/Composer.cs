// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Compose;

/// <summary>Texts inserted into replies and forwards, provided (translated) by the presentation layer.</summary>
public sealed record QuoteTexts(string ReplyHeader, string ForwardHeader);

/// <summary>
/// A forward ready to edit, and what could not come with it: <see cref="Missing"/> lists the original
/// attachments that are not attached (too large together, gone on the server, or the server out of reach,
/// which <see cref="Report"/> tells).
/// </summary>
public sealed record ForwardDraft(Draft Draft, SyncReport Report, IReadOnlyList<AttachmentInfo> Missing)
{
    /// <summary>The original attachments were left out because together they exceed <see cref="ComposeRules.MaxAttachmentBytes"/>.</summary>
    public bool AttachmentsTooLarge { get; init; }

    public bool IsComplete => Missing.Count == 0;
}

/// <summary>Use cases preparing drafts: new message, reply, reply all, forward; saving and discarding.</summary>
public sealed class Composer
{
    private readonly IDraftStore _drafts;
    private readonly IMailStore _mail;
    private readonly MailAccess _access;
    private readonly TimeProvider _time;

    public Composer(IDraftStore drafts, IMailStore mail, MailAccess access, TimeProvider time)
    {
        _drafts = drafts;
        _mail = mail;
        _access = access;
        _time = time;
    }

    /// <summary>A new message, with the signature of the account.</summary>
    public Draft CreateNew(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var signature = account.Signature;
        var html = ComposeRules.SignatureHtml(signature, account.SignatureHtml);
        return html.Length == 0
            ? Empty(account)
            : Empty(account) with { Body = ComposeRules.SignatureText(signature), HtmlBody = html };
    }

    /// <summary>The signature placed above the quoted message of a reply or forward, when the account wants it there.</summary>
    private static (string Text, string Html) ReplySignature(Account account) =>
        account.SignatureOnReplies ? (ComposeRules.SignatureText(account.Signature), ComposeRules.SignatureHtml(account.Signature, account.SignatureHtml)) : (string.Empty, string.Empty);

    /// <summary>
    /// A reply whose References header holds only the original's Message-ID: prefer <see cref="CreateReplyAsync"/>,
    /// which carries the whole conversation chain on.
    /// </summary>
    public Draft CreateReply(Account account, MessageSummary original, MessageContent? content, bool replyAll, QuoteTexts texts) =>
        CreateReply(account, original, content, replyAll, texts, []);

    /// <summary>A reply to <paramref name="original"/>, threaded after the references the original carried.</summary>
    public async Task<Draft> CreateReplyAsync(Account account, MessageSummary original, MessageContent? content, bool replyAll, QuoteTexts texts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(original);
        var references = await _mail.GetReferencesAsync(original.Key, cancellationToken).ConfigureAwait(false);
        return CreateReply(account, original, content, replyAll, texts, references);
    }

    /// <summary>A reply to <paramref name="original"/>; <paramref name="parentReferences"/> are the Message-IDs the original refers to, oldest first.</summary>
    public Draft CreateReply(Account account, MessageSummary original, MessageContent? content, bool replyAll, QuoteTexts texts, IReadOnlyList<string> parentReferences)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(parentReferences);
        var (to, cc) = ComposeRules.ReplyRecipients(original.From, original.To, content?.Cc ?? [], account.EmailAddress, replyAll);
        return Empty(account) with
        {
            To = ComposeRules.FormatRecipients(to),
            Cc = ComposeRules.FormatRecipients(cc),
            Subject = ComposeRules.ReplySubject(original.Subject),
            Body = ReplySignature(account).Text + ComposeRules.Quote(texts.ReplyHeader, content?.PlainText ?? original.Preview),
            HtmlBody = ReplySignature(account).Html + ComposeRules.QuoteHtml(texts.ReplyHeader, content?.Html, content?.PlainText ?? original.Preview),
            InReplyTo = original.MessageIdHeader,
            References = ComposeRules.ReplyReferences(parentReferences, original.MessageIdHeader),
            RepliedMessage = original.Key,
        };
    }

    /// <summary>
    /// Prepares a forward, downloading the original attachments so they travel with it. Attachments that
    /// could not be downloaded are left out silently: prefer <see cref="PrepareForwardAsync"/>, which says so.
    /// </summary>
    public async Task<Draft> CreateForwardAsync(Account account, MessageSummary original, MessageContent? content, QuoteTexts texts, CancellationToken cancellationToken) =>
        (await PrepareForwardAsync(account, original, content, texts, cancellationToken).ConfigureAwait(false)).Draft;

    /// <summary>Prepares a forward, downloading the original attachments so they travel with it, and tells which ones could not.</summary>
    public async Task<ForwardDraft> PrepareForwardAsync(Account account, MessageSummary original, MessageContent? content, QuoteTexts texts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(texts);
        var wanted = content?.Attachments ?? [];
        var attachments = new List<DraftAttachment>();
        var carried = new HashSet<int>();
        var report = new SyncReport(SyncStatus.Success);
        var tooLarge = wanted.Sum(a => a.Size) > ComposeRules.MaxAttachmentBytes;
        if (wanted.Count > 0 && !tooLarge)
        {
            var folder = await _mail.GetFolderAsync(original.FolderId, cancellationToken).ConfigureAwait(false);
            if (folder is null)
            {
                report = new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError);
            }
            else
            {
                report = await _access.RunAsync(account.Id, async (_, session, ct) =>
                {
                    if (await session.SelectForReadingAsync(folder.Path, ct).ConfigureAwait(false) != original.UidValidity)
                    {
                        // The folder was rebuilt on the server: the UID may be another message now.
                        return new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError);
                    }

                    var parts = await AttachmentParts.ResolveAsync(session, original.Uid, wanted, ct).ConfigureAwait(false);
                    for (var i = 0; i < parts.Count; i++)
                    {
                        if (parts[i].PartSpecifier is not { } part)
                        {
                            continue;
                        }

                        using var buffer = new MemoryStream();
                        if (await session.CopyPartAsync(original.Uid, part, buffer, ct).ConfigureAwait(false))
                        {
                            attachments.Add(new DraftAttachment(parts[i].FileName, parts[i].ContentType, buffer.ToArray()));
                            carried.Add(i);
                        }
                    }

                    return new SyncReport(SyncStatus.Success);
                }, cancellationToken).ConfigureAwait(false);
            }
        }

        var draft = Empty(account) with
        {
            Subject = ComposeRules.ForwardSubject(original.Subject),
            Body = ReplySignature(account).Text + "\n\n" + texts.ForwardHeader + "\n\n" + (content?.PlainText ?? original.Preview),
            HtmlBody = ReplySignature(account).Html + ComposeRules.QuoteHtml(texts.ForwardHeader, content?.Html, content?.PlainText ?? original.Preview),
            Attachments = attachments,
        };
        return new ForwardDraft(draft, report, [.. wanted.Where((_, i) => !carried.Contains(i))]) { AttachmentsTooLarge = tooLarge };
    }

    public Task<Draft> SaveAsync(Draft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return _drafts.SaveAsync(draft with { UpdatedAt = _time.GetUtcNow() }, cancellationToken);
    }

    public Task<IReadOnlyList<Draft>> ListAsync(AccountId accountId, CancellationToken cancellationToken) => _drafts.ListAsync(accountId, cancellationToken);

    public Task<Draft?> GetAsync(DraftId id, CancellationToken cancellationToken) => _drafts.GetAsync(id, cancellationToken);

    public Task DiscardAsync(DraftId id, CancellationToken cancellationToken) =>
        id.Value == 0 ? Task.CompletedTask : _drafts.DeleteAsync(id, cancellationToken);

    private Draft Empty(Account account) => new(
        new DraftId(0),
        account.Id,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        [],
        ComposeRules.NewMessageId(account.EmailAddress),
        null,
        [],
        null,
        _time.GetUtcNow());
}
