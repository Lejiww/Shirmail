// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// A mailbox of several thousand messages: the list only builds the rows on screen, scrolls and
/// grows without rebuilding, and a background refresh keeps what the user loaded and where they are.
/// </summary>
public sealed class LargeMailboxUiTests(ITestOutputHelper output)
{
    private const int MessageCount = 3000;

    private static UiHarness LargeMailbox()
    {
        var harness = new UiHarness();
        var inbox = harness.Server["INBOX"];
        var start = UiHarness.Now.AddDays(-400);
        for (var i = 0; i < MessageCount; i++)
        {
            inbox.Add($"Sender {i % 97}", $"sender{i % 97}@example.org", $"Subject {i}", $"Body of message {i}.", start.AddHours(i * 3), seen: i % 3 != 0);
        }

        return harness;
    }

    private static int RealizedRows(Window window) =>
        UiHarness.Find<ListBox>(window, "MessageList").GetVisualDescendants().OfType<ListBoxItem>().Count(r => r.IsVisible);

    private void LoadAll(Window window, Shirmail.Desktop.ViewModels.MailboxViewModel mailbox)
    {
        var watch = Stopwatch.StartNew();
        var refused = 0;
        while (mailbox.Messages.Count < MessageCount)
        {
            var before = mailbox.Messages.Count;
            UiHarness.Run(() => mailbox.LoadMoreCommand.ExecuteAsync(null));

            // A page read while the list was being refreshed is left out, and asked for again as the user scrolls.
            refused = mailbox.Messages.Count > before ? 0 : refused + 1;
            Assert.True(refused < 20, $"stuck at {before} messages");
            if (refused > 0)
            {
                UiHarness.Settle(50);
            }
        }

        output.WriteLine($"Loaded {mailbox.Messages.Count} messages in {watch.ElapsedMilliseconds} ms; realized rows: {RealizedRows(window)}");
    }

    [AvaloniaFact]
    public void Only_the_rows_on_screen_are_built_even_with_thousands_of_messages()
    {
        using var harness = LargeMailbox();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        LoadAll(window, mailbox);

        var list = UiHarness.Find<ListBox>(window, "MessageList");
        var rows = RealizedRows(window);
        Assert.InRange(rows, 5, 60);

        // Jumping to the end builds the rows there, not the thousands in between.
        var watch = Stopwatch.StartNew();
        list.ScrollIntoView(mailbox.Messages.Count - 1);
        UiHarness.Pump();
        output.WriteLine($"Scrolled to the end in {watch.ElapsedMilliseconds} ms; realized rows: {RealizedRows(window)}");
        Assert.InRange(RealizedRows(window), 5, 60);
        Assert.NotNull(list.ContainerFromIndex(mailbox.Messages.Count - 1));
        window.Close();
    }

    [AvaloniaFact]
    public void Scrolling_down_goes_on_after_the_last_row_even_when_rows_above_left_the_cache()
    {
        using var harness = LargeMailbox();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        Assert.Equal(Shirmail.Desktop.ViewModels.MailboxViewModel.PageSize, mailbox.Messages.Count);
        var inbox = mailbox.SelectedFolder!.Folder.Id;
        var expected = UiHarness.Run(() => harness.MailStore.GetMessagesAsync(inbox, 0, 2 * Shirmail.Desktop.ViewModels.MailboxViewModel.PageSize, false, CancellationToken.None));

        // Three rows shown leave the cache (moved elsewhere by another device) before the list is refreshed.
        UiHarness.Run(() => harness.MailStore.RemoveLocallyAsync([.. mailbox.Messages.Take(3).Select(m => m.Key)], CancellationToken.None));
        UiHarness.Run(() => mailbox.LoadMoreCommand.ExecuteAsync(null));

        // The next page starts right after the last row shown: none of the following messages is skipped.
        Assert.Equal(expected.Skip(Shirmail.Desktop.ViewModels.MailboxViewModel.PageSize).Select(m => m.Key), mailbox.Messages.Skip(Shirmail.Desktop.ViewModels.MailboxViewModel.PageSize).Select(m => m.Key));
    }

    [AvaloniaFact]
    public void A_background_refresh_keeps_the_loaded_messages_the_selection_and_the_scroll_position()
    {
        using var harness = LargeMailbox();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        LoadAll(window, mailbox);

        var list = UiHarness.Find<ListBox>(window, "MessageList");
        var target = mailbox.Messages[2000];
        list.ScrollIntoView(2000);
        UiHarness.Pump();
        var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        var offset = viewer.Offset.Y;
        Assert.True(offset > 0);

        // A new message arrives while the user is far down the list.
        harness.Server["INBOX"].Add("Newcomer", "new@example.org", "Fresh news", "Hello.", UiHarness.Now);
        var watch = Stopwatch.StartNew();
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        output.WriteLine($"Synchronized and refreshed {mailbox.Messages.Count} messages in {watch.ElapsedMilliseconds} ms");

        Assert.Equal(MessageCount + 1, mailbox.Messages.Count);
        Assert.Equal("Fresh news", mailbox.Messages[0].Subject);
        Assert.Same(target, mailbox.Messages[2001]);
        UiHarness.Pump();
        var realized = list.GetVisualDescendants().OfType<ListBoxItem>().Where(r => r.IsVisible).Select(r => list.IndexFromContainer(r)).Order().ToList();
        output.WriteLine($"offset {offset} -> {list.GetVisualDescendants().OfType<ScrollViewer>().First().Offset.Y}; realized {string.Join(",", realized)}");
        Assert.NotNull(list.ContainerFromItem(target));
        var shifted = list.GetVisualDescendants().OfType<ScrollViewer>().First().Offset.Y;
        Assert.InRange(shifted, offset - 1, offset + 200);
        Assert.False(mailbox.IsEmpty);
        Assert.False(UiHarness.Find<Avalonia.Controls.TextBlock>(window, "EmptyFolderText").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_flag_changed_elsewhere_updates_the_row_in_place()
    {
        using var harness = LargeMailbox();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        var first = mailbox.Messages[0];
        var uid = first.Summary.Uid;
        Assert.False(first.IsFlagged);
        var folder = harness.Server["INBOX"];
        var (message, content) = folder.Messages[uid];
        folder.Messages[uid] = (message with { Flags = message.Flags | MessageMarks.Flagged }, content);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.Same(first, mailbox.Messages[0]);
        Assert.True(first.IsFlagged);
        window.Close();
    }
}
