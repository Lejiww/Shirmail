// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mobile.Controls;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The message list of the phone: what its rows show, what a finger does on them, and its older messages.</summary>
public sealed class PhoneMessageListTests
{
    private const int PhoneWidth = 412;
    private const int PhoneHeight = 892;

    public static bool Requested => PhoneShowcaseScreenshotTests.Requested;

    private static (UiHarness Harness, ShellViewModel Shell, Window Window) Open(AppTheme theme, double textScale = 1, Action<TestMailServer>? fill = null, bool secondAccount = false)
    {
        var server = ShowcaseScreenshotTests.Mailbox(UiHarness.Now);
        server["INBOX"].Add("A sender whose name is far too long for the width of a phone", "long@example.org", "A subject that is far too long for the width of a phone, and is cut with an ellipsis", "Text.", UiHarness.Now.AddMinutes(2), attachment: true, flagged: true);
        fill?.Invoke(server);
        var harness = new UiHarness("en", theme, server: server);
        harness.Localizer.DeviceVariant = "phone";
        harness.Localizer.HidesKeyboardShortcuts = true;
        DeviceTraits.IsPhone = true;
        harness.Appearance.Apply(new UserPreferences { Theme = theme, TextScale = textScale });
        UiHarness.Run(() => harness.AddAccountAsync(ShowcaseScreenshotTests.Persona, ShowcaseScreenshotTests.PersonaAddress));
        if (secondAccount)
        {
            UiHarness.Run(() => harness.AddAccountAsync("Second", "second@example.net"));
        }

        var shell = harness.CreateShell();
        return (harness, shell, Show(shell));
    }

    private static Window Show(ShellViewModel shell)
    {
        var window = new Window { Content = new PhoneShellView { DataContext = shell }, Width = PhoneWidth, Height = PhoneHeight };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return window;
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData(AppTheme.Light, 1.0)]
    [InlineData(AppTheme.Dark, 1.0)]
    [InlineData(AppTheme.Light, 1.4)]
    public void Rows_show_the_message_and_its_marks(AppTheme theme, double textScale)
    {
        var (harness, shell, window) = Open(theme, textScale);
        using var _ = harness;
        var name = FormattableString.Invariant($"phone-list-{theme}-{textScale * 100:0}").ToLowerInvariant();
        UiHarness.Capture(window, name);
        var mailbox = shell.Mailbox!;
        mailbox.TogglePickCommand.Execute(mailbox.Messages[1]);
        mailbox.TogglePickCommand.Execute(mailbox.Messages[3]);
        UiHarness.Capture(window, name + "-picking");
        mailbox.StopPickingCommand.Execute(null);
        mailbox.GroupByPeriod = true;
        UiHarness.Capture(window, name + "-headings");
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Rows_of_all_inboxes_say_which_account_received_the_message()
    {
        var (harness, shell, window) = Open(AppTheme.Light, secondAccount: true);
        using var _ = harness;
        UiHarness.Run(() => shell.ShowAllInboxesCommand.ExecuteAsync(null));
        UiHarness.Capture(window, "phone-list-all-inboxes");
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void A_finger_on_the_avatar_ticks_the_row_and_on_the_row_opens_it()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var second = Row(window, mailbox.Messages[1]);

        Tap(window, second, second.AreaOf(PhoneMessageRow.RowPart.Avatar).Center);
        Assert.True(mailbox.IsPicking);
        Assert.True(mailbox.Messages[1].IsPicked);
        Assert.Null(mailbox.SelectedMessage);
        Assert.False(second.IsHeld);

        // Rows are being ticked: a tap anywhere on a row, or on its avatar, ticks it once.
        var third = Row(window, mailbox.Messages[2]);
        Tap(window, third, new Point(200, 30));
        Assert.True(mailbox.Messages[2].IsPicked);
        Assert.False(third.IsHeld);
        Tap(window, third, third.AreaOf(PhoneMessageRow.RowPart.Avatar).Center);
        Assert.False(mailbox.Messages[2].IsPicked);

        mailbox.StopPickingCommand.Execute(null);
        Tap(window, third, new Point(200, 30));
        Assert.Same(mailbox.Messages[2], mailbox.SelectedMessage);
        Assert.False(third.IsHeld);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void The_star_is_pressed_only_where_it_shows()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var starred = mailbox.Messages[0];
        Assert.True(starred.IsFlagged);
        var row = Row(window, starred);
        Tap(window, row, row.AreaOf(PhoneMessageRow.RowPart.Star).Center);
        UiHarness.WaitUntil(() => !starred.IsFlagged, "star taken off");
        Assert.Null(mailbox.SelectedMessage);

        // Now hidden: the same place opens the message, like the rest of the row.
        Tap(window, row, row.AreaOf(PhoneMessageRow.RowPart.Star).Center);
        Assert.Same(starred, mailbox.SelectedMessage);
        Assert.False(starred.IsFlagged);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void A_held_row_opens_its_own_menu()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        foreach (var index in new[] { 2, 1 })
        {
            var row = Row(window, mailbox.Messages[index]);
            row.RaiseEvent(new ContextRequestedEventArgs());
            UiHarness.Pump();
            Assert.True(row.ContextMenu!.IsOpen);
            Assert.Same(mailbox.Messages[index], row.ContextMenu.DataContext);
            Assert.Same(mailbox.Messages[index], mailbox.MenuTarget);
            row.ContextMenu.Close();
            UiHarness.Pump();
        }

        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void A_screen_reader_reads_the_row_and_presses_its_parts()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var item = shell.Mailbox!.Messages[1];
        var peer = ControlAutomationPeer.CreatePeerForElement(Row(window, item));
        Assert.Equal(item.AccessibleName, peer.GetName());
        Assert.Equal(AutomationControlType.ListItem, peer.GetAutomationControlType());

        var parts = peer.GetChildren();
        Assert.Equal([harness.Localizer["list.row.select"], harness.Localizer["action.toggleStar"]], parts.Select(p => p.GetName()));
        Assert.All(parts, p => Assert.True(p.GetBoundingRectangle().Width > 0));
        var starred = item.IsFlagged;
        ((IInvokeProvider)parts[1]).Invoke();
        UiHarness.WaitUntil(() => item.IsFlagged != starred, "star");
        ((IInvokeProvider)parts[0]).Invoke();
        Assert.True(item.IsPicked);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Older_messages_come_before_the_end_of_the_list()
    {
        var (harness, shell, window) = Open(AppTheme.Light, fill: server =>
        {
            for (var i = 0; i < 320; i++)
            {
                server["INBOX"].Add("Sender " + i, $"s{i}@example.org", "Older message " + i, "Text.", UiHarness.Now.AddDays(-30).AddMinutes(-i));
            }
        });
        using var _ = harness;
        var inbox = shell.Mailbox!.SelectedFolder!.Folder.Id;
        UiHarness.WaitUntil(() => UiHarness.Run(() => harness.MailStore.GetMessagesAsync(inbox, 0, 400, false, CancellationToken.None)).Count >= 320, "the first synchronization");
        window.Close();

        // Opened again, the messages already on the phone: one page of them.
        shell = harness.CreateShell();
        window = Show(shell);
        var mailbox = shell.Mailbox!;
        var list = UiHarness.Find<PhoneMessageList>(window, "MessageList");
        var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        UiHarness.Pump();
        var first = mailbox.Messages.Count;
        Assert.Equal(MailboxViewModel.PageSize, first);

        // At the top nothing more is read; three screens before the end, the next page is.
        scroller.Offset = new Vector(0, scroller.Extent.Height - (scroller.Viewport.Height * 4));
        UiHarness.WaitUntil(() => mailbox.Messages.Count > first, "the second page");
        for (var i = 0; i < 12 && mailbox.Messages.Count < 320; i++)
        {
            var shown = mailbox.Messages.Count;
            UiHarness.Pump();
            scroller.Offset = new Vector(0, scroller.Extent.Height);
            UiHarness.WaitUntil(() => mailbox.Messages.Count > shown, "the next page");
        }

        Assert.True(mailbox.Messages.Count >= 320);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Rows_follow_the_text_size_and_the_theme()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var list = UiHarness.Find<PhoneMessageList>(window, "MessageList");
        var row = Row(window, shell.Mailbox!.Messages[1]);
        var (height, colour) = (row.Bounds.Height, list.Look.Primary);

        harness.Appearance.Apply(new UserPreferences { Theme = AppTheme.Dark, TextScale = 1.4 });
        UiHarness.Pump();
        Assert.True(row.Bounds.Height > height + 10);
        Assert.NotEqual(((ISolidColorBrush)colour!).Color, ((ISolidColorBrush)list.Look.Primary!).Color);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void A_thrown_list_glides_and_stops_at_its_end()
    {
        var (harness, _, window) = Open(AppTheme.Light);
        using var __ = harness;
        var scroller = UiHarness.Find<PhoneMessageList>(window, "MessageList").GetVisualDescendants().OfType<ScrollViewer>().First();
        UiHarness.Pump();
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);

        var finger = window.TouchBegin(new Point(200, 700));
        for (var y = 660; y >= 300; y -= 40)
        {
            window.TouchMove(finger, new Point(200, y));
            UiHarness.Pump();
        }

        window.TouchEnd(finger, new Point(200, 300));
        UiHarness.WaitUntil(() => scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 1, "the end of the list");
        Assert.True(scroller.Offset.Y <= scroller.Extent.Height - scroller.Viewport.Height + 0.5);
        window.Close();
    }

    private static PhoneMessageRow Row(Window window, MessageItemViewModel item)
    {
        UiHarness.Pump();
        return window.GetVisualDescendants().OfType<PhoneMessageRow>().First(r => ReferenceEquals(r.DataContext, item));
    }

    private static void Tap(Window window, PhoneMessageRow row, Point at)
    {
        var point = row.TranslatePoint(at, window)!.Value;
        var finger = window.TouchBegin(point);
        window.TouchEnd(finger, point);
        UiHarness.Pump();
    }
}
