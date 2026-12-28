// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Contacts;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A folder row of the navigation pane, at its depth in the tree: a chevron folds its subfolders away, and a folded
/// folder's badge also counts what its subfolders hold.
/// </summary>
public sealed partial class FolderItemViewModel : ObservableObject
{
    private readonly Localizer _localizer;
    private readonly FolderExpansion? _expansion;
    private readonly int _ownCount;

    public FolderItemViewModel(MailFolder folder, Localizer localizer, int position = 0, FolderPlacement? placement = null, FolderExpansion? expansion = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(localizer);
        _localizer = localizer;
        _expansion = expansion;
        Folder = folder;
        Position = position;
        Placement = placement ?? new FolderPlacement(0, false, folder.Name, null, folder.Name);
        Language = localizer.Culture.Name;
        Name = folder.IsSystem ? localizer[$"folder.role.{folder.Role}"] : Placement.Label;
        Icon = IconFor(folder.Role);
        IconBrushKey = folder.IsSystem ? "Brush.Icon" : DisplayFormat.CategoryBrushKey(position);
        _ownCount = CountOf(folder);
        IsPrimaryBadge = folder.Role == SpecialFolder.Inbox;
    }

    /// <summary>What a folder's badge counts: drafts for Drafts, nothing for Sent, Trash, Spam and archives, unread otherwise.</summary>
    internal static int CountOf(MailFolder folder) => folder.Role switch
    {
        SpecialFolder.Drafts => folder.TotalCount,
        SpecialFolder.Sent or SpecialFolder.Trash or SpecialFolder.Junk or SpecialFolder.All or SpecialFolder.Archive => 0,
        _ => folder.UnreadCount,
    };

    /// <summary>Icon colour in the navigation: the menu's own colour for special folders, the folder's colour otherwise.</summary>
    public string NavIconBrushKey => Folder.IsSystem ? "Brush.Nav.Foreground" : IconBrushKey;

    /// <summary>Name of the folder, its place in the tree and, when shown, what its badge counts.</summary>
    public string AccessibleName
    {
        get
        {
            var parts = new List<string> { Name };
            if (HasChildren)
            {
                parts.Add(_localizer[IsExpanded ? "folder.accessible.expanded" : "folder.accessible.collapsed"]);
            }

            if (BadgeCount > 0)
            {
                parts.Add(_localizer.Plural(Folder.Role == SpecialFolder.Drafts ? "folder.accessible.items" : "folder.accessible.unread", BadgeCount));
            }

            return DisplayText.List(_localizer, parts);
        }
    }

    public MailFolder Folder { get; }

    /// <summary>Rank among the user folders (it picks the icon colour).</summary>
    public int Position { get; }

    /// <summary>Depth, parent and label in the tree.</summary>
    public FolderPlacement Placement { get; }

    /// <summary>Level in the tree (the view indents the row by one step per level).</summary>
    public int Depth => Placement.Depth;

    public bool HasChildren => Placement.HasChildren;

    /// <summary>The name with its parents ("Banque › CIC"), for lists that show every folder flat.</summary>
    public string FullName => Folder.IsSystem && Placement.Depth == 0 ? Name : Placement.FullLabel;

    /// <summary>Language the name and badge were written in.</summary>
    public string Language { get; }

    /// <summary>The row already shows <paramref name="folder"/> as it is now, in the current language.</summary>
    internal bool Shows(MailFolder folder, int position, Localizer localizer, FolderPlacement? placement = null) =>
        Folder == folder && Position == position && Language == localizer.Culture.Name && (placement is null || Placement == placement);

    public string Name { get; }

    public IconKind Icon { get; }

    public string IconBrushKey { get; }

    /// <summary>Its subfolders are shown below it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BadgeText), nameof(HasBadge), nameof(AccessibleName), nameof(ToggleName))]
    public partial bool IsExpanded { get; set; }

    /// <summary>What the chevron does, for screen readers and its tooltip.</summary>
    public string ToggleName => _localizer.Format(IsExpanded ? "folder.collapse" : "folder.expand", ("folder", Name));

    /// <summary>Every folder above it is expanded (a folded parent hides the row).</summary>
    [ObservableProperty]
    public partial bool IsShown { get; set; } = true;

    /// <summary>What its subfolders count, all levels (added to the badge while it is folded).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BadgeText), nameof(HasBadge), nameof(AccessibleName))]
    public partial int SubfoldersCount { get; set; }

    private int BadgeCount => _ownCount + (HasChildren && !IsExpanded ? SubfoldersCount : 0);

    public string? BadgeText => BadgeCount > 0 ? BadgeCount.ToString(_localizer.Culture) : null;

    public bool HasBadge => BadgeText is not null;

    /// <summary>Unread messages in the folder itself (its menu offers to mark them all read).</summary>
    public bool HasUnread => Folder.UnreadCount > 0;

    public bool IsPrimaryBadge { get; }

    public bool IsSystem => Folder.IsSystem;

    /// <summary>The Trash or the Spam folder: it can be emptied from its menu.</summary>
    public bool CanEmpty => Application.Mail.MailboxCleanup.CanEmpty(Folder.Role);

    /// <summary>Folds or unfolds its subfolders (remembered on this computer).</summary>
    [RelayCommand]
    private void ToggleExpanded() => _expansion?.Toggle(Folder.Id);
    internal static IconKind IconFor(SpecialFolder role) => role switch
    {
        SpecialFolder.Inbox => IconKind.Inbox,
        SpecialFolder.Flagged => IconKind.Star,
        SpecialFolder.Snoozed => IconKind.Snoozed,
        SpecialFolder.Sent => IconKind.Sent,
        SpecialFolder.Drafts => IconKind.Draft,
        SpecialFolder.Junk => IconKind.Spam,
        SpecialFolder.Trash => IconKind.Trash,
        SpecialFolder.Archive => IconKind.Archive,
        SpecialFolder.All => IconKind.MarkRead,
        _ => IconKind.Folder,
    };
}

/// <summary>A row of the message list.</summary>
public sealed partial class MessageItemViewModel : ObservableObject
{
    private const int MaxSpokenPreview = 120;
    private readonly Localizer _localizer;
    private readonly ContactNames? _contacts;

    /// <summary>The language the row is shown in.</summary>
    internal Localizer Localizer => _localizer;

    public MessageItemViewModel(MessageSummary summary, Localizer localizer, DateTimeOffset now, ContactNames? contacts = null)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(localizer);
        _localizer = localizer;
        _contacts = contacts;
        Summary = summary;
        Sender = SenderName();
        Subject = string.IsNullOrWhiteSpace(summary.Subject) ? localizer["message.subject.empty"] : summary.Subject;
        Preview = summary.Preview;
        TimeText = DisplayFormat.ListTime(summary.Date, now, localizer);
        Initial = DisplayFormat.Initial(Sender, localizer.Culture);
        AvatarBrushKey = DisplayFormat.AvatarBrushKey(summary.From?.Address);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnread), nameof(ReadToggleText), nameof(ReadToggleTip), nameof(IsFlagged), nameof(AccessibleName), nameof(CountText), nameof(HasCount), nameof(CountSuffix))]
    public partial MessageSummary Summary { get; set; }

    /// <summary>Set when the row stands for a conversation (its newest message in the folder).</summary>
    public Conversation? Conversation => Summary.Conversation;

    /// <summary>Ticked with a finger among other rows, without being opened (a phone).</summary>
    [ObservableProperty]
    public partial bool IsPicked { get; set; }

    /// <summary>Messages the list actions apply to: the whole conversation in the folder, or this message.</summary>
    public IReadOnlyList<MessageKey> Keys => Summary.Conversation?.FolderKeys ?? [Summary.Key];

    public bool HasCount => Summary.Conversation is { Count: > 1 };

    public string CountText => HasCount ? Summary.Conversation!.Count.ToString(_localizer.Culture) : string.Empty;

    /// <summary>Shown after the sender of a conversation row.</summary>
    public string CountSuffix => HasCount ? _localizer.Format("list.conversationCount", ("count", CountText)) : string.Empty;

    public MessageKey Key => Summary.Key;

    /// <summary>The name its address is saved under in the contacts of the device, else the name the sender gives, else the address.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string Sender { get; private set; }

    public string Subject { get; }

    public string Preview { get; }

    public bool HasPreview => !string.IsNullOrWhiteSpace(Preview);

    /// <summary>Size of the message on the server, for the table layout.</summary>
    public string SizeText => DisplayFormat.FileSize(Summary.Size, _localizer);

    /// <summary>What the read button of the row does: mark read, or mark unread.</summary>
    public string ReadToggleText => _localizer[IsUnread ? "list.row.markRead" : "list.row.markUnread"];

    /// <summary>Its tooltip, with the shortcut of the action as it is now.</summary>
    public string ReadToggleTip => Shortcuts.ShortcutTips.Shared[(IsUnread ? "list.row.markRead" : "list.row.markUnread") + "|list.toggleRead"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string TimeText { get; private set; }

    [ObservableProperty]
    public partial string Initial { get; private set; }

    public string AvatarBrushKey { get; }

    /// <summary>The contacts of the device changed, or may no longer be read: the sender is named again.</summary>
    public void RefreshSender()
    {
        Sender = SenderName();
        Initial = DisplayFormat.Initial(Sender, _localizer.Culture);
    }

    private string SenderName() => Summary.From is { } from ? _contacts.LabelOf(from) : _localizer["message.sender.unknown"];

    /// <summary>
    /// Takes the newer state of the same message (flags, conversation counters, relative time) without
    /// replacing the row, so the list keeps its container, selection and scroll position.
    /// </summary>
    public void Refresh(MessageSummary summary, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (summary.Key != Key)
        {
            throw new ArgumentException("A row only takes the state of its own message.", nameof(summary));
        }

        if (summary.Flags != Summary.Flags || !SameConversation(summary.Conversation, Summary.Conversation))
        {
            Summary = summary;
        }

        TimeText = DisplayFormat.ListTime(summary.Date, now, _localizer);
    }

    private static bool SameConversation(Conversation? a, Conversation? b) =>
        a is null || b is null
            ? a is null && b is null
            : a.ThreadId == b.ThreadId && a.Count == b.Count && a.UnreadCount == b.UnreadCount && a.IsFlagged == b.IsFlagged && a.FolderKeys.SequenceEqual(b.FolderKeys);

    public bool IsUnread => Summary.Conversation is { } conversation ? conversation.UnreadCount > 0 : Summary.IsUnread;

    public bool IsFlagged => Summary.Conversation?.IsFlagged ?? Summary.IsFlagged;

    public bool HasAttachments => Summary.HasAttachments;

    /// <summary>Account the message belongs to, set in the unified inbox (otherwise the mailbox's account).</summary>
    public Account? Owner { get; init; }

    /// <summary>The heading shown above this row when it starts a group (a period, a sender…), else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroupHeader))]
    public partial string? GroupHeader { get; set; }

    public bool HasGroupHeader => GroupHeader is not null;

    /// <summary>The row shows which account received the message (unified inbox).</summary>
    public bool ShowAccount => Owner is not null;

    public string AccountLabel => Owner?.EmailAddress ?? string.Empty;

    public string AccountBrushKey => DisplayFormat.AccountBrushKey(Owner);

    /// <summary>What a screen reader announces for the row: state, sender, subject, time, marks and preview.</summary>
    public string AccessibleName
    {
        get
        {
            var preview = DisplayText.Shorten(_localizer, Preview, MaxSpokenPreview);
            string?[] parts =
            [
                IsUnread ? _localizer["message.accessible.unread"] : null,
                Owner?.EmailAddress,
                Sender,
                HasCount ? _localizer.Plural("message.accessible.count", Summary.Conversation!.Count) : null,
                Subject,
                TimeText,
                IsFlagged ? _localizer["message.accessible.flagged"] : null,
                HasAttachments ? _localizer["message.accessible.attachments"] : null,
                preview,
            ];
            return DisplayText.List(_localizer, parts);
        }
    }
}

/// <summary>
/// An attachment shown in place of the message body: an image, decoded and shown by the application (no copy on
/// disk), or a temporary copy shown by a locked web view.
/// </summary>
public sealed record AttachmentPreview(AttachmentItemViewModel Item, Uri? Address, ViewedImage? Image = null)
{
    public string FileName => Item.FileName;

    public bool IsImage => Image is not null;

    /// <summary>The attachment is still on its way from the server: there is nothing to show yet.</summary>
    public bool IsOpening => Address is null && Image is null;

    /// <summary>The reading pane of the message it belongs to, when not the one showing it (a conversation).</summary>
    public ReadingViewModel? Source { get; init; }
}

/// <summary>An attachment card of the reading pane.</summary>
public sealed class AttachmentItemViewModel(AttachmentInfo attachment, Localizer localizer)
{
    public AttachmentInfo Attachment { get; } = attachment;

    public string FileName { get; } = attachment.FileName;

    /// <summary>Opens the attachment (its menu lives in a popup, outside the reading pane's tree).</summary>
    public System.Windows.Input.ICommand? Open { get; init; }

    /// <summary>Saves the attachment where the user chooses.</summary>
    public System.Windows.Input.ICommand? Save { get; init; }

    /// <summary>Accessible name of the arrow opening the attachment's menu.</summary>
    public string MenuName { get; } = localizer.Format("attachment.menu", ("name", attachment.FileName));

    /// <summary>File types that can run code when opened get a visible warning.</summary>
    public bool IsRisky { get; } = Application.Mail.AttachmentDownloads.IsPotentiallyExecutable(attachment.FileName);

    public string ToolTip { get; } = Application.Mail.AttachmentDownloads.IsPotentiallyExecutable(attachment.FileName)
        ? localizer.Format("attachment.risky", ("name", attachment.FileName))
        : localizer.Format("attachment.open.tip", ("name", attachment.FileName));

    public string SizeText { get; } = DisplayFormat.FileSize(attachment.Size, localizer);

    public IconKind Icon { get; } = attachment.ContentType switch
    {
        "application/pdf" => IconKind.FilePdf,
        _ when attachment.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => IconKind.FileImage,
        _ => IconKind.File,
    };

    public string IconBrushKey { get; } = attachment.ContentType == "application/pdf" ? "Brush.Category.Red" : "Brush.Category.Blue";
}
