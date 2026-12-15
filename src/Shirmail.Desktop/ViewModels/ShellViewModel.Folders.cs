// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Folders and subfolders created, renamed, moved and deleted from the navigation.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Folders can be created, renamed, moved and deleted (the folder menu offers it).</summary>
    public bool CanManageFolders => _services.Folders is not null;

    public bool CanCreateFolder => CanManageFolders;

    /// <summary>
    /// "New folder…" where a folder is chosen: the dialog is asked over what is shown (a page comes back once it is
    /// answered), the folder is created and the navigation lists it before it is returned.
    /// </summary>
    public async Task<Domain.Mail.MailFolder?> CreateFolderAsync(AccountId accountId)
    {
        if (_services.Folders is not { } manage)
        {
            return null;
        }

        var folders = await _services.Mail.GetFoldersAsync(accountId, CancellationToken.None);
        var dialog = new FolderDialogViewModel(FolderDialogMode.Create, accountId, null, folders, manage, _services.Localizer);
        var closed = new TaskCompletionSource<Domain.Mail.MailFolder?>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.CloseRequested += (_, _) => closed.TrySetResult(dialog.Result);
        var created = await AskAsync(dialog, h => dialog.CloseRequested += h, closed.Task);
        if (created is not null)
        {
            await FoldersChangedAsync(accountId, created, null);
        }

        return created;
    }

    /// <summary>A new folder below the one given (none: at the top of the account shown).</summary>
    [RelayCommand]
    private Task NewFolderAsync(FolderItemViewModel? parent) =>
        OpenFolderDialogAsync(FolderDialogMode.Create, parent?.Folder.AccountId ?? Mailbox?.Account.Id, parent?.Folder);

    /// <summary>A new folder at the top of the account of the folder given (or of the account shown).</summary>
    [RelayCommand]
    private Task NewTopFolderAsync(FolderItemViewModel? anyFolder) =>
        OpenFolderDialogAsync(FolderDialogMode.Create, anyFolder?.Folder.AccountId ?? Mailbox?.Account.Id, null);

    /// <summary>Every message of a folder marked read from its menu, without opening it.</summary>
    [RelayCommand]
    private async Task MarkFolderReadAsync(FolderItemViewModel? folder)
    {
        if (folder is null || Mailbox is not { } mailbox)
        {
            return;
        }

        await mailbox.MarkFolderReadAsync(folder);
        await RefreshAccountCountersAsync(CancellationToken.None);
    }

    /// <summary>
    /// "Empty" on the Trash or the Spam folder: its messages are counted on the server, and deleted for good
    /// only once the user has confirmed with that number in front of them.
    /// </summary>
    [RelayCommand]
    private async Task EmptyFolderAsync(FolderItemViewModel? item)
    {
        if (item is not { CanEmpty: true } || _services.Cleanup is not { } cleanup)
        {
            return;
        }

        var localizer = _services.Localizer;
        var folder = item.Folder;
        Notify(localizer["cleanup.counting"]);
        try
        {
            var all = new Application.Mail.CleanupTarget(folder.AccountId, [folder.Id], new Application.Mail.MailSearch { ExcludeFlagged = false });
            var (status, count) = await Task.Run(() => cleanup.CountAsync(all, CancellationToken.None));
            if (status != Application.Mail.SyncStatus.Success)
            {
                Notify(localizer[$"cleanup.failed.{status}"]);
                return;
            }

            if (count == 0)
            {
                Notify(localizer.Format("folder.empty.nothing", ("folder", item.FullName)));
                return;
            }

            var text = localizer.Format("folder.empty.text", ("count", localizer.Plural("cleanup.messages", count)), ("folder", item.FullName));
            if (!await ConfirmAsync(localizer.Format("folder.empty.title", ("folder", item.FullName)), text, localizer["folder.empty.confirm"], destructive: true))
            {
                return;
            }

            Notify(localizer["folder.empty.working"]);
            var result = await Task.Run(() => cleanup.EmptyAsync(folder.AccountId, folder.Id, null, CancellationToken.None));
            await AfterCleanupAsync(CancellationToken.None);
            await RefreshAccountCountersAsync(CancellationToken.None);
            Notify(result.Succeeded
                ? localizer.Plural("folder.empty.done", result.Done)
                : localizer.Format("cleanup.partial", ("done", result.Done.ToString("N0", localizer.Culture)), ("reason", localizer[$"cleanup.failed.{result.Status}"])));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Notify(localizer["cleanup.failed.ServerError"]);
        }
    }

    [RelayCommand]
    private Task RenameFolderAsync(FolderItemViewModel? folder) =>
        folder is null ? Task.CompletedTask : OpenFolderDialogAsync(FolderDialogMode.Rename, folder.Folder.AccountId, folder.Folder);

    [RelayCommand]
    private Task MoveFolderAsync(FolderItemViewModel? folder) =>
        folder is null ? Task.CompletedTask : OpenFolderDialogAsync(FolderDialogMode.Move, folder.Folder.AccountId, folder.Folder);

    private async Task OpenFolderDialogAsync(FolderDialogMode mode, AccountId? account, Domain.Mail.MailFolder? folder)
    {
        if (_services.Folders is not { } manage || account is not { } accountId)
        {
            return;
        }

        if (mode != FolderDialogMode.Create && folder is { IsSystem: true })
        {
            Notify(_services.Localizer["folder.problem.SpecialFolder"]);
            return;
        }

        var folders = await _services.Mail.GetFoldersAsync(accountId, CancellationToken.None);
        var dialog = new FolderDialogViewModel(mode, accountId, folder, folders, manage, _services.Localizer);
        dialog.CloseRequested += (_, _) =>
        {
            RemoveOverlay(dialog);
            if (dialog.Result is { } done)
            {
                UiTasks.Observe(FoldersChangedAsync(accountId, done, _services.Localizer.Format($"folder.done.{mode}", ("folder", done.Name))));
            }
        };
        Overlay = dialog;
    }

    /// <summary>
    /// Deletes a folder and its subfolders after saying what it means: their messages go to the Trash first (nothing
    /// is destroyed), then the empty folders are deleted on the server.
    /// </summary>
    [RelayCommand]
    private async Task DeleteFolderAsync(FolderItemViewModel? item)
    {
        if (_services.Folders is not { } manage || item is null)
        {
            return;
        }

        var localizer = _services.Localizer;
        var (problem, plan) = await manage.PlanDeleteAsync(item.Folder.Id, CancellationToken.None);
        if (problem != FolderProblem.None || plan is null)
        {
            Notify(localizer[$"folder.problem.{problem}"]);
            return;
        }

        var subfolders = plan.Folders.Count - 1;
        var messages = localizer.Plural("folder.delete.messages", plan.Messages);
        var text = subfolders == 0
            ? localizer.Format("folder.delete.message", ("messages", messages))
            : localizer.Format("folder.delete.messageWithSubfolders", ("subfolders", localizer.Plural("folder.delete.subfolders", subfolders)), ("messages", messages));
        if (!await ConfirmAsync(localizer.Format("folder.delete.title", ("folder", item.FullName)), text, localizer["folder.delete.confirm"], destructive: true))
        {
            return;
        }

        Notify(localizer["folder.delete.working"]);
        var result = await manage.DeleteAsync(item.Folder.Id, null, CancellationToken.None);
        if (Mailbox is { } mailbox && mailbox.SelectedFolder?.Folder is { } shown && Domain.Mail.FolderTree.IsWithin(shown, plan.Folder))
        {
            // The folder shown is gone: back to the inbox.
            mailbox.SelectedFolder = mailbox.SystemFolders.FirstOrDefault();
        }

        await FoldersChangedAsync(
            item.Folder.AccountId,
            null,
            result.Succeeded
                ? localizer.Plural("folder.deleted", result.MovedToTrash)
                : result.Problem != FolderProblem.None ? localizer[$"folder.problem.{result.Problem}"] : localizer["folder.failed"]);
    }

    /// <summary>Folders of an account changed on the server: the navigation reads them again, the folder concerned in view.</summary>
    private async Task FoldersChangedAsync(AccountId accountId, Domain.Mail.MailFolder? reveal, string? notice)
    {
        if (reveal is not null)
        {
            _services.Expansion.Reveal(reveal, await _services.Mail.GetFoldersAsync(accountId, CancellationToken.None));
        }

        if (Mailbox is { } mailbox && (mailbox.Account.Id == accountId || mailbox.IsUnified))
        {
            await mailbox.ReloadFoldersAsync();
        }

        await RefreshAccountCountersAsync(CancellationToken.None);
        if (!string.IsNullOrEmpty(notice))
        {
            Notify(notice);
        }
    }
}
