// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The card that offers to copy the sign-in code of the message being read.</summary>
public sealed class LoginCodeUiTests
{
    private const string Service = "no-reply@service.example.org";

    private sealed class FakeClipboard : ITextClipboard
    {
        public List<(string Text, bool Sensitive)> Copies { get; } = [];

        public bool Fails { get; set; }

        public Task SetTextAsync(string text, bool sensitive, CancellationToken cancellationToken)
        {
            if (Fails)
            {
                throw new InvalidOperationException("Clipboard busy");
            }

            Copies.Add((text, sensitive));
            return Task.CompletedTask;
        }
    }

    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var inbox = harness.Server["INBOX"];
        inbox.Add("Example Service", Service, "Your sign-in code", "Hello,\n\nYour verification code is 004271.\nIt expires in 10 minutes.", UiHarness.Now.AddMinutes(5));
        inbox.Add("Example Shop", "shop@example.org", "Your order", "Order 482931 has shipped. Code promo 112233 for your next order.", UiHarness.Now.AddMinutes(4));
        inbox.Add("Example Bank", "bank@example.org", "Security", string.Empty, UiHarness.Now.AddMinutes(3),
            html: "<p style=\"display:none\">verification code 999999</p><p>Your <b>security code</b>: <span>55 0142</span></p>");
        harness.Server["Spam"].Add("Example Service", Service, "Your sign-in code", "Your verification code is 777888.", UiHarness.Now.AddMinutes(2));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static ReadingViewModel Read(MailboxViewModel mailbox, string subject)
    {
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject == subject);
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.Message == mailbox.SelectedMessage, "message read");
        UiHarness.Pump();
        return mailbox.Reading;
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_code_of_the_message_opened_is_copied_only_when_asked(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var clipboard = new FakeClipboard();

        var reading = Read(mailbox, "Your sign-in code");
        var card = Assert.IsType<LoginCodeViewModel>(reading.LoginCode);
        Assert.Equal("004271", card.Code);
        Assert.Equal("004 271", card.DisplayCode);
        Assert.True(UiHarness.Find<Border>(window, "LoginCodeCard").IsEffectivelyVisible);
        Assert.Equal(harness.Localizer["reading.loginCode.copy"], UiHarness.Find<Button>(window, "LoginCodeCopy").Content as string);
        Assert.Empty(clipboard.Copies);
        UiHarness.Capture(window, $"login-code-{theme.ToString().ToLowerInvariant()}-{language}");

        UiHarness.Run(() => card.CopyAsync(clipboard));
        Assert.Equal([("004271", true)], clipboard.Copies);
        Assert.Equal(harness.Localizer["reading.loginCode.copied"], card.StatusText);
        Assert.DoesNotContain("004271", card.StatusText, StringComparison.Ordinal);

        // A refused copy says so, never "copied".
        clipboard.Fails = true;
        UiHarness.Run(() => card.CopyAsync(clipboard));
        Assert.True(card.HasFailed);
        Assert.Equal(harness.Localizer["reading.loginCode.failed"], card.StatusText);
        window.Close();
    }

    [AvaloniaFact]
    public void Other_numbers_hidden_text_and_unwanted_mail_get_no_card_and_a_new_message_drops_the_old_one()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;

        Assert.NotNull(Read(mailbox, "Your sign-in code").LoginCode);
        var shop = Read(mailbox, "Your order");
        Assert.Null(shop.LoginCode);
        Assert.False(UiHarness.Find<Border>(window, "LoginCodeCard").IsEffectivelyVisible);

        // In HTML, only what is shown counts.
        Assert.Equal("550142", Read(mailbox, "Security").LoginCode?.Code);

        // Spam: no code offered, even a plain one.
        mailbox.SelectedFolder = mailbox.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Junk);
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 1, "spam shown");
        Assert.Null(Read(mailbox, "Your sign-in code").LoginCode);
        window.Close();
    }

    [AvaloniaFact]
    public void The_setting_turns_the_card_off_at_once_and_two_quick_openings_keep_the_last_message()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var reading = Read(mailbox, "Your sign-in code");
        Assert.NotNull(reading.LoginCode);

        harness.Session.Current = harness.Session.Current with { OfferLoginCodes = false };
        UiHarness.Pump();
        Assert.Null(reading.LoginCode);
        Assert.Null(Read(mailbox, "Security").LoginCode);

        harness.Session.Current = harness.Session.Current with { OfferLoginCodes = true };
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject == "Your sign-in code");
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject == "Your order");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.Message?.Subject == "Your order", "last message read");
        UiHarness.Pump();
        Assert.Null(mailbox.Reading.LoginCode);
        window.Close();
    }

    [AvaloniaFact]
    public void A_sender_found_forged_in_the_message_details_loses_its_card()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var reading = Read(mailbox, "Your sign-in code");
        Assert.NotNull(reading.LoginCode);

        reading.NoteOrigin(reading.Message!.Summary.Key, OriginVerdict.Unverified);
        Assert.NotNull(reading.LoginCode);
        reading.NoteOrigin(reading.Message!.Summary.Key, OriginVerdict.Failed);
        Assert.Null(reading.LoginCode);
        window.Close();
    }
}
