// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public enum AccountTransferStatus
{
    Done,

    /// <summary>The passphrase is too short to protect a file.</summary>
    WeakPassphrase,

    /// <summary>There is no account to write.</summary>
    NoAccount,

    NotABackup,

    WrongPassphrase,

    SecretVaultUnavailable,
}

/// <summary><paramref name="Content"/>: the encrypted file, when <paramref name="Status"/> is Done.</summary>
public sealed record AccountExport(AccountTransferStatus Status, byte[] Content, int Accounts);

/// <summary>
/// <paramref name="Added"/>: the accounts created. <paramref name="AlreadyThere"/>: accounts of the file whose
/// address is already an account here, left as they are. <paramref name="Unusable"/>: entries that do not
/// describe a valid account.
/// </summary>
public sealed record AccountImport(AccountTransferStatus Status, IReadOnlyList<Account> Added, int AlreadyThere, int Unusable);

/// <summary>
/// Use case: carry the accounts to another device. Writing gathers every account with its secret from the OS
/// credential store into an encrypted accounts file; reading creates the accounts of a file that are not here
/// yet, each with its secret back in the credential store. An account already here is never replaced, and an
/// account whose secret cannot be stored is not created.
/// </summary>
public sealed partial class AccountTransfer
{
    private readonly IAccountRepository _accounts;
    private readonly ISecretVault _vault;
    private readonly TimeProvider _time;
    private readonly ILogger<AccountTransfer> _logger;

    public AccountTransfer(IAccountRepository accounts, ISecretVault vault, TimeProvider time, ILogger<AccountTransfer> logger)
    {
        _accounts = accounts;
        _vault = vault;
        _time = time;
        _logger = logger;
    }

    public async Task<AccountExport> ExportAsync(string passphrase, CancellationToken cancellationToken)
    {
        if (!AccountsBackup.IsAcceptablePassphrase(passphrase))
        {
            return new AccountExport(AccountTransferStatus.WeakPassphrase, [], 0);
        }

        var accounts = await _accounts.ListAsync(cancellationToken).ConfigureAwait(false);
        if (accounts.Count == 0)
        {
            return new AccountExport(AccountTransferStatus.NoAccount, [], 0);
        }

        var entries = new List<AccountBackupEntry>(accounts.Count);
        try
        {
            foreach (var account in accounts)
            {
                var secret = await _vault.GetAsync(new SecretKey(account.Id, SecretPurposeOf(account)), cancellationToken).ConfigureAwait(false);
                entries.Add(ToEntry(account, secret));
            }
        }
        catch (SecretVaultUnavailableException)
        {
            LogVaultUnavailable();
            return new AccountExport(AccountTransferStatus.SecretVaultUnavailable, [], 0);
        }

        // Deriving the key is slow on purpose: off the caller's thread.
        var content = await Task.Run(() => AccountsBackup.Write(entries, passphrase), cancellationToken).ConfigureAwait(false);
        LogExported(entries.Count);
        return new AccountExport(AccountTransferStatus.Done, content, entries.Count);
    }

    public async Task<AccountImport> ImportAsync(ReadOnlyMemory<byte> content, string passphrase, CancellationToken cancellationToken)
    {
        var read = await Task.Run(() => AccountsBackup.Read(content.Span, passphrase), cancellationToken).ConfigureAwait(false);
        if (read.Status != AccountsBackupStatus.Read)
        {
            return new AccountImport(read.Status == AccountsBackupStatus.WrongPassphrase ? AccountTransferStatus.WrongPassphrase : AccountTransferStatus.NotABackup, [], 0, 0);
        }

        var existing = (await _accounts.ListAsync(cancellationToken).ConfigureAwait(false))
            .Select(a => a.EmailAddress)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<Account>();
        var alreadyThere = 0;
        var unusable = 0;
        foreach (var entry in read.Accounts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ToAccount(entry, _time.GetUtcNow()) is not { } account)
            {
                unusable++;
                continue;
            }

            if (!existing.Add(account.EmailAddress))
            {
                alreadyThere++;
                continue;
            }

            var key = new SecretKey(account.Id, SecretPurposeOf(account));
            var secret = account.UsesOAuth ? entry.RefreshToken : entry.Password;
            try
            {
                if (!string.IsNullOrEmpty(secret))
                {
                    await _vault.StoreAsync(key, secret, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (SecretVaultUnavailableException)
            {
                LogVaultUnavailable();
                return new AccountImport(AccountTransferStatus.SecretVaultUnavailable, added, alreadyThere, unusable);
            }

            try
            {
                await _accounts.AddAsync(account, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Do not leave an orphan secret behind, and never hide why the account could not be saved.
                await SecretCleanup.DeleteQuietlyAsync(_vault, key, _logger).ConfigureAwait(false);
                throw;
            }

            added.Add(account);
        }

        LogImported(added.Count, alreadyThere, unusable);
        return new AccountImport(AccountTransferStatus.Done, added, alreadyThere, unusable);
    }

    private static SecretPurpose SecretPurposeOf(Account account) => account.UsesOAuth ? SecretPurpose.RefreshToken : SecretPurpose.Password;

    private static AccountBackupEntry ToEntry(Account account, string? secret) => new()
    {
        DisplayName = account.DisplayName,
        EmailAddress = account.EmailAddress,
        UserName = account.UserName,
        Incoming = ToServer(account.Incoming),
        Outgoing = ToServer(account.Outgoing),
        OAuthProvider = account.OAuthProvider,
        SaveSentCopy = account.SaveSentCopy,
        Signature = account.Signature,
        SignatureHtml = account.SignatureHtml,
        SignatureOnReplies = account.SignatureOnReplies,
        ColorIndex = account.ColorIndex,
        SortOrder = account.SortOrder,
        NotifyNewMail = account.NotifyNewMail,
        Notifications = account.Notifications,
        MenuName = account.MenuName,
        // An image chosen on a device stays on it: the account's own picture is used on the other one.
        Picture = account.Picture == AccountPictureKind.CustomImage ? AccountPictureKind.AccountPhoto : account.Picture,
        UseGravatar = account.UseGravatar,
        Password = account.UsesOAuth ? null : secret,
        RefreshToken = account.UsesOAuth ? secret : null,
    };

    private static AccountBackupServer ToServer(ServerEndpoint endpoint) => new(endpoint.Host, endpoint.Port, endpoint.Security, endpoint.PinnedCertificateSha256);

    /// <summary>The account an entry describes, with a new identity, or null when the entry is not a valid account.</summary>
    private static Account? ToAccount(AccountBackupEntry entry, DateTimeOffset now)
    {
        Account account;
        if (entry.OAuthProvider is { } provider)
        {
            if (!Enum.IsDefined(provider) || !EmailAddress.TryParse(entry.EmailAddress, out _) || entry.DisplayName is { Length: > 200 })
            {
                return null;
            }

            // The servers of a provider are the application's own: those written in the file are not used.
            account = Account.CreateOAuth(provider, entry.DisplayName ?? string.Empty, entry.EmailAddress, now);
        }
        else
        {
            if (entry.Incoming is not { } incoming || entry.Outgoing is not { } outgoing
                || !Enum.IsDefined(incoming.Security) || !Enum.IsDefined(outgoing.Security))
            {
                return null;
            }

            var settings = new ManualAccountSettings(
                entry.DisplayName ?? string.Empty,
                entry.EmailAddress ?? string.Empty,
                entry.UserName ?? string.Empty,
                new ServerEndpoint(incoming.Host, incoming.Port, incoming.Security, incoming.PinnedCertificateSha256),
                new ServerEndpoint(outgoing.Host, outgoing.Port, outgoing.Security, outgoing.PinnedCertificateSha256));
            if (settings.Validate().Count > 0)
            {
                return null;
            }

            account = Account.Create(settings, now) with { SaveSentCopy = entry.SaveSentCopy };
        }

        var signature = entry.Signature ?? string.Empty;
        var signatureHtml = entry.SignatureHtml ?? string.Empty;
        var menuName = (entry.MenuName ?? string.Empty).Trim();
        return account with
        {
            Signature = signature.Length <= Account.MaxSignatureLength ? signature : signature[..Account.MaxSignatureLength],
            SignatureHtml = signatureHtml.Length <= Account.MaxSignatureHtmlLength ? signatureHtml : string.Empty,
            SignatureOnReplies = entry.SignatureOnReplies,
            ColorIndex = entry.ColorIndex is >= 0 and < Account.ColorCount ? entry.ColorIndex : null,
            SortOrder = entry.SortOrder,
            NotifyNewMail = entry.NotifyNewMail,
            Notifications = entry.Notifications,
            MenuName = menuName.Length <= Account.MaxMenuNameLength ? menuName : menuName[..Account.MaxMenuNameLength],
            Picture = entry.Picture is AccountPictureKind.AccountPhoto or AccountPictureKind.DomainIcon ? entry.Picture : AccountPictureKind.AccountPhoto,
            UseGravatar = entry.UseGravatar,
        };
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} accounts written to an accounts file")]
    private partial void LogExported(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Accounts file read: {Added} added, {AlreadyThere} already there, {Unusable} unusable")]
    private partial void LogImported(int added, int alreadyThere, int unusable);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The credential store is unavailable: accounts file not handled")]
    private partial void LogVaultUnavailable();
}
