// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

// The accounts kept in an encrypted file, to carry them to another device.
public sealed partial class SettingsViewModel
{
    public AccountTransfer? AccountTransfer { get; init; }

    /// <summary>The accounts can be saved to a file and read back: the device has file dialogs.</summary>
    public bool HasAccountsBackup => Files is not null && AccountTransfer is not null;

    /// <summary>The passphrase that protects the file written, or opens the file read. Never stored.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveAccounts), nameof(CanRestoreAccounts))]
    [NotifyCanExecuteChangedFor(nameof(SaveAccountsCommand), nameof(RestoreAccountsCommand))]
    public partial string AccountsPassphrase { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveAccounts), nameof(CanRestoreAccounts))]
    [NotifyCanExecuteChangedFor(nameof(SaveAccountsCommand), nameof(RestoreAccountsCommand))]
    public partial bool IsAccountsBackupBusy { get; set; }

    public bool CanSaveAccounts => !IsAccountsBackupBusy && AccountsBackup.IsAcceptablePassphrase(AccountsPassphrase);

    public bool CanRestoreAccounts => !IsAccountsBackupBusy && AccountsPassphrase.Length > 0;

    /// <summary>What the last save or restore of the accounts did, in a sentence (empty: nothing yet).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccountsBackupStatus))]
    public partial string AccountsBackupStatus { get; set; } = string.Empty;

    public bool HasAccountsBackupStatus => AccountsBackupStatus.Length > 0;

    /// <summary>Accounts were created from a file: the window shows them.</summary>
    public event EventHandler<IReadOnlyList<Account>>? AccountsRestored;

    /// <summary>Writes every account, with its password or sign-in, to a file encrypted with the passphrase.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveAccounts))]
    private async Task SaveAccountsAsync()
    {
        if (Files is not { } files || AccountTransfer is not { } transfer)
        {
            return;
        }

        IsAccountsBackupBusy = true;
        try
        {
            var export = await transfer.ExportAsync(AccountsPassphrase, CancellationToken.None);
            if (export.Status != AccountTransferStatus.Done)
            {
                AccountsBackupStatus = _localizer[$"settings.backup.accounts.status.{export.Status}"];
                return;
            }

            var target = await files.SaveFileAsync(_localizer["settings.backup.accounts.save"], AccountsBackup.FileName(DateTimeOffset.Now), CancellationToken.None);
            if (target is null)
            {
                return;
            }

            await using (target)
            {
                await target.WriteAsync(export.Content, CancellationToken.None);
            }

            AccountsPassphrase = string.Empty;
            AccountsBackupStatus = _localizer.Plural("settings.backup.accounts.saved", export.Accounts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSaveFailed(ex.GetType().Name);
            AccountsBackupStatus = _localizer["settings.backup.saveFailed"];
        }
        finally
        {
            IsAccountsBackupBusy = false;
        }
    }

    /// <summary>Creates the accounts of a file that are not here yet; an account already here is left as it is.</summary>
    [RelayCommand(CanExecute = nameof(CanRestoreAccounts))]
    private async Task RestoreAccountsAsync()
    {
        if (Files is not { } files || AccountTransfer is not { } transfer)
        {
            return;
        }

        var picked = await files.PickFilesAsync(_localizer["settings.backup.accounts.restore"], CancellationToken.None);
        if (picked.Count == 0)
        {
            return;
        }

        IsAccountsBackupBusy = true;
        try
        {
            var import = await transfer.ImportAsync(picked[0].Content, AccountsPassphrase, CancellationToken.None);
            if (import.Status != AccountTransferStatus.Done)
            {
                AccountsBackupStatus = _localizer[$"settings.backup.accounts.status.{import.Status}"];
                if (import.Added.Count > 0)
                {
                    AccountsRestored?.Invoke(this, import.Added);
                }

                return;
            }

            AccountsPassphrase = string.Empty;
            var parts = new List<string> { _localizer.Plural("settings.backup.accounts.restored", import.Added.Count) };
            if (import.AlreadyThere > 0)
            {
                parts.Add(_localizer.Plural("settings.backup.accounts.alreadyThere", import.AlreadyThere));
            }

            if (import.Unusable > 0)
            {
                parts.Add(_localizer.Plural("settings.backup.accounts.unusable", import.Unusable));
            }

            AccountsBackupStatus = string.Join(' ', parts);
            if (import.Added.Count > 0)
            {
                AccountsRestored?.Invoke(this, import.Added);
            }
        }
        finally
        {
            IsAccountsBackupBusy = false;
        }
    }
}
