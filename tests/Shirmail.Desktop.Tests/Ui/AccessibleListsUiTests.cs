// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Screen readers hear what each row of a list is, never the name of an internal type.</summary>
public sealed class AccessibleListsUiTests
{
    private static string Spoken(Control control) => ControlAutomationPeer.CreatePeerForElement(control).GetName();

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("fr")]
    public void Every_list_row_of_the_main_window_has_a_meaningful_name(string language)
    {
        using var harness = new UiHarness(language);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Pump();

        var rows = window.GetVisualDescendants().OfType<ListBoxItem>().ToList();
        Assert.True(rows.Count > 10);
        foreach (var row in rows)
        {
            var name = Spoken(row);
            Assert.False(string.IsNullOrWhiteSpace(name), "a row without a name");
            Assert.DoesNotContain("ViewModel", name, StringComparison.Ordinal);
            Assert.DoesNotContain("Shirmail.", name, StringComparison.Ordinal);
            Assert.DoesNotContain("[", name, StringComparison.Ordinal);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Message_and_folder_rows_say_what_matters()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Pump();
        var mailbox = shell.Mailbox!;

        var messages = UiHarness.Find<ListBox>(window, "MessageList");
        var sophie = mailbox.Messages.First(m => m.Sender == "Sophie Martin");
        var row = (ListBoxItem)messages.ContainerFromItem(sophie)!;
        var name = Spoken(row);
        Assert.StartsWith(sophie.IsUnread ? "Unread, Sophie Martin, Devis site internet, " : "Sophie Martin, Devis site internet, ", name, StringComparison.Ordinal);
        Assert.Contains("Has attachments", name, StringComparison.Ordinal);
        Assert.Contains("Bonjour Hélène", name, StringComparison.Ordinal);

        // Reading the message updates what is announced.
        mailbox.SelectedMessage = sophie;
        UiHarness.WaitUntil(() => !sophie.IsUnread, "message read");
        Assert.StartsWith("Sophie Martin, ", Spoken(row), StringComparison.Ordinal);

        var folders = UiHarness.Find<ListBox>(window, "SystemFolderList");
        var inbox = (ListBoxItem)folders.ContainerFromIndex(0)!;
        Assert.Matches(@"^Inbox, \d+ unread messages?$", Spoken(inbox));
        window.Close();
    }
}
