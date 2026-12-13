// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Icons;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The command bar and the single-key shortcuts of the mail list.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Opens the command bar over the window (Ctrl+K, F1 or "?").</summary>
    [RelayCommand]
    private void OpenCommandBar()
    {
        if (Overlay is not null)
        {
            return;
        }

        var bar = new CommandBarViewModel(CommandBarItems(), _services.Localizer.Culture);
        bar.CloseRequested += (_, _) => RemoveOverlay(bar);
        Overlay = bar;
    }

    /// <summary>
    /// A key typed outside any text field: the single-key shortcuts of the mail. False when the key is not one
    /// of them, or when it does not apply (a page is open, the calendar is shown, there is no account).
    /// </summary>
    public bool TryRunShortcut(string typed)
    {
        if (Overlay is not null || typed.Length != 1)
        {
            return false;
        }

        if (typed == "?")
        {
            OpenCommandBar();
            return true;
        }

        if (IsCalendarShown || Mailbox is not { } mailbox)
        {
            return false;
        }

        ICommand? command = char.ToLowerInvariant(typed[0]) switch
        {
            'j' => mailbox.SelectNextCommand,
            'k' => mailbox.SelectPreviousCommand,
            'r' => mailbox.ReplyCommand,
            'a' => mailbox.ReplyAllCommand,
            'f' => mailbox.ForwardCommand,
            'c' => NewMessageCommand,
            '/' => FocusSearchCommand,
            _ => null,
        };
        if (command is null)
        {
            return false;
        }

        if (command.CanExecute(null))
        {
            command.Execute(null);
        }

        return true;
    }

    private List<CommandBarItem> CommandBarItems()
    {
        var localizer = _services.Localizer;
        var items = new List<CommandBarItem>();
        void Add(string key, IconKind icon, ICommand? command, string shortcut = "", bool when = true)
        {
            if (when && command is not null && command.CanExecute(null))
            {
                items.Add(new CommandBarItem(localizer[key], icon, command, shortcut));
            }
        }

        var mailbox = IsCalendarShown ? null : Mailbox;
        var message = mailbox?.SelectedMessage is not null;
        Add("nav.compose", IconKind.Compose, NewMessageCommand, "C", HasAccounts);
        Add("reading.reply", IconKind.Reply, mailbox?.ReplyCommand, "R", message);
        Add("reading.replyAll", IconKind.ReplyAll, mailbox?.ReplyAllCommand, "A", message);
        Add("reading.forward", IconKind.Forward, mailbox?.ForwardCommand, "F", message);
        Add("menu.archive", IconKind.Archive, mailbox?.ArchiveCommand, "E", message);
        Add("menu.delete", IconKind.Trash, mailbox?.DeleteCommand, localizer["commands.key.delete"], message);
        Add("menu.toggleRead", IconKind.MarkUnread, mailbox?.ToggleReadCommand, "Ctrl+U", message);
        Add("menu.toggleStar", IconKind.StarOutline, mailbox?.ToggleStarCommand, "S", message);
        Add("snooze.action", IconKind.Snoozed, SnoozeCommand, when: message && HasSnooze);
        Add("sender.unsubscribe", IconKind.Bell, UnsubscribeFromSenderCommand, when: message && HasUnsubscribe);
        Add("sender.deleteAll", IconKind.Trash, DeleteAllFromSenderCommand, when: message && HasCleanup);
        Add("sender.block", IconKind.Spam, BlockSenderCommand, when: message && HasSenderLists);
        Add("rules.fromMessage", IconKind.Filter, CreateRuleFromMessageCommand, when: message && HasRules);
        Add("details.open", IconKind.Shield, ShowMessageDetailsCommand, when: message && HasMessageDetails);
        Add("reading.next", IconKind.Next, mailbox?.SelectNextCommand, "J", mailbox is not null);
        Add("reading.previous", IconKind.Previous, mailbox?.SelectPreviousCommand, "K", mailbox is not null);
        Add("commands.search", IconKind.Search, FocusSearchCommand, "/", HasAccounts);
        Add("commands.refresh", IconKind.Refresh, RefreshCommand, "F5", HasAccounts);
        Add("nav.mail", IconKind.Mail, ShowMailCommand, "Ctrl+1", IsCalendarShown);
        Add("nav.calendar", IconKind.Calendar, ShowCalendarCommand, "Ctrl+2", HasCalendar && !IsCalendarShown);
        Add("nav.stacks", IconKind.Stacks, ShowStacksCommand, "Ctrl+3", HasAccounts && !IsStacksShown);
        Add("nav.allInboxes", IconKind.AllInboxes, ShowAllInboxesCommand, when: HasSeveralAccounts);
        Add("cleanup.title", IconKind.Trash, OpenCleanupCommand, when: HasCleanup && HasAccounts);
        Add("rules.title", IconKind.Filter, OpenRulesPageCommand, when: HasRules);
        Add("senders.title", IconKind.Spam, OpenSendersCommand, when: HasSenderLists);
        Add("templates.title", IconKind.File, OpenTemplatesCommand, when: HasTemplates);
        Add("nav.manageAccounts", IconKind.User, OpenAccountsCommand);
        Add("nav.addAccount", IconKind.Add, AddAccountCommand);
        Add("settings.title", IconKind.Settings, OpenSettingsCommand, "Ctrl+,");
        if (mailbox is not null)
        {
            foreach (var folder in mailbox.SystemFolders.Concat(mailbox.UserFolders))
            {
                items.Add(new CommandBarItem(localizer.Format("commands.goTo", ("folder", folder.FullName)), folder.Icon, GoToFolderCommand, Parameter: folder));
            }
        }

        return items;
    }

    /// <summary>Shows a folder of the account on screen (from the command bar).</summary>
    [RelayCommand]
    private void GoToFolder(FolderItemViewModel? folder)
    {
        if (folder is not null && Mailbox is { } mailbox)
        {
            mailbox.SelectedFolder = folder;
        }
    }
}
