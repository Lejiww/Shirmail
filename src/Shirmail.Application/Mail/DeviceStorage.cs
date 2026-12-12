// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Mail;

/// <summary>What the messages of an account kept for reading offline take on this device.</summary>
public sealed record AccountStorage(AccountId AccountId, string EmailAddress, int Messages, long Bytes);

/// <summary>
/// The room taken on this device by the messages kept for reading offline, account by account, and the way to
/// give it back. Nothing is removed from the mail server: a message freed is read from it again when opened.
/// </summary>
public sealed partial class DeviceStorage
{
    private readonly IAccountRepository _accounts;
    private readonly IMailStore _store;
    private readonly ILogger<DeviceStorage> _logger;

    public DeviceStorage(IAccountRepository accounts, IMailStore store, ILogger<DeviceStorage> logger)
    {
        _accounts = accounts;
        _store = store;
        _logger = logger;
    }

    /// <summary>Every account, in its order, with what it keeps on this device (possibly nothing).</summary>
    public async Task<IReadOnlyList<AccountStorage>> ListAsync(CancellationToken cancellationToken)
    {
        var accounts = await _accounts.ListAsync(cancellationToken).ConfigureAwait(false);
        var stored = (await _store.GetStoredContentAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(s => s.AccountId);
        return [.. accounts.Select(a => stored.TryGetValue(a.Id, out var kept)
            ? new AccountStorage(a.Id, a.EmailAddress, kept.Messages, kept.Bytes)
            : new AccountStorage(a.Id, a.EmailAddress, 0, 0))];
    }

    /// <summary>Removes from this device the contents kept for an account; returns how many messages were freed.</summary>
    public async Task<int> FreeAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var removed = await _store.RemoveStoredContentAsync(accountId, cancellationToken).ConfigureAwait(false);
        LogFreed(accountId, removed);
        return removed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: {Count} message contents removed from this device")]
    private partial void LogFreed(AccountId accountId, int count);
}
