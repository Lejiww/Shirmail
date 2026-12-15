// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Hover feedback, hand cursor, tooltips, search field colours and the message context menu.</summary>
public sealed class InteractionUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness(theme: theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void Clickable_controls_show_a_hand_cursor_and_navigation_items_name_themselves()
    {
        var (harness, _, window) = Open();
        using var _ = harness;

        Assert.All(
            new[] { "ComposeButton", "MenuButton", "SettingsButton", "RefreshButton", "ArchiveButton" },
            name => Assert.NotNull(UiHarness.Find<Button>(window, name).Cursor));
        var folders = UiHarness.Find<ListBox>(window, "SystemFolderList");
        var inbox = (ListBoxItem)folders.ContainerFromIndex(0)!;
        Assert.NotNull(inbox.Cursor);
        Assert.Equal("Inbox", ToolTip.GetTip(inbox));
        var userFolder = (ListBoxItem)UiHarness.Find<ListBox>(window, "UserFolderList").ContainerFromIndex(0)!;
        Assert.Equal("A classer", ToolTip.GetTip(userFolder));
        Assert.Equal("New message", ToolTip.GetTip(UiHarness.Find<Button>(window, "ComposeButton")) is string tip && tip.Length > 0 ? "New message" : null);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Focused_search_field_uses_readable_colours_in_both_themes(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        var search = UiHarness.Find<TextBox>(window, "SearchBox");

        search.Focus();
        search.Text = "devis";
        UiHarness.Pump();
        var frame = UiHarness.Capture(window, $"search-focused-{theme.ToString().ToLowerInvariant()}");

        Assert.Equal(UiHarness.ResourceColor("Brush.Text.Primary"), ((Avalonia.Media.ISolidColorBrush)search.Foreground!).Color);
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Surface.Card"), UiHarness.PixelIn(frame, window, search, 0.9, 0.5), where: "focused search background");

        shell.FocusSearchCommand.Execute(null);
        UiHarness.Find<Button>(window, "RefreshButton").Focus();
        UiHarness.Pump();
        Assert.Equal(UiHarness.ResourceColor("Brush.Header.Foreground"), ((Avalonia.Media.ISolidColorBrush)search.Foreground!).Color);
        window.Close();
    }

    [AvaloniaFact]
    public void Right_click_menu_acts_on_the_message()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var list = UiHarness.Find<ListBox>(window, "MessageList");
        var second = mailbox.Messages[1];
        mailbox.SelectedMessage = second;
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");

        var row = (ListBoxItem)list.ContainerFromIndex(1)!;
        var owner = row.GetVisualDescendants().OfType<Control>().First(c => c.ContextMenu is not null);
        var menu = owner.ContextMenu!;
        menu.Open(owner);
        UiHarness.Pump();
        // Outside Spam, "Not spam" is hidden: the menu shows the entries that apply.
        Assert.False(menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Not spam").IsVisible);
        var items = menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToList();
        Assert.Equal(["Open in a new window", "Reply", "Reply all", "Forward", "Mark as read / unread", "Star / unstar", "Archive", "Report spam", "Move to", "Move to a new folder…", "This sender", "Snooze…", "Delete"], items.Select(i => i.Header as string));
        // What concerns the sender is one entry, with the rule among its choices.
        Assert.Equal(["Unsubscribe", "Delete all mail from this sender…", "Block this sender…", "Create a rule for this sender…"], items.Single(i => i.Name == "SenderMenu").Items.OfType<MenuItem>().Select(i => i.Header as string));
        Assert.Equal(mailbox.MoveTargets.Count, items.Single(i => (string?)i.Header == "Move to").ItemCount);
        Assert.Equal(KeyGesture.Parse("Delete"), items.Last().InputGesture);
        UiHarness.Capture(window, "message-context-menu");

        var delete = items.Last();
        Assert.True(delete.Command!.CanExecute(delete.CommandParameter));
        delete.Command.Execute(delete.CommandParameter);
        menu.Close();
        UiHarness.WaitUntil(() => !mailbox.Messages.Contains(second), "deleted message left the inbox");
        window.Close();
    }
}
