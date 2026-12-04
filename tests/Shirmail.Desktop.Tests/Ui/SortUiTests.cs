// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The list sorted by date, sender, size or unread state, with headings between the groups.</summary>
public sealed class SortUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_list_is_sorted_and_grouped(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";

        // By date: no heading by default; by period when asked, the first row opening "Today".
        Assert.True(mailbox.IsOrderNewest);
        Assert.All(mailbox.Messages, m => Assert.Null(m.GroupHeader));
        mailbox.GroupByPeriod = true;
        Assert.Equal(harness.Localizer["list.group.today"], mailbox.Messages[0].GroupHeader);
        Assert.Contains(mailbox.Messages.Skip(1), m => m.GroupHeader is not null);
        UiHarness.Capture(window, $"list-grouped-{suffix}");

        mailbox.SortByCommand.Execute(MessageOrder.Oldest);
        UiHarness.WaitUntil(() => mailbox.Messages.Count > 1 && mailbox.Messages[0].Summary.Date <= mailbox.Messages[^1].Summary.Date, "oldest first");

        mailbox.SortByCommand.Execute(MessageOrder.Sender);
        static List<string> Senders(Shirmail.Desktop.ViewModels.MailboxViewModel box) => [.. box.Messages.Select(m => m.Summary.From?.Name ?? m.Summary.From?.Address ?? string.Empty)];
        UiHarness.WaitUntil(() => Senders(mailbox).SequenceEqual(Senders(mailbox).Order(StringComparer.OrdinalIgnoreCase)), "by sender");
        Assert.All(mailbox.Messages.Where(m => m.GroupHeader is not null), m => Assert.Equal(m.Sender, m.GroupHeader));

        mailbox.SortByCommand.Execute(MessageOrder.UnreadFirst);
        UiHarness.WaitUntil(() => mailbox.Messages.SkipWhile(m => m.IsUnread).All(m => !m.IsUnread) && mailbox.Messages[0].GroupHeader == harness.Localizer["list.group.unread"], "unread first");
        var firstRead = mailbox.Messages.ToList().FindIndex(m => !m.IsUnread);
        Assert.True(firstRead < 0 || mailbox.Messages.Skip(firstRead).All(m => !m.IsUnread), "every unread message comes before the read ones");
        Assert.Equal(harness.Localizer["list.group.unread"], mailbox.Messages[0].GroupHeader);
        UiHarness.Capture(window, $"list-unread-first-{suffix}");

        mailbox.SortByCommand.Execute(MessageOrder.Largest);
        UiHarness.WaitUntil(() => mailbox.Messages.Zip(mailbox.Messages.Skip(1)).All(p => p.First.Summary.Size >= p.Second.Summary.Size), "largest first");
        window.Close();
    }
}
