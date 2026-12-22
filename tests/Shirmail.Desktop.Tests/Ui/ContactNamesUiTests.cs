// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The names saved in the contacts of a phone, wherever Shirmail names someone; never in what it sends.</summary>
public sealed class ContactNamesUiTests
{
    private const string Sophie = "sophie.martin@example.org";
    private const string Saved = "Zoé the web client";

    private static (UiHarness Harness, ShellViewModel Shell, TestDeviceContacts Contacts, Views.MainWindow Window) Open()
    {
        var contacts = new TestDeviceContacts(new DeviceContact(Sophie, Saved));
        var harness = new UiHarness(deviceContacts: contacts);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.WaitUntil(() => harness.ContactNames!.All.Count == 1 && shell.Mailbox!.Messages[0].Sender == Saved, "the saved name in the list");
        return (harness, shell, contacts, window);
    }

    [AvaloniaFact]
    public void The_list_and_the_message_open_follow_a_contact_renamed_on_the_phone()
    {
        var (harness, shell, contacts, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var first = mailbox.Messages[0];
        Assert.Equal("Z", first.Initial);
        Assert.Contains(Saved, first.AccessibleName, StringComparison.Ordinal);
        Assert.Equal("Contact Pro", mailbox.Messages[1].Sender);

        mailbox.SelectedMessage = first;
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Capture(window, "contact-names");
        Assert.Contains(UiHarness.Find<Avalonia.Controls.Border>(window, "ReadingPane").GetVisualDescendantsOfType<Avalonia.Controls.TextBlock>(), t => t.IsEffectivelyVisible && t.Text == Saved);

        contacts.Contacts[0] = new DeviceContact(Sophie, "Sophie website");
        contacts.Raise();
        UiHarness.WaitUntil(() => first.Sender == "Sophie website", "the new name in the list");
        Assert.Equal("S", first.Initial);
        Assert.DoesNotContain(window.GetVisualDescendantsOfType<Avalonia.Controls.TextBlock>(), t => t.IsEffectivelyVisible && t.Text == Saved);
        window.Close();
    }

    [AvaloniaFact]
    public void A_search_by_the_saved_name_finds_the_messages()
    {
        var (harness, shell, _, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SearchText = "zoe web";
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 1, "the message of the contact found");
        Assert.Equal(Sophie, mailbox.Messages[0].Summary.From!.Address);
        window.Close();
    }

    [AvaloniaFact]
    public void The_reply_shows_the_saved_name_but_does_not_send_it()
    {
        var (harness, shell, _, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Run(() => mailbox.ReplyCommand.ExecuteAsync(null));
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        var chip = Assert.Single(compose.ToField.Chips);
        Assert.Equal(Saved, chip.Label);
        Assert.Equal($"Sophie Martin <{Sophie}>", compose.ToField.Text);

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        using var sent = MimeKit.MimeMessage.Load(new MemoryStream(Assert.Single(harness.Smtp.Sent).Mime));
        Assert.Equal("Sophie Martin", Assert.Single(sent.To.Mailboxes).Name);
        Assert.DoesNotContain("web client", sent.ToString(), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Stacks_are_named_after_the_contacts()
    {
        var (harness, shell, contacts, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.ShowStacksCommand.ExecuteAsync(null));
        var page = shell.StacksPage!;
        UiHarness.WaitUntil(() => page.HasLoaded && !page.IsLoading, "stacks grouped");
        Assert.Contains(page.Stacks, s => s.Title == Saved);

        contacts.Contacts.Clear();
        contacts.Raise();
        UiHarness.WaitUntil(() => page.Stacks.Any(s => s.Title == "Sophie Martin"), "the stack under the name of the messages");
        window.Close();
    }

    [AvaloniaFact]
    public void A_notification_prepared_with_no_window_names_the_contact()
    {
        using var harness = new UiHarness(deviceContacts: new TestDeviceContacts(new DeviceContact("pierre@example.org", "Brother")));
        var account = UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, true, new AccountNotifications { NewMailDetail = NotificationDetail.SenderAndSubject }, CancellationToken.None));
        var check = new BackgroundMailCheck(
            new AccountQueries(harness.Accounts),
            harness.Queries,
            harness.OutboxProcessor,
            new SynchronizeAndSort(harness.Sync, harness.Senders, harness.Rules),
            harness.Session,
            harness.Localizer,
            harness.Notifier,
            NullLogger<BackgroundMailCheck>.Instance,
            harness.ContactNames);
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));
        harness.Notifier.Shown.Clear();
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));
        Assert.Equal("Brother: Rendez-vous demain", Assert.Single(harness.Notifier.Shown).Body);
    }
}
