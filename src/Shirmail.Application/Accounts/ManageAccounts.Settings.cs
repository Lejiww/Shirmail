// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Accounts;

/// <summary>New user name, servers and (when given) password of a password account.</summary>
public sealed record AccountConnectionChange(string UserName, ServerEndpoint Incoming, ServerEndpoint Outgoing, string? NewPassword);

/// <summary>
/// Everything the settings of an account save at once: how it is named, signed and shown, and, when given,
/// its connection (<see cref="Connection"/>) and an image chosen for it (<see cref="CustomImage"/>).
/// </summary>
public sealed record AccountSettingsChange(
    string DisplayName,
    bool SaveSentCopy,
    string Signature,
    bool SignatureOnReplies,
    int? ColorIndex,
    bool NotifyNewMail,
    string MenuName,
    AccountPictureKind Picture,
    bool UseGravatar)
{
    public AccountConnectionChange? Connection { get; init; }

    public byte[]? CustomImage { get; init; }

    /// <summary>The signature as formatted (HTML, images inside); empty: <see cref="Signature"/> is used as it is.</summary>
    public string SignatureHtml { get; init; } = string.Empty;
}

public enum AccountSettingsStatus
{
    /// <summary>Everything was saved.</summary>
    Saved,

    AccountNotFound,

    /// <summary>A value was refused (see <see cref="AccountSettingsResult.Problem"/>); nothing was saved.</summary>
    Invalid,

    /// <summary>The new connection was not accepted (see <see cref="AccountSettingsResult.Connection"/>); nothing was saved.</summary>
    ConnectionFailed,

    /// <summary>
    /// The image could not be written: the other settings were put back as they were, the connection (tested and
    /// saved first) stays changed.
    /// </summary>
    PictureNotSaved,
}

/// <summary>The value an account's settings refused.</summary>
public enum AccountSettingsProblem
{
    None,
    DisplayNameTooLong,
    SignatureTooLong,
    MenuNameTooLong,
    ColorOutOfRange,
    PictureUnknown,
    ImageInvalid,
    ConnectionNotEditable,
}

/// <summary>What saving an account's settings did, with the account as saved when it went through.</summary>
public sealed record AccountSettingsResult(
    AccountSettingsStatus Status,
    Account? Account = null,
    AccountSettingsProblem Problem = AccountSettingsProblem.None,
    ConnectionCheck? Connection = null)
{
    public bool Saved => Status == AccountSettingsStatus.Saved;
}

public sealed partial class ManageAccounts
{
    /// <summary>Longest display name accepted.</summary>
    public const int MaxDisplayNameLength = 200;

    /// <summary>
    /// Saves an account's settings together, so that a refusal never leaves them half saved:
    /// <list type="number">
    /// <item>every value is checked first; one refused and nothing is saved;</item>
    /// <item>a new connection is tested, then saved (<see cref="EditAccountConnection.SaveAsync"/>); refused and nothing else is saved;</item>
    /// <item>the name, signature, colour, notifications and picture are saved in one write;</item>
    /// <item>last, the image chosen; if it cannot be written, the previous step is undone.</item>
    /// </list>
    /// Once something is written, the rest is written even if the caller gives up.
    /// </summary>
    public async Task<AccountSettingsResult> SaveSettingsAsync(AccountId id, AccountSettingsChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var account = await _accounts.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (account is null)
        {
            return new AccountSettingsResult(AccountSettingsStatus.AccountNotFound);
        }

        var problem = Validate(account, change);
        if (problem != AccountSettingsProblem.None)
        {
            return new AccountSettingsResult(AccountSettingsStatus.Invalid, Problem: problem);
        }

        cancellationToken.ThrowIfCancellationRequested();
        ConnectionCheck? check = null;
        if (change.Connection is { } connection)
        {
            check = await _connection!.SaveAsync(id, connection.UserName, connection.Incoming, connection.Outgoing, connection.NewPassword, cancellationToken).ConfigureAwait(false);
            if (!check.Succeeded)
            {
                return new AccountSettingsResult(AccountSettingsStatus.ConnectionFailed, Connection: check);
            }

            account = await _accounts.GetAsync(id, CancellationToken.None).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The account disappeared while its settings were saved.");
        }

        var updated = Applied(account, change);
        if (updated != account)
        {
            await _accounts.UpdateAsync(updated, CancellationToken.None).ConfigureAwait(false);
        }

        if (change.CustomImage is { } image && _pictures is not null)
        {
            try
            {
                await _pictures.SetCustomImageAsync(id, image, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (updated != account)
                {
                    await _accounts.UpdateAsync(account, CancellationToken.None).ConfigureAwait(false);
                }

                LogPictureNotSaved(id, ex.GetType().Name);
                return new AccountSettingsResult(AccountSettingsStatus.PictureNotSaved, account, Connection: check);
            }
        }

        return new AccountSettingsResult(AccountSettingsStatus.Saved, updated, Connection: check);
    }

    private AccountSettingsProblem Validate(Account account, AccountSettingsChange change) =>
        (change.DisplayName ?? string.Empty).Trim().Length > MaxDisplayNameLength ? AccountSettingsProblem.DisplayNameTooLong
        : NormalizedSignature(change.Signature).Length > Account.MaxSignatureLength ? AccountSettingsProblem.SignatureTooLong
        : (change.SignatureHtml ?? string.Empty).Length > Account.MaxSignatureHtmlLength ? AccountSettingsProblem.SignatureTooLong
        : (change.MenuName ?? string.Empty).Trim().Length > Account.MaxMenuNameLength ? AccountSettingsProblem.MenuNameTooLong
        : change.ColorIndex is < 0 or >= Account.ColorCount ? AccountSettingsProblem.ColorOutOfRange
        : !Enum.IsDefined(change.Picture) ? AccountSettingsProblem.PictureUnknown
        : change.CustomImage is { } image && !AccountPictures.IsImage(image) ? AccountSettingsProblem.ImageInvalid
        : change.Connection is not null && (_connection is null || account.UsesOAuth) ? AccountSettingsProblem.ConnectionNotEditable
        : AccountSettingsProblem.None;

    /// <summary>The account with the settings of <paramref name="change"/>, trimmed and normalized.</summary>
    private static Account Applied(Account account, AccountSettingsChange change) => account with
    {
        DisplayName = (change.DisplayName ?? string.Empty).Trim(),
        SaveSentCopy = change.SaveSentCopy,
        Signature = NormalizedSignature(change.Signature),
        SignatureHtml = ComposeRules.CleanSignatureHtml(change.SignatureHtml),
        SignatureOnReplies = change.SignatureOnReplies,
        ColorIndex = change.ColorIndex,
        NotifyNewMail = change.NotifyNewMail,
        MenuName = (change.MenuName ?? string.Empty).Trim(),
        Picture = change.Picture,
        UseGravatar = change.UseGravatar && !account.UsesOAuth,
    };

    private static string NormalizedSignature(string? signature) =>
        (signature ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Image of account {AccountId} could not be written ({ExceptionType}); its other settings were put back")]
    private partial void LogPictureNotSaved(AccountId accountId, string exceptionType);
}
