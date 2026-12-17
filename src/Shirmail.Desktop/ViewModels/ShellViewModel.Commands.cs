// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Shortcuts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The command bar and the single-key shortcuts of the mail list.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Opens the command bar over the window (Ctrl+K, F1 or "?" by default).</summary>
    [RelayCommand]
    private void OpenCommandBar()
    {
        if (Overlay is not null)
        {
            return;
        }

        var keys = Shortcuts.Display("app.commandBar");
        var hint = keys.Length == 0
            ? _services.Localizer["commands.hint.none"]
            : _services.Localizer.Format("commands.hint", ("gestures", keys));
        var bar = new CommandBarViewModel(CommandBarItems(), _services.Localizer.Culture, hint);
        bar.CloseRequested += (_, _) => RemoveOverlay(bar);
        Overlay = bar;
    }

    private ShortcutService? _shortcuts;

    /// <summary>The shortcuts in force, shared by every window of this shell and by its settings.</summary>
    public ShortcutService Shortcuts => _shortcuts ??= new ShortcutService(_services.Preferences, _services.Localizer);

    /// <summary>
    /// A character typed outside any text field (tests and the phone): the shortcut it is, if any, in the main window
    /// with the list focused or not. False when no action answers it here.
    /// </summary>
    public bool TryRunShortcut(string typed, bool listFocused = false) =>
        Overlay is null && Shortcuts.TryRun(ShortcutGesture.ForCharacter(typed), this, s => IsShortcutScopeActive(s, listFocused), repeated: false);

    /// <summary>Which scopes of the main window answer now: the mail ones while the mail is shown, the list ones while it has the focus.</summary>
    public bool IsShortcutScopeActive(ShortcutScope scope, bool listFocused) => scope switch
    {
        ShortcutScope.Window => true,
        ShortcutScope.Mail => !IsCalendarShown && Overlay is null,
        ShortcutScope.MessageList => !IsCalendarShown && Overlay is null && listFocused,
        _ => false,
    };

    private List<CommandBarItem> CommandBarItems()
    {
        var localizer = _services.Localizer;
        var items = new List<CommandBarItem>();
        void Add(string key, IconKind icon, ICommand? command, string action = "", bool when = true)
        {
            if (when && command is not null && command.CanExecute(null))
            {
                // The keys shown are the ones in force (changed in the settings, or turned off).
                items.Add(new CommandBarItem(localizer[key], icon, command, action.Length == 0 ? string.Empty : Shortcuts.Display(action)));
            }
        }

        var mailbox = IsCalendarShown ? null : Mailbox;
        var message = mailbox?.SelectedMessage is not null;
        Add("nav.compose", IconKind.Compose, NewMessageCommand, "app.newMessage", HasAccounts);
        Add("reading.reply", IconKind.Reply, mailbox?.ReplyCommand, "mail.reply", message);
        Add("reading.replyAll", IconKind.ReplyAll, mailbox?.ReplyAllCommand, "mail.replyAll", message);
        Add("reading.forward", IconKind.Forward, mailbox?.ForwardCommand, "mail.forward", message);
        Add("menu.archive", IconKind.Archive, mailbox?.ArchiveCommand, "list.archive", message);
        Add("menu.delete", IconKind.Trash, mailbox?.DeleteCommand, "list.delete", message);
        Add("menu.toggleRead", IconKind.MarkUnread, mailbox?.ToggleReadCommand, "list.toggleRead", message);
        Add("menu.toggleStar", IconKind.StarOutline, mailbox?.ToggleStarCommand, "list.toggleStar", message);
        Add("snooze.action", IconKind.Snoozed, SnoozeCommand, when: message && HasSnooze);
        Add("sender.unsubscribe", IconKind.Bell, UnsubscribeFromSenderCommand, when: message && HasUnsubscribe);
        Add("sender.deleteAll", IconKind.Trash, DeleteAllFromSenderCommand, when: message && HasCleanup);
        Add("sender.block", IconKind.Spam, BlockSenderCommand, when: message && HasSenderLists);
        Add("rules.fromMessage", IconKind.Filter, CreateRuleFromMessageCommand, when: message && HasRules);
        Add("details.open", IconKind.Shield, ShowMessageDetailsCommand, when: message && HasMessageDetails);
        Add("reading.next", IconKind.Next, mailbox?.SelectNextCommand, "mail.next", mailbox is not null);
        Add("reading.previous", IconKind.Previous, mailbox?.SelectPreviousCommand, "mail.previous", mailbox is not null);
        Add("commands.search", IconKind.Search, FocusSearchCommand, "app.search", HasAccounts);
        Add("commands.refresh", IconKind.Refresh, RefreshCommand, "app.refresh", HasAccounts);
        Add("nav.mail", IconKind.Mail, ShowMailCommand, "nav.mail", !IsMailShown);
        Add("nav.calendar", IconKind.Calendar, ShowCalendarCommand, "nav.calendar", HasCalendar && !IsCalendarShown);
        Add("nav.stacks", IconKind.Stacks, ShowStacksCommand, "nav.stacks", HasAccounts && !IsStacksShown);
        Add("nav.allInboxes", IconKind.AllInboxes, ShowAllInboxesCommand, when: HasSeveralAccounts);
        Add("cleanup.title", IconKind.Trash, OpenCleanupCommand, when: HasCleanup && HasAccounts);
        Add("rules.title", IconKind.Filter, OpenRulesPageCommand, when: HasRules);
        Add("senders.title", IconKind.Spam, OpenSendersCommand, when: HasSenderLists);
        Add("templates.title", IconKind.File, OpenTemplatesCommand, when: HasTemplates);
        Add("nav.manageAccounts", IconKind.User, OpenAccountsCommand);
        Add("nav.addAccount", IconKind.Add, AddAccountCommand);
        Add("settings.title", IconKind.Settings, OpenSettingsCommand, "app.settings");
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
