// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using MimeKit;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Recipients as chips: a name holding a comma ("Muller-Klein, Anna - ACME") stays one recipient from
/// the reply to the server; each chip opens a panel to copy, edit, remove, or make a contact card.
/// </summary>
public sealed class RecipientChipsUiTests
{
    private const string Anna = "Muller-Klein, Anna - ACME";

    private static RecipientFieldViewModel Field(UiHarness harness) => new(harness.Localizer, harness.Contacts);

    [AvaloniaFact]
    public void Typing_a_separator_makes_a_chip_and_a_quoted_name_keeps_its_comma()
    {
        using var harness = new UiHarness();
        var field = Field(harness);

        field.Typed = "ada@example.org,";
        Assert.Equal(["ada@example.org"], field.Chips.Select(c => c.Email));
        Assert.Equal(string.Empty, field.Typed);

        // Inside quotes, the comma belongs to the name; the closing ">" finishes the recipient.
        field.Typed = "\"Doe, John\" <john@exam";
        Assert.Single(field.Chips);
        field.Typed = "\"Doe, John\" <john@example.org>";
        Assert.Equal(["ada@example.org", "john@example.org"], field.Chips.Select(c => c.Email));
        Assert.Equal("Doe, John", field.Chips[1].Label);

        // Pasted from Outlook: no quotes, ";" between people; the name is put back together.
        field.Typed = $"{Anna} <anna.mk@acme.example>; Bob <bob@example.org>; sam@exa";
        Assert.Equal(["ada@example.org", "john@example.org", "anna.mk@acme.example", "bob@example.org"], field.Chips.Select(c => c.Email));
        Assert.Equal(Anna, field.Chips[2].Label);
        Assert.Equal("sam@exa", field.Typed);
        Assert.Equal($"ada@example.org, \"Doe, John\" <john@example.org>, \"{Anna}\" <anna.mk@acme.example>, Bob <bob@example.org>, sam@exa", field.Text);

        // Leaving the field: the rest becomes a chip, red because it is not an address.
        field.Commit();
        Assert.False(field.Chips[^1].IsValid);
        Assert.Equal(string.Empty, field.Typed);

        // The same address again is not added twice.
        field.Typed = "ADA@example.org;";
        Assert.Equal(5, field.Chips.Count);
    }

    [AvaloniaFact]
    public void Backspace_marks_the_last_chip_then_removes_it_and_edit_gives_it_back_as_text()
    {
        using var harness = new UiHarness();
        var field = Field(harness);
        field.Load("Ada <ada@example.org>, bob@example.org");

        field.BackspaceOnEmpty();
        Assert.True(field.Chips[1].IsSelected);
        Assert.Equal(2, field.Chips.Count);
        field.BackspaceOnEmpty();
        Assert.Equal(["ada@example.org"], field.Chips.Select(c => c.Email));

        field.Chips[0].EditCommand.Execute(null);
        Assert.Empty(field.Chips);
        Assert.Equal("Ada <ada@example.org>", field.Typed);
    }

    [AvaloniaFact]
    public void A_reply_to_a_name_with_a_comma_goes_to_that_one_person()
    {
        using var harness = new UiHarness();
        harness.Server["INBOX"].Add(Anna, "anna.mk@acme.example", "Lieferung KW 45", "Guten Tag,\n\nanbei die Liefertermine.", UiHarness.Now.AddMinutes(-5));
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject == "Lieferung KW 45");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");

        UiHarness.Run(() => mailbox.ReplyCommand.ExecuteAsync(null));
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        var composeWindow = Assert.Single(window.ChildWindows);
        UiHarness.Pump();

        // One chip, with the whole name; the field reads back as one recipient.
        var chip = Assert.Single(compose.ToField.Chips);
        Assert.Equal(Anna, chip.Label);
        Assert.Equal("anna.mk@acme.example", chip.Email);
        Assert.Equal($"\"{Anna}\" <anna.mk@acme.example>", compose.To);
        var box = UiHarness.Find<RecipientBox>(composeWindow, "ToRecipients");
        Assert.Single(box.ChipButtons);
        UiHarness.Capture(composeWindow, "compose-recipient-chips");

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count == 1, "reply sent");
        Assert.Equal(["anna.mk@acme.example"], harness.Smtp.Sent[0].Recipients);
        var sent = MimeMessage.Load(new MemoryStream(harness.Smtp.Sent[0].Mime));
        Assert.Equal(Anna, Assert.Single(sent.To.Mailboxes).Name);
        window.Close();
    }

    [AvaloniaFact]
    public void The_panel_of_a_chip_makes_a_contact_card_that_names_the_recipient_and_is_suggested()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(window.ChildWindows);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.To = "anna.mk@acme.example, oops";
        UiHarness.Pump();
        var box = UiHarness.Find<RecipientBox>(composeWindow, "ToRecipients");
        Assert.Equal(2, box.ChipButtons.Count);
        Assert.Contains("invalid", box.ChipButtons[1].Classes);

        // Pressing the chip opens its panel: who it is and what can be done.
        box.ChipButtons[0].Flyout!.ShowAt(box.ChipButtons[0]);
        var chip = compose.ToField.Chips[0];
        UiHarness.WaitUntil(() => !chip.HasContact && chip.CanHaveContact, "panel ready");
        UiHarness.Pump();
        Assert.Equal(harness.Localizer["recipient.contact.add"], chip.ContactActionLabel);
        UiHarness.Capture(composeWindow, "compose-recipient-panel");

        chip.StartContactCommand.Execute(null);
        chip.CardName = Anna;
        chip.CardCompany = "ACME";
        chip.CardPhone = "+33 1 23 45 67 89";
        UiHarness.Pump();
        UiHarness.Capture(composeWindow, "compose-recipient-contact");
        UiHarness.Run(() => chip.SaveContactCommand.ExecuteAsync(null));

        Assert.False(chip.IsEditingContact);
        Assert.True(chip.HasContact);
        Assert.Equal("ACME", chip.Company);
        Assert.Equal(Anna, chip.Label); // the card's name now names the recipient
        Assert.StartsWith($"\"{Anna}\" <anna.mk@acme.example>", compose.To, StringComparison.Ordinal);
        var card = UiHarness.Run(() => harness.Contacts.FindAsync("ANNA.MK@acme.example", CancellationToken.None));
        Assert.Equal(("ACME", "+33 1 23 45 67 89"), (card!.Company, card.Phone));
        UiHarness.Capture(composeWindow, "compose-recipient-contact-saved");

        // The card is suggested, under its name, in a new message.
        var other = compose.CcField;
        var found = UiHarness.Run(() => compose.SuggestRecipientsAsync(other, "anna", CancellationToken.None));
        Assert.Equal(Anna, found[0].Name);

        // Remove from the panel: the chip goes.
        box.ChipButtons[0].Flyout!.Hide();
        compose.ToField.Chips[1].RemoveCommand.Execute(null);
        UiHarness.Pump();
        Assert.Single(box.ChipButtons);
        Assert.Equal($"\"{Anna}\" <anna.mk@acme.example>", compose.To);
        window.Close();
    }

    [AvaloniaFact]
    public void Typing_in_the_field_makes_chips_and_backspace_takes_them_away()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(window.ChildWindows);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        var box = UiHarness.Find<RecipientBox>(composeWindow, "ToRecipients");
        box.InputBox.Focus();

        composeWindow.KeyTextInput("zoe@example.org,");
        UiHarness.Pump();
        Assert.Single(box.ChipButtons);
        Assert.Equal(string.Empty, box.InputBox.Text);
        Assert.Equal("zoe@example.org", compose.To);

        composeWindow.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        composeWindow.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        UiHarness.Pump();
        Assert.Empty(box.ChipButtons);
        Assert.Equal(string.Empty, compose.To);
        window.Close();
    }

    [AvaloniaFact]
    public void The_typed_text_is_named_after_its_field_and_chips_made_again_leave_no_listener_behind()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(window.ChildWindows);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        var box = UiHarness.Find<RecipientBox>(composeWindow, "ToRecipients");
        Assert.Equal(harness.Localizer["compose.to"], Avalonia.Automation.AutomationProperties.GetName(box.InputBox));
        Assert.Equal(harness.Localizer["compose.cc"], Avalonia.Automation.AutomationProperties.GetName(UiHarness.Find<RecipientBox>(composeWindow, "CcRecipients").InputBox));

        compose.ToField.Add(new Shirmail.Domain.Mail.MailboxAddress("Ada", "ada@example.org"));
        compose.ToField.Add(new Shirmail.Domain.Mail.MailboxAddress("Zoe", "zoe@example.org"));
        compose.ToField.Add(new Shirmail.Domain.Mail.MailboxAddress("Bob", "bob@example.org"));
        UiHarness.Pump();
        Assert.Equal(3, box.ChipButtons.Count);
        Assert.Equal(3, box.PanelHandlerCount);

        compose.ToField.Remove(compose.ToField.Chips[0]);
        UiHarness.Pump();
        Assert.Equal(2, box.ChipButtons.Count);
        Assert.Equal(2, box.PanelHandlerCount);
        window.Close();
    }
}
