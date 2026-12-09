// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Mobile.Views;

/// <summary>
/// The head of a full-screen menu: what its entries act on (the message, the messages ticked, the folder, the
/// account), or else the name of the button that opened it. Built when the menu opens, in the language shown.
/// </summary>
internal static class MenuHeaders
{
    /// <summary>The head for a menu opened on this data (none when nothing can be said).</summary>
    public static Control? For(object? context, Control? owner)
    {
        var localizer = Localizer.Current;
        switch (context)
        {
            case MessageItemViewModel message:
                return Message(message);
            case FolderItemViewModel folder:
                return Head(FolderBadge(folder.Icon, folder.IconBrushKey), folder.Name, localizer is null ? null : FolderCounts(localizer, folder));
            case AccountItemViewModel account:
                return Head(Avatar(account.Initial, account.AvatarBrushKey), account.Address, account.UnreadText);
            case ShellViewModel { CurrentAccount: { } current } when owner?.Name?.StartsWith("CurrentAccount", StringComparison.Ordinal) == true:
                return Head(Avatar(current.Initial, current.AvatarBrushKey), current.Address, current.UnreadText);
            case MailboxViewModel mailbox when localizer is not null:
                return Targets(localizer, mailbox.ActionTargets);
        }

        // No data to describe: the menu says what it is, as its button does.
        return Name(owner) is { Length: > 0 } name ? Head(null, name, null) : null;
    }

    /// <summary>The head of a page of choices (Move to) for what it acts on.</summary>
    public static Control? ForChoices(string? title, MailboxViewModel? mailbox)
    {
        var localizer = Localizer.Current;
        if (mailbox is null || localizer is null || mailbox.ActionTargets.Count == 0)
        {
            return title is null ? null : Head(null, title, null);
        }

        var targets = mailbox.ActionTargets;
        var subject = targets.Count == 1 ? Subject(localizer, targets[0]) : localizer.Plural("selection.count", targets.Count);
        return Head(null, title ?? string.Empty, subject);
    }

    private static StackPanel? Targets(Localizer localizer, IReadOnlyList<MessageItemViewModel> targets) => targets.Count switch
    {
        0 => null,
        1 => Message(targets[0]),
        _ => Head(FolderBadge(IconKind.SelectAll, null), localizer.Plural("selection.count", targets.Count), null),
    };

    private static StackPanel Message(MessageItemViewModel message) =>
        Head(Avatar(message.Initial, message.AvatarBrushKey), message.Sender, Subject(Localizer.Current, message), message.TimeText);

    private static string Subject(Localizer? localizer, MessageItemViewModel message) => message.Subject;

    private static string FolderCounts(Localizer localizer, FolderItemViewModel folder)
    {
        var total = localizer.Plural("menu.header.messages", folder.Folder.TotalCount);
        return folder.Folder.UnreadCount > 0
            ? total + localizer["menu.header.separator"] + localizer.Plural("menu.header.unread", folder.Folder.UnreadCount)
            : total;
    }

    private static string? Name(Control? owner) =>
        owner is null ? null : AutomationProperties.GetName(owner) is { Length: > 0 } name ? name : ToolTip.GetTip(owner) as string;

    // Picture (or none), title, then up to two lines below it; a line under the whole.
    internal static StackPanel Head(Control? badge, string title, string? detail, string? note = null)
    {
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        var titleText = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        titleText.Bind(TextBlock.FontSizeProperty, titleText.GetResourceObservable("FontSize.Subtitle"));
        lines.Children.Add(titleText);
        if (!string.IsNullOrEmpty(detail))
        {
            lines.Children.Add(new TextBlock { Text = detail, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        if (!string.IsNullOrEmpty(note))
        {
            lines.Children.Add(new TextBlock { Text = note, Classes = { "caption" } });
        }

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(20, 4, 20, 12) };
        if (badge is not null)
        {
            badge.Margin = new Thickness(0, 0, 14, 0);
            row.Children.Add(badge);
        }

        Grid.SetColumn(lines, 1);
        row.Children.Add(lines);
        var divider = new Border { Classes = { "divider" } };
        var head = new StackPanel { Name = "PhoneMenuHeaderContent", Children = { row, divider } };
        AutomationProperties.SetName(head, title);
        return head;
    }

    internal static Border Avatar(string initial, string brushKey)
    {
        var circle = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), VerticalAlignment = VerticalAlignment.Center };
        ThemeBrush.SetBackground(circle, brushKey);
        var letter = new TextBlock { Text = initial, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        letter.Bind(TextBlock.ForegroundProperty, letter.GetResourceObservable("Brush.Primary.Foreground"));
        letter.Bind(TextBlock.FontSizeProperty, letter.GetResourceObservable("FontSize.Avatar"));
        circle.Child = letter;
        return circle;
    }

    internal static Border FolderBadge(IconKind icon, string? brushKey)
    {
        var square = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
        square.Bind(Border.BackgroundProperty, square.GetResourceObservable("Brush.Surface.App"));
        var glyph = new IconView { Kind = icon, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(TextBlock.FontSizeProperty, glyph.GetResourceObservable("Size.Icon.Status"));
        ThemeBrush.SetForeground(glyph, brushKey ?? "Brush.Text.Secondary");
        square.Child = glyph;
        return square;
    }
}
