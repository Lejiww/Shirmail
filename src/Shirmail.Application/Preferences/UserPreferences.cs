// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Preferences;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

public enum UiDensity
{
    Comfortable,
    Compact,

    /// <summary>Taller rows, more room around each message.</summary>
    Spacious,
}

/// <summary>Where a message opens: next to the list, under it, or in its place.</summary>
public enum MailLayout
{
    /// <summary>The list on the left, the message on the right.</summary>
    Classic,

    /// <summary>The list on top, the message under it.</summary>
    ReadingBelow,

    /// <summary>The list fills the window; a message opens in its place.</summary>
    ListOnly,

    /// <summary>One line per message, in columns; a message opens in place of the list.</summary>
    Table,
}

/// <summary>Lines of the beginning of each message shown under its subject in the list.</summary>
public enum PreviewLines
{
    Off,
    One,
    Two,
}

/// <summary>Folders whose messages are downloaded ahead.</summary>
public enum DownloadAheadScope
{
    /// <summary>INBOX only, after each synchronization.</summary>
    Inbox,

    /// <summary>INBOX, and every folder the user opens.</summary>
    InboxAndOpenedFolders,
}

/// <summary>The kinds of notification, each with its own settings (on or off, how long it stays).</summary>
public enum NotificationKind
{
    /// <summary>New messages arrived.</summary>
    NewMail,

    /// <summary>A calendar event is about to start.</summary>
    Reminder,

    /// <summary>A rule asked for a notification.</summary>
    Rule,
}

/// <summary>How notifications are shown.</summary>
public enum NotificationStyle
{
    /// <summary>Shirmail's own notifications, in the corner of the screen, which stay as long as the settings say.</summary>
    Shirmail,

    /// <summary>The operating system's notifications (the system decides how long they stay).</summary>
    System,
}

/// <summary>Non-sensitive display preferences of the local user.</summary>
/// <summary>
/// The gestures chosen for one action, in place of those by default (none: the action has no shortcut). Actions and
/// gestures are invariant texts (<c>list.archive</c>, <c>e</c>, <c>Ctrl+Shift+R</c>); the presentation checks them.
/// </summary>
public sealed record ShortcutOverride(string Action, IReadOnlyList<string> Gestures);

public sealed record UserPreferences
{
    public const string DefaultLanguage = "en";
    public const double MinTextScale = 0.9;
    public const double MaxTextScale = 1.5;

    public AppTheme Theme { get; init; } = AppTheme.System;

    public string Language { get; init; } = DefaultLanguage;

    public UiDensity Density { get; init; } = UiDensity.Comfortable;

    /// <summary>Where a message opens (Settings, Appearance).</summary>
    public MailLayout Layout { get; init; } = MailLayout.Classic;

    /// <summary>Lines of the beginning of each message under its subject in the list.</summary>
    public PreviewLines Preview { get; init; } = PreviewLines.One;

    /// <summary>The round picture or initial in front of each row of the list.</summary>
    public bool SenderPictures { get; init; } = true;

    /// <summary>How the Stacks page groups messages, orders its stacks, which folders it reads and how far back.</summary>
    public Mail.StackGrouping StacksGrouping { get; init; } = Mail.StackGrouping.Sender;

    /// <summary>
    /// Order of the stacks: the biggest first by default, down to the stacks of one message. Named apart from the
    /// former setting (newest first), which is no longer read: every installation starts again on the biggest first.
    /// </summary>
    public Mail.StackOrder StacksSort { get; init; } = Mail.StackOrder.Count;

    public Mail.StackScope StacksScope { get; init; } = Mail.StackScope.Inboxes;

    /// <summary>The account whose mail the Stacks page groups (its id); null groups every account.</summary>
    public Guid? StacksAccount { get; init; }

    /// <summary>Stacks kept at the top of the Stacks page ("grouping:key").</summary>
    public IReadOnlyList<string> PinnedStacks { get; init; } = [];

    public const int MaxPinnedStacks = 200;

    /// <summary>The shortcuts changed from those by default; only the differences are kept.</summary>
    public IReadOnlyList<ShortcutOverride> Shortcuts { get; init; } = [];

    public const int MaxShortcutOverrides = 100;

    public const int MaxGesturesPerShortcut = 4;

    /// <summary>
    /// Shortcuts made of a single character (E, J, ?…) answer outside text fields. They can be turned off, for speech
    /// input and for anyone who presses keys by accident (WCAG 2.1.4).
    /// </summary>
    public bool CharacterShortcuts { get; init; } = true;

    /// <summary>Height of the list when the message opens under it (0: the height of the design).</summary>
    public double MessageListHeight { get; init; }

    public const double MinMessageListHeight = 140;
    public const double MaxMessageListHeight = 1400;

    public double TextScale { get; init; } = 1.0;

    /// <summary>
    /// The accent colour chosen, as <c>#RRGGBB</c>; null for the accent of the design. The main action, links,
    /// selection marks, hovers of the navigation and the line around dialogs are all drawn from it.
    /// </summary>
    public string? AccentColor { get; init; }

    /// <summary>The colours of the interface: the design's own, Ocean, Forest, Plum, or the user's (<see cref="CustomColors"/>).</summary>
    public ColorPalette Palette { get; init; }

    /// <summary>The user's palette, light and dark, kept when another palette is chosen so that it can be chosen again.</summary>
    public CustomPalette? CustomColors { get; init; }

    /// <summary>Name of <see cref="AccentColor"/> in the files written while it only coloured the line around dialogs.</summary>
    public string? DialogOutlineColor { get; init; }

    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary><paramref name="value"/> as an upper-case <c>#RRGGBB</c>, or null when it is not one.</summary>
    public static string? NormalizeColor(string? value)
    {
        var text = value?.Trim();
        return text is { Length: 7 } && text[0] == '#' && !text.AsSpan(1).ContainsAnyExcept(HexDigits)
            ? text.ToUpperInvariant()
            : null;
    }

    public bool NavigationCollapsed { get; init; }

    /// <summary>Width of the message list, set by dragging its edge (0: the width of the design).</summary>
    public double MessageListWidth { get; init; }

    public const double MinMessageListWidth = 340;
    public const double MaxMessageListWidth = 1200;

    public bool NotificationsEnabled { get; init; } = true;

    /// <summary>
    /// The names saved in the contacts of the device are shown in place of the senders' own, as long as the device lets
    /// Shirmail read them (a phone). Turned off, the contacts are not read, whatever the device allows.
    /// </summary>
    public bool DeviceContactNames { get; init; } = true;

    /// <summary>Show sender and subject in notifications (off by default: lock screens, screen sharing).</summary>
    public bool NotificationsShowContent { get; init; }

    /// <summary>
    /// What a new-mail notification shows besides the address of the account. Unset in the files of older
    /// versions: then sender and subject when <see cref="NotificationsShowContent"/> allowed content, else the
    /// address alone (see <see cref="Normalize"/>).
    /// </summary>
    public NotificationDetail? NotificationDetail { get; init; }

    /// <summary>The level of <see cref="NotificationDetail"/> in force.</summary>
    public NotificationDetail NewMailDetail =>
        NotificationDetail is { } detail && Enum.IsDefined(detail) ? detail
        : NotificationsShowContent ? Domain.Accounts.NotificationDetail.SenderAndSubject
        : Domain.Accounts.NotificationDetail.Account;

    /// <summary>Shirmail's own notifications (their duration can be set) or the system's.</summary>
    public NotificationStyle NotificationStyle { get; init; } = NotificationStyle.Shirmail;

    /// <summary>Calendar reminders show a notification.</summary>
    public bool ReminderNotificationsEnabled { get; init; } = true;

    /// <summary>What a reminder notification shows besides the account's address (by default, when only: lock screens, shared screens).</summary>
    public ReminderDetail ReminderDetail { get; init; } = ReminderDetail.When;

    /// <summary>The notifications asked for by rules are shown.</summary>
    public bool RuleNotificationsEnabled { get; init; } = true;

    /// <summary>Seconds a new-mail notification stays on screen (0: until it is closed).</summary>
    public int NewMailNotificationSeconds { get; init; } = 10;

    /// <summary>Seconds a reminder stays on screen (0, the default: until it is closed).</summary>
    public int ReminderNotificationSeconds { get; init; }

    /// <summary>Seconds a rule's notification stays on screen (0: until it is closed).</summary>
    public int RuleNotificationSeconds { get; init; } = 10;

    /// <summary>Minutes between two checks of every account (a server that announces new mail itself is heard at once).</summary>
    public int MailCheckMinutes { get; init; } = DefaultMailCheckMinutes;

    public const int DefaultMailCheckMinutes = 5;

    /// <summary>The intervals offered between two checks of the mail, in minutes.</summary>
    public static IReadOnlyList<int> MailCheckIntervals { get; } = [1, 2, 5, 10, 15, 30];

    /// <summary>The time between two checks of the mail.</summary>
    public TimeSpan MailCheckInterval() => TimeSpan.FromMinutes(MailCheckMinutes);

    /// <summary>
    /// With the screen off on mobile data, a phone goes on listening to the servers: new mail is announced at once, and
    /// the battery drains faster. Off by default: the mail is then checked from time to time (<see cref="Mail.MailPace"/>).
    /// </summary>
    public bool InstantMailOnMobileData { get; init; }

    /// <summary>The durations offered for a notification, in seconds; 0 means until it is closed.</summary>
    public static IReadOnlyList<int> NotificationDurations { get; } = [5, 10, 20, 30, 60, 0];

    /// <summary>Whether notifications of <paramref name="kind"/> are shown.</summary>
    public bool Notifies(NotificationKind kind) => kind switch
    {
        NotificationKind.Reminder => ReminderNotificationsEnabled,
        NotificationKind.Rule => RuleNotificationsEnabled,
        _ => NotificationsEnabled,
    };

    /// <summary>How long notifications of <paramref name="kind"/> stay on screen (<see cref="TimeSpan.Zero"/>: until closed).</summary>
    public TimeSpan NotificationDuration(NotificationKind kind) => TimeSpan.FromSeconds(kind switch
    {
        NotificationKind.Reminder => ReminderNotificationSeconds,
        NotificationKind.Rule => RuleNotificationSeconds,
        _ => NewMailNotificationSeconds,
    });

    /// <summary>
    /// These preferences as they apply to the notifications of <paramref name="account"/>: the settings of the
    /// account take the place of the shared ones when it has some. Null (a calendar of this computer only): the
    /// shared ones.
    /// </summary>
    public UserPreferences ForAccount(Account? account)
    {
        if (account is null || account.SharesNotificationSettings)
        {
            return this;
        }

        if (account.Notifications is not { } own)
        {
            return this with { NotificationsEnabled = false };
        }

        return this with
        {
            NotificationsEnabled = account.NotifyNewMail,
            NotificationDetail = Enum.IsDefined(own.NewMailDetail) ? own.NewMailDetail : NewMailDetail,
            NewMailNotificationSeconds = Duration(own.NewMailSeconds, NewMailNotificationSeconds),
            ReminderNotificationsEnabled = own.Reminders,
            ReminderDetail = Enum.IsDefined(own.ReminderDetail) ? own.ReminderDetail : ReminderDetail,
            ReminderNotificationSeconds = Duration(own.ReminderSeconds, ReminderNotificationSeconds),
            RuleNotificationsEnabled = own.Rules,
            RuleNotificationSeconds = Duration(own.RuleSeconds, RuleNotificationSeconds),
        };
    }

    /// <summary>The notification settings in these preferences, as an account keeps its own (see <see cref="ForAccount"/>).</summary>
    public AccountNotifications ToAccountNotifications() => new()
    {
        NewMailDetail = NewMailDetail,
        NewMailSeconds = NewMailNotificationSeconds,
        Reminders = ReminderNotificationsEnabled,
        ReminderDetail = ReminderDetail,
        ReminderSeconds = ReminderNotificationSeconds,
        Rules = RuleNotificationsEnabled,
        RuleSeconds = RuleNotificationSeconds,
    };

    private static int Duration(int seconds, int fallback) => NotificationDurations.Contains(seconds) ? seconds : fallback;

    /// <summary>Closing the main window keeps Shirmail running behind its notification-area icon.</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>
    /// Senders whose remote images load without asking, each one added by the user (see
    /// <see cref="Mail.ImageTrust"/>: a message must also prove it comes from the sender).
    /// </summary>
    public IReadOnlyList<string> ImageSenders { get; init; } = [];

    /// <summary>Shirmail looks for a newer version when it starts, then once a day.</summary>
    public bool UpdateCheckEnabled { get; init; } = true;

    /// <summary>A newer version is downloaded as soon as it is found (it is installed only when asked).</summary>
    public bool UpdateAutoDownload { get; init; } = true;

    /// <summary>AI assistants may reach the mailboxes through the MCP server of Shirmail (off until the user turns it on).</summary>
    public bool AssistantsEnabled { get; init; }

    /// <summary>What an assistant may do once allowed.</summary>
    public AssistantAccess AssistantAccess { get; init; } = AssistantAccess.Organize;

    /// <summary>The accounts assistants may do less with than the general access, or nothing (per account, on this device).</summary>
    public IReadOnlyList<AssistantAccountLimit> AssistantAccountLimits { get; init; } = [];

    public const int MaxAssistantAccountLimits = 200;

    /// <summary>A message an assistant writes leaves only once the user has approved it in Shirmail.</summary>
    public bool AssistantConfirmsSending { get; init; } = true;

    /// <summary>The notice "Shirmail keeps running" was shown once, the first time the window was closed.</summary>
    public bool TrayHintShown { get; init; }

    /// <summary>Load remote images of messages without asking (off by default: reveals opening and IP address).</summary>
    public bool LoadRemoteImages { get; init; }

    /// <summary>Never load detected tracking pixels automatically, even when remote images load.</summary>
    public bool BlockTrackingPixels { get; init; } = true;

    /// <summary>Tell the user when a message contains tracking pixels.</summary>
    public bool WarnTrackingPixels { get; init; } = true;

    /// <summary>Offer to copy the sign-in code of a message being read (found on this device, never kept).</summary>
    public bool OfferLoginCodes { get; init; } = true;

    /// <summary>Lists show one row per conversation (otherwise one row per message).</summary>
    public bool GroupConversations { get; init; } = true;

    /// <summary>Download message contents in the background, so that opening them is immediate (and works offline).</summary>
    public bool DownloadAhead { get; init; } = true;

    public DownloadAheadScope DownloadAheadScope { get; init; } = DownloadAheadScope.InboxAndOpenedFolders;

    /// <summary>Newest messages of a folder downloaded ahead (older ones are downloaded when opened).</summary>
    public int DownloadAheadCount { get; init; } = 50;

    /// <summary>Larger messages are downloaded only when opened.</summary>
    public int DownloadAheadMaxSizeKb { get; init; } = 1024;

    /// <summary>Messages downloaded at the same time (each one uses a connection to the server).</summary>
    public int DownloadAheadParallelism { get; init; } = 2;

    /// <summary>
    /// Messages listed when a folder is synchronized for the first time, newest first; older ones are
    /// listed when the user scrolls down. A mailbox of tens of thousands of messages is never listed whole.
    /// </summary>
    public int SyncWindow { get; init; } = 500;

    /// <summary>Seconds a sent message waits before leaving, so that its sending can be undone (0: at once).</summary>
    public int UndoSendSeconds { get; init; } = 10;

    public const int MaxUndoSendSeconds = 60;

    public const int MinDownloadAheadCount = 10;
    public const int MaxDownloadAheadCount = 1000;
    public const int MinDownloadAheadMaxSizeKb = 64;
    public const int MaxDownloadAheadMaxSizeKb = 50 * 1024;
    public const int MaxDownloadAheadParallelism = 3;
    public const int MinSyncWindow = 100;
    public const int MaxSyncWindow = 10_000;

    private static IReadOnlyList<ShortcutOverride> NormalizeShortcuts(IReadOnlyList<ShortcutOverride>? shortcuts) => shortcuts is null ? [] :
    [
        .. shortcuts
            .Where(s => s?.Action is { Length: > 0 and <= 64 } action && action.All(c => char.IsAsciiLetterOrDigit(c) || c == '.'))
            .DistinctBy(s => s.Action, StringComparer.Ordinal)
            .Take(MaxShortcutOverrides)
            .Select(s => s with
            {
                Gestures = [.. (s.Gestures ?? []).Where(g => g is { Length: > 0 and <= 40 }).Distinct(StringComparer.Ordinal).Take(MaxGesturesPerShortcut)],
            }),
    ];

    /// <summary>Returns a copy whose values are all inside their allowed ranges.</summary>
    public UserPreferences Normalize() => this with
    {
        DownloadAheadScope = Enum.IsDefined(DownloadAheadScope) ? DownloadAheadScope : DownloadAheadScope.InboxAndOpenedFolders,
        DownloadAheadCount = Math.Clamp(DownloadAheadCount, MinDownloadAheadCount, MaxDownloadAheadCount),
        DownloadAheadMaxSizeKb = Math.Clamp(DownloadAheadMaxSizeKb, MinDownloadAheadMaxSizeKb, MaxDownloadAheadMaxSizeKb),
        DownloadAheadParallelism = Math.Clamp(DownloadAheadParallelism, 1, MaxDownloadAheadParallelism),
        SyncWindow = Math.Clamp(SyncWindow, MinSyncWindow, MaxSyncWindow),
        UndoSendSeconds = Math.Clamp(UndoSendSeconds, 0, MaxUndoSendSeconds),
        Theme = Enum.IsDefined(Theme) ? Theme : AppTheme.System,
        Density = Enum.IsDefined(Density) ? Density : UiDensity.Comfortable,
        Layout = Enum.IsDefined(Layout) ? Layout : MailLayout.Classic,
        StacksGrouping = Enum.IsDefined(StacksGrouping) ? StacksGrouping : Mail.StackGrouping.Sender,
        StacksSort = Enum.IsDefined(StacksSort) ? StacksSort : Mail.StackOrder.Count,
        StacksScope = Enum.IsDefined(StacksScope) ? StacksScope : Mail.StackScope.Inboxes,
        StacksAccount = StacksAccount == Guid.Empty ? null : StacksAccount,
        AssistantAccess = Enum.IsDefined(AssistantAccess) ? AssistantAccess : AssistantAccess.Read,
        AssistantAccountLimits = AssistantAccountLimits is null ? [] :
        [
            .. AssistantAccountLimits
                .Where(l => l is not null && l.Account != Guid.Empty && (l.Access is not { } access || Enum.IsDefined(access)))
                .DistinctBy(l => l.Account)
                .Take(MaxAssistantAccountLimits),
        ],
        Shortcuts = NormalizeShortcuts(Shortcuts),
        PinnedStacks = PinnedStacks is null ? [] : [.. PinnedStacks.Where(k => !string.IsNullOrWhiteSpace(k) && k.Length <= 400).Distinct(StringComparer.Ordinal).Take(MaxPinnedStacks)],
        Preview = Enum.IsDefined(Preview) ? Preview : PreviewLines.One,
        MessageListHeight = double.IsFinite(MessageListHeight) && MessageListHeight > 0
            ? Math.Clamp(MessageListHeight, MinMessageListHeight, MaxMessageListHeight)
            : 0,
        Language = string.IsNullOrWhiteSpace(Language) || Language.Length > 35 ? DefaultLanguage : Language.Trim(),
        MessageListWidth = double.IsFinite(MessageListWidth) && MessageListWidth > 0
            ? Math.Clamp(MessageListWidth, MinMessageListWidth, MaxMessageListWidth)
            : 0,
        TextScale = double.IsFinite(TextScale) ? Math.Clamp(TextScale, MinTextScale, MaxTextScale) : 1.0,
        AccentColor = NormalizeColor(AccentColor) ?? NormalizeColor(DialogOutlineColor),
        DialogOutlineColor = null,
        CustomColors = CustomColors?.Normalize(),
        Palette = !Enum.IsDefined(Palette) || (Palette == ColorPalette.Custom && CustomColors?.Normalize() is null) ? ColorPalette.Original : Palette,
        NotificationDetail = NewMailDetail,
        NotificationsShowContent = NewMailDetail >= Domain.Accounts.NotificationDetail.SenderAndSubject,
        NotificationStyle = Enum.IsDefined(NotificationStyle) ? NotificationStyle : NotificationStyle.Shirmail,
        ReminderDetail = Enum.IsDefined(ReminderDetail) ? ReminderDetail : ReminderDetail.When,
        NewMailNotificationSeconds = Duration(NewMailNotificationSeconds, 10),
        ReminderNotificationSeconds = Duration(ReminderNotificationSeconds, 0),
        RuleNotificationSeconds = Duration(RuleNotificationSeconds, 10),
        MailCheckMinutes = MailCheckIntervals.Contains(MailCheckMinutes) ? MailCheckMinutes : DefaultMailCheckMinutes,
        ImageSenders = Mail.ImageTrust.Clean(ImageSenders),
    };
}
