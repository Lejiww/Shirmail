// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The four mail layouts (Settings, Appearance): where a message opens, and how the list reads.</summary>
public sealed class MailLayoutUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(MailLayout layout, AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness("en", theme);
        harness.Session.Current = harness.Session.Current with { Layout = layout };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static void OpenFirst(ShellViewModel shell)
    {
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message open");
        UiHarness.Pump();
    }

    [AvaloniaFact]
    public void Classic_keeps_the_list_and_the_message_side_by_side()
    {
        var (harness, shell, window) = Open(MailLayout.Classic);
        using var _ = harness;
        OpenFirst(shell);
        var list = UiHarness.Find<Border>(window, "MessageListPane");
        var reading = UiHarness.Find<Border>(window, "ReadingPane");
        Assert.True(list.IsEffectivelyVisible);
        Assert.True(reading.IsEffectivelyVisible);
        Assert.True(reading.Bounds.X >= list.Bounds.Right - 1);
        Assert.False(UiHarness.Find<Button>(window, "BackButton").IsVisible);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Reading_pane_below_puts_the_message_under_the_list(AppTheme theme)
    {
        var (harness, shell, window) = Open(MailLayout.ReadingBelow, theme);
        using var _ = harness;
        OpenFirst(shell);
        var list = UiHarness.Find<Border>(window, "MessageListPane");
        var reading = UiHarness.Find<Border>(window, "ReadingPane");
        Assert.True(list.IsEffectivelyVisible);
        Assert.True(reading.IsEffectivelyVisible);
        Assert.True(reading.Bounds.Y >= list.Bounds.Bottom - 1, "the message is under the list");
        Assert.Equal(list.Bounds.Width, reading.Bounds.Width, 1);
        UiHarness.Capture(window, $"layout-below-{theme.ToString().ToLowerInvariant()}");

        // Back to classic: side by side again.
        harness.Session.Current = harness.Session.Current with { Layout = MailLayout.Classic };
        UiHarness.Pump();
        Assert.True(reading.Bounds.X >= list.Bounds.Right - 1);
        Assert.Equal(0, reading.Bounds.Y, 1);
        window.Close();
    }

    [AvaloniaFact]
    public void List_only_opens_the_message_in_place_of_the_list_and_escape_goes_back()
    {
        var (harness, shell, window) = Open(MailLayout.ListOnly);
        using var _ = harness;
        var list = UiHarness.Find<Border>(window, "MessageListPane");
        var reading = UiHarness.Find<Border>(window, "ReadingPane");
        Assert.True(list.IsEffectivelyVisible);
        Assert.False(reading.IsEffectivelyVisible);
        UiHarness.Capture(window, "layout-listonly-list");

        OpenFirst(shell);
        Assert.False(list.IsEffectivelyVisible);
        Assert.True(reading.IsEffectivelyVisible);
        Assert.True(UiHarness.Find<Button>(window, "BackButton").IsEffectivelyVisible);
        UiHarness.Capture(window, "layout-listonly-message");

        shell.CloseOverlayCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(list.IsEffectivelyVisible);
        Assert.Null(shell.Mailbox!.SelectedMessage);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Table_shows_one_line_per_message_and_sorts_by_its_columns(AppTheme theme)
    {
        var (harness, shell, window) = Open(MailLayout.Table, theme);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var messages = UiHarness.Find<ListBox>(window, "MessageList");
        Assert.True(UiHarness.Find<Border>(window, "TableHeader").IsEffectivelyVisible);
        var rows = messages.GetVisualDescendants().OfType<Grid>().Where(g => g.Name == "TableRow").ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.True(r.Bounds.Height < 40));
        UiHarness.Capture(window, $"layout-table-{theme.ToString().ToLowerInvariant()}");

        UiHarness.Find<Button>(window, "TableSortSize").Command!.Execute(MessageOrder.Largest);
        UiHarness.WaitUntil(() => mailbox.IsOrderLargest && mailbox.Messages.Count > 1, "sorted by size");
        Assert.True(mailbox.Messages[0].Summary.Size >= mailbox.Messages[1].Summary.Size);

        UiHarness.Find<Button>(window, "TableSortDate").Command!.Execute(null);
        Assert.True(mailbox.IsOrderNewest);
        UiHarness.Find<Button>(window, "TableSortDate").Command!.Execute(null);
        Assert.True(mailbox.IsOrderOldest);

        // A message opens in place of the table; the card rows come back with another layout.
        OpenFirst(shell);
        Assert.False(UiHarness.Find<Border>(window, "MessageListPane").IsEffectivelyVisible);
        harness.Session.Current = harness.Session.Current with { Layout = MailLayout.Classic };
        UiHarness.Pump();
        Assert.DoesNotContain(messages.GetVisualDescendants().OfType<Grid>(), g => g.Name == "TableRow");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_layout_is_chosen_in_the_appearance_settings(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        settings.SelectedSection = settings.Sections.First(s => s.Section == SettingsSection.Appearance);
        UiHarness.Run(() => Task.Delay(200));
        UiHarness.Pump();
        var box = UiHarness.Find<ListBox>(window, "LayoutBox");
        Assert.Equal(4, box.ItemCount);
        Assert.Equal(MailLayout.Classic, settings.SelectedLayout!.Value);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-layout-{theme.ToString().ToLowerInvariant()}-{language}");

        settings.SelectedLayout = settings.LayoutOptions.First(o => o.Value == MailLayout.Table);
        settings.SelectedPreview = settings.PreviewOptions.First(o => o.Value == PreviewLines.Two);
        settings.SenderPictures = false;
        Assert.Equal(MailLayout.Table, harness.Session.Current.Layout);
        Assert.Equal(PreviewLines.Two, harness.Session.Current.Preview);
        Assert.False(harness.Session.Current.SenderPictures);
        window.Close();
    }
}
