// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Folders and subfolders: a tree in the navigation (folded by default, its state remembered, a folded folder counting
/// what its subfolders hold), and folders created, renamed, moved and deleted from their menu, mail always kept.
/// </summary>
public sealed class FolderTreeUiTests
{
    private static UiHarness Harness(AppTheme theme, string language)
    {
        var harness = new UiHarness(language, theme);
        var acme = harness.Server.Add("Clients/Acme", SpecialFolder.None);
        harness.Server.Add("Clients/Acme/2024", SpecialFolder.None);
        harness.Server.Add("INBOX/Projects", SpecialFolder.None);
        acme.Add("Acme", "billing@acme.example.org", "Invoice 12", "Please find the invoice.", UiHarness.Now.AddDays(-1));
        acme.Add("Acme", "billing@acme.example.org", "Invoice 13", "Please find the invoice.", UiHarness.Now.AddDays(-2));
        UiHarness.Run(harness.AddAccountAsync);
        return harness;
    }

    private static FolderItemViewModel Row(MailboxViewModel mailbox, string path) =>
        mailbox.SystemFolders.Concat(mailbox.UserFolders).Single(f => f.Folder.Path == path);

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Subfolders_are_shown_as_a_tree_folded_by_default_with_their_count_on_the_parent(AppTheme theme, string language)
    {
        using var harness = Harness(theme, language);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        var mailbox = shell.Mailbox!;
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";
        UiHarness.Pump();

        // Subfolders sit below their parent (an inbox subfolder under the inbox), hidden while it is folded.
        var clients = Row(mailbox, "Clients");
        var acme = Row(mailbox, "Clients/Acme");
        var projects = Row(mailbox, "INBOX/Projects");
        Assert.Contains(projects, mailbox.SystemFolders);
        Assert.Equal("Projects", projects.Name);
        Assert.True(clients.HasChildren);
        Assert.Equal(1, acme.Depth);
        Assert.Equal("Acme", acme.Name);
        Assert.False(acme.IsShown);
        Assert.False(projects.IsShown);
        var list = UiHarness.Find<ListBox>(window, "UserFolderList");
        Assert.False(list.ContainerFromItem(acme)!.IsVisible);

        // Folded, the parent counts the unread messages of its subfolders; unfolded, each folder counts its own.
        UiHarness.WaitUntil(() => clients.BadgeText == "2", "count of the subfolders on the folded parent");
        clients.ToggleExpandedCommand.Execute(null);
        acme.ToggleExpandedCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(acme.IsShown);
        Assert.True(Row(mailbox, "Clients/Acme/2024").IsShown);
        Assert.Null(clients.BadgeText);
        Assert.Equal("2", acme.BadgeText);
        Assert.True(list.ContainerFromItem(acme)!.IsVisible);
        Assert.Equal(harness.Localizer.Format("folder.collapse", ("folder", "Clients")), clients.ToggleName);
        UiHarness.Capture(window, $"folders-tree-{suffix}");

        // The state is kept on this computer.
        var expanded = UiHarness.Run(() => harness.Queries.GetExpandedFoldersAsync(CancellationToken.None));
        Assert.Contains(clients.Folder.Id, expanded);
        Assert.Contains(acme.Folder.Id, expanded);

        // From the keyboard: ← folds the folder selected, → unfolds it.
        mailbox.SelectedFolder = clients;
        UiHarness.Pump();
        Assert.Same(clients, list.SelectedItem);
        list.ContainerFromItem(clients)!.Focus();
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowLeft, Avalonia.Input.RawInputModifiers.None);
        UiHarness.Pump();
        Assert.False(clients.IsExpanded);
        Assert.False(acme.IsShown);
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowRight, Avalonia.Input.RawInputModifiers.None);
        UiHarness.Pump();
        Assert.True(clients.IsExpanded);

        // The menu of a folder; special folders cannot be renamed, moved or deleted.
        var owner = list.ContainerFromItem(clients)!.GetVisualDescendants().OfType<Control>().First(c => c.ContextMenu is not null);
        owner.ContextMenu!.Open(owner);
        UiHarness.Pump();
        Assert.Equal(
            [harness.Localizer["folder.menu.newSubfolder"], harness.Localizer["folder.menu.newFolder"], harness.Localizer["folder.menu.rename"], harness.Localizer["folder.menu.move"], harness.Localizer["folder.menu.delete"]],
            owner.ContextMenu.Items.OfType<MenuItem>().Where(i => i.IsVisible).Select(i => i.Header as string));
        UiHarness.Capture(window, $"folders-menu-{suffix}");
        owner.ContextMenu.Close();
        var inboxRow = UiHarness.Find<ListBox>(window, "SystemFolderList").ContainerFromIndex(0)!;
        var inboxOwner = inboxRow.GetVisualDescendants().OfType<Control>().First(c => c.ContextMenu is not null);
        inboxOwner.ContextMenu!.Open(inboxOwner);
        UiHarness.Pump();
        // A folder with unread messages offers to mark them all read, first.
        var inboxItems = inboxOwner.ContextMenu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToList();
        Assert.Equal(mailbox.SystemFolders[0].HasUnread ? 3 : 2, inboxItems.Count);
        inboxOwner.ContextMenu.Close();

        // Marked read from its menu, without being opened: Acme has no unread message left, the folder open is unchanged.
        var opened = mailbox.SelectedFolder;
        Assert.True(acme.HasUnread);
        var acmeOwner = list.ContainerFromItem(acme)!.GetVisualDescendants().OfType<Control>().First(c => c.ContextMenu is not null);
        acmeOwner.ContextMenu!.Open(acmeOwner);
        UiHarness.Pump();
        var markRead = acmeOwner.ContextMenu.Items.OfType<MenuItem>().First(i => i.IsVisible);
        Assert.Equal(harness.Localizer["folder.menu.markRead"], markRead.Header);
        acmeOwner.ContextMenu.Close();
        UiHarness.Run(() => shell.MarkFolderReadCommand.ExecuteAsync(acme));
        UiHarness.WaitUntil(() => !Row(mailbox, "Clients/Acme").HasUnread, "Acme read");
        // The server is told, although the folder was never opened here: nothing comes back as unread at the next check.
        harness.WaitForServer();
        Assert.All(harness.Server["Clients/Acme"].Messages.Values, m => Assert.True(m.Message.Flags.HasFlag(MessageMarks.Seen)));
        Assert.Same(opened, mailbox.SelectedFolder);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Folders_are_created_renamed_moved_and_deleted_their_mail_going_to_the_trash(AppTheme theme, string language)
    {
        using var harness = Harness(theme, language);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";

        // New subfolder: the name is checked as it is typed, the new folder shown at once.
        UiHarness.Run(() => shell.NewFolderCommand.ExecuteAsync(Row(mailbox, "Clients")));
        var create = Assert.IsType<FolderDialogViewModel>(shell.Overlay);
        UiHarness.Pump();
        Assert.Equal(harness.Localizer.Format("folder.dialog.where.below", ("folder", "Clients")), create.WhereText);
        create.FolderName = "a/b";
        Assert.True(create.HasProblem);
        Assert.False(create.ConfirmCommand.CanExecute(null));
        create.FolderName = "Invoices";
        Assert.False(create.HasProblem);
        UiHarness.Pump();
        UiHarness.Capture(window, $"folders-new-{suffix}");
        UiHarness.Run(() => create.ConfirmCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.Overlay is null && mailbox.UserFolders.Any(f => f.Folder.Path == "Clients/Invoices"), "new subfolder listed");
        Assert.True(harness.Server["Clients/Invoices"] is not null);
        Assert.True(Row(mailbox, "Clients/Invoices").IsShown);

        // Rename: the subfolders follow.
        UiHarness.Run(() => shell.RenameFolderCommand.ExecuteAsync(Row(mailbox, "Clients/Acme")));
        var rename = Assert.IsType<FolderDialogViewModel>(shell.Overlay);
        Assert.Equal("Acme", rename.FolderName);
        Assert.False(rename.ConfirmCommand.CanExecute(null));
        rename.FolderName = "Acme Corp";
        UiHarness.Run(() => rename.ConfirmCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => mailbox.UserFolders.Any(f => f.Folder.Path == "Clients/Acme Corp/2024"), "renamed with its subfolder");
        Assert.Equal(2, harness.Server["Clients/Acme Corp"].Messages.Count);

        // Move to the top of the account.
        UiHarness.Run(() => shell.MoveFolderCommand.ExecuteAsync(Row(mailbox, "Clients/Acme Corp")));
        var move = Assert.IsType<FolderDialogViewModel>(shell.Overlay);
        Assert.DoesNotContain(move.Places, p => p.Id == Row(mailbox, "Clients/Acme Corp/2024").Folder.Id);
        move.SelectedPlace = move.Places[0];
        Assert.Equal(harness.Localizer["folder.dialog.where.top"], move.WhereText);
        UiHarness.Pump();
        UiHarness.Capture(window, $"folders-move-{suffix}");
        UiHarness.Run(() => move.ConfirmCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => mailbox.UserFolders.Any(f => f.Folder.Path == "Acme Corp/2024"), "moved to the top");

        // Delete: said first, the messages go to the Trash, then the folders are deleted.
        var deleting = shell.DeleteFolderCommand.ExecuteAsync(Row(mailbox, "Acme Corp"));
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "deletion explained");
        var confirm = (ConfirmViewModel)shell.Overlay!;
        Assert.Contains(harness.Localizer.Plural("folder.delete.subfolders", 1), confirm.Message, StringComparison.Ordinal);
        Assert.Contains(harness.Localizer.Plural("folder.delete.messages", 2), confirm.Message, StringComparison.Ordinal);
        UiHarness.Pump();
        UiHarness.Capture(window, $"folders-delete-{suffix}");
        confirm.ConfirmCommand.Execute(null);
        UiHarness.Run(() => deleting);
        UiHarness.WaitUntil(() => !mailbox.UserFolders.Any(f => f.Folder.Path.StartsWith("Acme Corp", StringComparison.Ordinal)), "folders gone");
        Assert.Equal(2, harness.Server["Trash"].Messages.Count(m => m.Value.Message.Subject.StartsWith("Invoice", StringComparison.Ordinal)));
        window.Close();
    }

    [AvaloniaFact]
    public void The_clean_up_of_a_folder_includes_its_subfolders_and_lists_show_full_paths()
    {
        using var harness = Harness(AppTheme.Light, "en");
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        Assert.Contains(page.Folders, f => f.Label == "Clients › Acme › 2024");
        page.SelectedFolder = page.Folders.Single(f => f.Label == "Clients");
        Assert.True(page.CanIncludeSubfolders);
        Assert.True(page.IncludeSubfolders);
        page.SelectedFolder = page.Folders.Single(f => f.Label == "Factures");
        Assert.False(page.CanIncludeSubfolders);
        page.CloseCommand.Execute(null);

        // "Move to" names each folder with its parents.
        Assert.Contains(shell.Mailbox!.MoveTargets, f => f.FullName == "Clients › Acme");
        window.Close();
    }

    [AvaloniaFact]
    public void Special_folders_are_not_renamed_and_a_refused_change_is_said_in_the_dialog()
    {
        using var harness = Harness(AppTheme.Light, "en");
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        UiHarness.Run(() => shell.RenameFolderCommand.ExecuteAsync(Row(mailbox, "INBOX")));
        Assert.Null(shell.Overlay);

        harness.Server.RefuseWrites = true;
        UiHarness.Run(() => shell.NewFolderCommand.ExecuteAsync(null));
        var create = Assert.IsType<FolderDialogViewModel>(shell.Overlay);
        create.FolderName = "Later";
        UiHarness.Run(() => create.ConfirmCommand.ExecuteAsync(null));
        Assert.Same(create, shell.Overlay);
        Assert.Equal(harness.Localizer["folder.failed"], create.ProblemText);
        window.Close();
    }
}
