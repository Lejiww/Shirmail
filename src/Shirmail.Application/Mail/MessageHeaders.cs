// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>The full headers of a message and what they say about its origin; <see cref="Report"/> tells why they are missing.</summary>
public sealed record MessageHeadersResult(SyncReport Report, IReadOnlyList<HeaderField> Headers, OriginReport? Origin)
{
    public bool Succeeded => Report.Succeeded && Origin is not null;
}

/// <summary>
/// Use case: "Message details". Downloads the header section of a message from the server (it is
/// not kept in the cache: one small request, only when asked) and analyses its origin: SPF, DKIM,
/// DMARC as written by the receiving server (trusted only when it is the account's incoming
/// server or a known receiving server of that provider), the route through the servers, and sender identities.
/// Nothing is looked up on the network beyond the user's own mail server.
/// </summary>
public sealed class MessageHeaders
{
    private readonly IMailStore _store;
    private readonly MailAccess _access;

    public MessageHeaders(IMailStore store, MailAccess access)
    {
        _store = store;
        _access = access;
    }

    public async Task<MessageHeadersResult> LoadAsync(AccountId accountId, MessageKey key, CancellationToken cancellationToken)
    {
        var summary = await _store.GetMessageAsync(key, cancellationToken).ConfigureAwait(false);
        var folder = summary is null ? null : await _store.GetFolderAsync(summary.FolderId, cancellationToken).ConfigureAwait(false);
        if (summary is null || folder is null)
        {
            return new MessageHeadersResult(new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError), [], null);
        }

        IReadOnlyList<HeaderField>? headers = null;
        string? incomingHost = null;
        var report = await _access.RunAsync(accountId, async (account, session, ct) =>
        {
            incomingHost = account.Incoming.Host;
            if (await session.SelectForReadingAsync(folder.Path, ct).ConfigureAwait(false) != summary.UidValidity)
            {
                return new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError);
            }

            headers = await session.FetchHeadersAsync(summary.Uid, ct).ConfigureAwait(false);
            return headers is null ? new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError) : new SyncReport(SyncStatus.Success);
        }, cancellationToken).ConfigureAwait(false);

        return report.Succeeded && headers is not null
            ? new MessageHeadersResult(report, headers, MessageOrigin.Analyse(headers, incomingHost))
            : new MessageHeadersResult(report, [], null);
    }
}
