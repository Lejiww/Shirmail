// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Reflection;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Two reads of the folders that overlap: the unread count shown is the one of the latest, whichever ends last.</summary>
public sealed class FolderCountOrderTests
{
    [Fact]
    public void A_read_older_than_the_one_shown_is_left_out()
    {
        var order = new ReadOrder();
        var older = order.Start();
        var later = order.Start();
        Assert.True(order.Shows(later));
        Assert.False(order.Shows(older));
        Assert.True(order.Shows(order.Start()));
    }

    [AvaloniaFact]
    public void An_unread_count_read_before_the_message_was_opened_never_comes_back()
    {
        LateFolders? late = null;
        using var harness = new UiHarness(readThrough: store => (IMailStore)(object)(late = LateFolders.Over(store)));
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        Assert.Equal("12", mailbox.SystemFolders[0].BadgeText);

        // A read finds 12 unread and is slow to answer; meanwhile the message is opened, and 11 are left.
        var held = late!.HoldNext();
        var slow = mailbox.ReloadFoldersAsync();
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.SystemFolders[0].BadgeText == "11", "message marked read");

        held.SetResult();
        UiHarness.Run(() => slow);

        Assert.Equal("11", mailbox.SystemFolders[0].BadgeText);
        Assert.Equal("11 unread messages", mailbox.UnreadText);
    }

    /// <summary>The local store, one read of the folders of which can be answered late.</summary>
    public class LateFolders : DispatchProxy
    {
        private IMailStore _store = null!;
        private TaskCompletionSource? _held;

        public static LateFolders Over(IMailStore store)
        {
            var late = (LateFolders)(object)Create<IMailStore, LateFolders>();
            late._store = store;
            return late;
        }

        public TaskCompletionSource HoldNext() => _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(_store, args);
            if (targetMethod.Name != nameof(IMailStore.GetFoldersAsync) || _held is not { } held)
            {
                return result;
            }

            _held = null;
            return AnswerAsync((Task<IReadOnlyList<MailFolder>>)result!, held.Task);
        }

        private static async Task<IReadOnlyList<MailFolder>> AnswerAsync(Task<IReadOnlyList<MailFolder>> read, Task held)
        {
            var folders = await read;
            await held;
            return folders;
        }
    }
}
