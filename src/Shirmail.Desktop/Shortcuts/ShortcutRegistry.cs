// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Windows.Input;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Shortcuts;

/// <summary>The groups of the list of shortcuts.</summary>
public enum ShortcutCategory
{
    General,
    Navigation,
    Message,
    List,
    Writing,
}

/// <summary>
/// Where a shortcut answers. The main window, its mail view (with the list focused, or not) and its calendar; the window
/// of a message; the window of a message being written. Two actions may share a gesture only where they never meet.
/// </summary>
public enum ShortcutScope
{
    /// <summary>The whole main window.</summary>
    Window,

    /// <summary>The main window while the mail is shown.</summary>
    Mail,

    /// <summary>The list of messages, focused.</summary>
    MessageList,

    /// <summary>The window of a single message.</summary>
    MessageWindow,

    /// <summary>The window of a message being written.</summary>
    Compose,
}

/// <summary>
/// An action that can be given shortcuts: a stable identifier (kept in the preferences, the same in every language),
/// its group, its translated name, where it answers, its gestures by default and the command it runs. Running it goes
/// through the existing command, so its availability, confirmations and selection stay what they are.
/// </summary>
public sealed record ShortcutAction(
    string Id,
    ShortcutCategory Category,
    ShortcutScope Scope,
    string LabelKey,
    IconKind Icon,
    IReadOnlyList<string> Defaults,
    Func<object, ICommand?> Resolve)
{
    /// <summary>Repeating it by holding the key down could destroy more than meant: a held key runs it once.</summary>
    public bool Destructive { get; init; }

    public IReadOnlyList<ShortcutGesture> DefaultGestures { get; } = [.. Defaults.Select(d => ShortcutGesture.Parse(d) ?? throw new ArgumentException("Bad default gesture " + d, nameof(Defaults)))];
}

/// <summary>Every action that can be given shortcuts, in the order of the list.</summary>
public static class ShortcutRegistry
{
    private static ICommand? Shell(object target, Func<ShellViewModel, ICommand?> pick) => target is ShellViewModel shell ? pick(shell) : null;

    private static ICommand? Mail(object target, Func<MailboxViewModel, ICommand?> pick) =>
        target is ShellViewModel { IsCalendarShown: false, Mailbox: { } mailbox } ? pick(mailbox) : null;

    private static ICommand? Window(object target, Func<MessageWindowViewModel, ICommand?> pick) => target is MessageWindowViewModel window ? pick(window) : null;

    private static ICommand? Compose(object target, Func<ComposeViewModel, ICommand?> pick) => target is ComposeViewModel compose ? pick(compose) : null;

    public static IReadOnlyList<ShortcutAction> Actions { get; } =
    [
        new("app.commandBar", ShortcutCategory.General, ShortcutScope.Window, "shortcuts.action.commandBar", IconKind.Keyboard, ["Ctrl+K", "F1", "?"], t => Shell(t, s => s.OpenCommandBarCommand)),
        new("app.newMessage", ShortcutCategory.General, ShortcutScope.Window, "nav.compose", IconKind.Compose, ["Ctrl+N", "c"], t => Shell(t, s => s.NewMessageCommand)),
        new("app.search", ShortcutCategory.General, ShortcutScope.Window, "commands.search", IconKind.Search, ["Ctrl+F", "/"], t => Shell(t, s => s.FocusSearchCommand)),
        new("app.refresh", ShortcutCategory.General, ShortcutScope.Window, "commands.refresh", IconKind.Refresh, ["F5"], t => Shell(t, s => s.RefreshCommand)),
        new("app.undo", ShortcutCategory.General, ShortcutScope.Window, "shortcuts.action.undo", IconKind.Undo, ["Ctrl+Z"], t => Shell(t, s => s.Undo?.UndoCommand)),
        new("app.settings", ShortcutCategory.General, ShortcutScope.Window, "settings.title", IconKind.Settings, ["Ctrl+OemComma"], t => Shell(t, s => s.OpenSettingsCommand)),
        new("nav.mail", ShortcutCategory.Navigation, ShortcutScope.Window, "nav.mail", IconKind.Mail, ["Ctrl+D1"], t => Shell(t, s => s.ShowMailCommand)),
        new("nav.calendar", ShortcutCategory.Navigation, ShortcutScope.Window, "nav.calendar", IconKind.Calendar, ["Ctrl+D2"], t => Shell(t, s => s.ShowCalendarCommand)),
        new("nav.stacks", ShortcutCategory.Navigation, ShortcutScope.Window, "nav.stacks", IconKind.Stacks, ["Ctrl+D3"], t => Shell(t, s => s.ShowStacksCommand)),
        new("mail.next", ShortcutCategory.Navigation, ShortcutScope.Mail, "reading.next", IconKind.Next, ["j"], t => Mail(t, m => m.SelectNextCommand)),
        new("mail.previous", ShortcutCategory.Navigation, ShortcutScope.Mail, "reading.previous", IconKind.Previous, ["k"], t => Mail(t, m => m.SelectPreviousCommand)),
        new("mail.reply", ShortcutCategory.Message, ShortcutScope.Mail, "reading.reply", IconKind.Reply, ["Ctrl+R", "r"], t => Mail(t, m => m.ReplyCommand)),
        new("mail.replyAll", ShortcutCategory.Message, ShortcutScope.Mail, "reading.replyAll", IconKind.ReplyAll, ["Ctrl+Shift+R", "a"], t => Mail(t, m => m.ReplyAllCommand)),
        new("mail.forward", ShortcutCategory.Message, ShortcutScope.Mail, "reading.forward", IconKind.Forward, ["Ctrl+Shift+F", "f"], t => Mail(t, m => m.ForwardCommand)),
        new("list.archive", ShortcutCategory.List, ShortcutScope.MessageList, "menu.archive", IconKind.Archive, ["e"], t => Mail(t, m => m.ArchiveCommand)) { Destructive = true },
        new("list.delete", ShortcutCategory.List, ShortcutScope.MessageList, "menu.delete", IconKind.Trash, ["Delete"], t => Mail(t, m => m.DeleteCommand)) { Destructive = true },
        new("list.toggleRead", ShortcutCategory.List, ShortcutScope.MessageList, "menu.toggleRead", IconKind.MarkUnread, ["Ctrl+U"], t => Mail(t, m => m.ToggleReadCommand)),
        new("list.toggleStar", ShortcutCategory.List, ShortcutScope.MessageList, "menu.toggleStar", IconKind.StarOutline, ["s"], t => Mail(t, m => m.ToggleStarCommand)),
        new("message.reply", ShortcutCategory.Message, ShortcutScope.MessageWindow, "shortcuts.action.windowReply", IconKind.Reply, ["Ctrl+R"], t => Window(t, w => w.ReplyCommand)),
        new("message.replyAll", ShortcutCategory.Message, ShortcutScope.MessageWindow, "shortcuts.action.windowReplyAll", IconKind.ReplyAll, ["Ctrl+Shift+R"], t => Window(t, w => w.ReplyAllCommand)),
        new("message.forward", ShortcutCategory.Message, ShortcutScope.MessageWindow, "shortcuts.action.windowForward", IconKind.Forward, ["Ctrl+Shift+F"], t => Window(t, w => w.ForwardCommand)),
        new("compose.send", ShortcutCategory.Writing, ShortcutScope.Compose, "shortcuts.action.send", IconKind.Sent, ["Ctrl+Enter"], t => Compose(t, c => c.SendCommand)),
        new("compose.saveDraft", ShortcutCategory.Writing, ShortcutScope.Compose, "shortcuts.action.saveDraft", IconKind.File, ["Ctrl+S"], t => Compose(t, c => c.SaveDraftCommand)),
    ];

    private static readonly Dictionary<string, ShortcutAction> ById = Actions.ToDictionary(a => a.Id, StringComparer.Ordinal);

    public static ShortcutAction? Find(string id) => ById.GetValueOrDefault(id);

    /// <summary>Whether two scopes can be active at the same time (one press would reach both).</summary>
    public static bool Overlap(ShortcutScope a, ShortcutScope b)
    {
        static int Window(ShortcutScope s) => s switch
        {
            ShortcutScope.MessageWindow => 1,
            ShortcutScope.Compose => 2,
            _ => 0,
        };

        // Different windows never meet; in the main window every scope is inside "Window", and the list inside the mail.
        return Window(a) == Window(b);
    }
}
