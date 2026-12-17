// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Compose;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Tests.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>S/MIME in the window: reading an encrypted and signed message, and the options of the editor.</summary>
public sealed class SmimeUiTests
{
    private const string Bob = "bob@example.org";
    private const string Secret = "The new door code is 4821.";

    /// <summary>A message from Bob, signed and encrypted for Hélène, on the server; both have their keys.</summary>
    private static async Task DeliverEncryptedAsync(UiHarness harness, SmimeTestPki pki, Account helene)
    {
        await harness.SmimeKeys.AddAuthorityAsync(pki.AuthorityDer, CancellationToken.None);
        var heleneCertificate = pki.Issue(helene.EmailAddress);
        await harness.SmimeKeys.AddIdentityAsync(helene.Id, heleneCertificate.Pfx, SmimeTestPki.Password, CancellationToken.None);
        var bob = AccountId.New();
        await harness.SmimeKeys.AddIdentityAsync(bob, pki.Issue(Bob).Pfx, SmimeTestPki.Password, CancellationToken.None);
        await harness.SmimeKeys.AddRecipientAsync(helene.EmailAddress, heleneCertificate.PublicDer, replace: false, CancellationToken.None);

        var mime = new MimeKitComposer().Compose(new OutgoingMessage(
            new MailboxAddress("Bob", Bob), [new MailboxAddress(null, helene.EmailAddress)], [], [], "Door code", Secret, [],
            "<door-code@example.org>", null, [], UiHarness.Now)).Transport;
        var protectedMime = await harness.Smime.ProtectAsync(bob, Bob, mime, sign: true, [helene.EmailAddress], CancellationToken.None);
        harness.Server["INBOX"].Add("Bob", Bob, "Door code", string.Empty, UiHarness.Now.AddMinutes(5), messageId: "<door-code@example.org>",
            size: protectedMime.Length, protectedMime: protectedMime, protection: MessageProtection.Encrypted);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void An_encrypted_and_signed_message_is_read_with_its_state_and_its_text_is_never_kept(AppTheme theme)
    {
        using var harness = new UiHarness(theme: theme);
        using var pki = new SmimeTestPki();
        var helene = UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => DeliverEncryptedAsync(harness, pki, helene));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Bob");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasSmimeStatus, "encrypted message read");
        UiHarness.Pump();

        Assert.Contains(Secret, mailbox.Reading.Body, StringComparison.Ordinal);
        Assert.True(mailbox.Reading.IsDecrypted);
        Assert.True(UiHarness.Find<Border>(window, "SmimeStatusPanel").IsVisible);
        var lines = mailbox.Reading.SmimeStatus!.Lines.Select(l => l.Text).ToList();
        Assert.Contains("Encrypted: only the recipients could read this message on its way.", lines);
        Assert.Contains(lines, l => l.StartsWith("Digitally signed by", StringComparison.Ordinal));
        Assert.Contains("The signer is the sender shown.", lines);

        // Only the encrypted bytes are kept on this device: no decrypted text, nothing to search.
        var key = mailbox.SelectedMessage!.Key;
        var cached = UiHarness.Run(() => harness.MailStore.GetContentAsync(key, CancellationToken.None));
        Assert.DoesNotContain(Secret, cached!.PlainText, StringComparison.Ordinal);
        Assert.NotNull(cached.ProtectedMime);
        UiHarness.Capture(window, $"smime-reading-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaFact]
    public void Encrypting_for_a_recipient_without_certificate_says_why_and_sends_nothing()
    {
        using var harness = new UiHarness();
        using var pki = new SmimeTestPki();
        var helene = UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.SmimeKeys.AddAuthorityAsync(pki.AuthorityDer, CancellationToken.None));
        UiHarness.Run(() => harness.SmimeKeys.AddIdentityAsync(helene.Id, pki.Issue(helene.EmailAddress).Pfx, SmimeTestPki.Password, CancellationToken.None));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        shell.NewMessageCommand.Execute(null);
        var composeWindow = Assert.Single(shell.ComposeWindows);
        var compose = composeWindow.Compose;
        UiHarness.WaitUntil(() => compose.IsSmimeAvailable, "S/MIME options shown");

        // Off by default.
        Assert.False(compose.SignMessage);
        Assert.False(compose.EncryptMessage);

        compose.To = "Zoé <zoe@example.org>";
        compose.Subject = "Plans";
        compose.Body = "Here are the plans.";
        compose.EncryptMessage = true;
        UiHarness.WaitUntil(() => compose.HasSmimeProblems, "missing certificate shown");
        Assert.Contains(compose.SmimeProblems, p => p.Contains("zoe@example.org", StringComparison.Ordinal));

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        Assert.Empty(harness.Smtp.Sent);
        Assert.Contains(compose.Errors, e => e.Contains("zoe@example.org", StringComparison.Ordinal));

        // The choice is kept with the draft.
        UiHarness.Run(compose.AutoSaveAsync);
        var draft = Assert.Single(UiHarness.Run(() => harness.Composer.ListAsync(helene.Id, CancellationToken.None)));
        Assert.Equal(new SmimeChoice(Sign: false, Encrypt: true), draft.Smime);
        window.Close();
    }
    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void A_certificate_is_imported_after_its_preview_and_its_password_is_not_kept(AppTheme theme)
    {
        using var harness = new UiHarness(theme: theme);
        using var pki = new SmimeTestPki();
        var helene = UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.SmimeKeys.AddAuthorityAsync(pki.AuthorityDer, CancellationToken.None));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenAccountSettingsAsync(helene.Id, AccountSettingsSection.Smime));
        var settings = Assert.IsType<AccountSettingsViewModel>(shell.Overlay).Smime!;
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "SmimePage").IsVisible);
        Assert.False(settings.HasIdentities);

        harness.Files.ToPick.Add(new Shirmail.Desktop.Services.PickedFile("helene.p12", "application/x-pkcs12", pki.Issue(helene.EmailAddress).Pfx));
        UiHarness.Run(() => settings.ChooseIdentityFileCommand.ExecuteAsync(null));
        Assert.True(settings.IsImporting);

        // A wrong password says so, and nothing is imported.
        settings.ImportPassword = "wrong";
        UiHarness.Run(() => settings.CheckIdentityFileCommand.ExecuteAsync(null));
        Assert.Equal("Wrong password for this file.", settings.ErrorText);
        Assert.False(settings.ConfirmImportCommand.CanExecute(null));

        settings.ImportPassword = SmimeTestPki.Password;
        UiHarness.Run(() => settings.CheckIdentityFileCommand.ExecuteAsync(null));
        Assert.Contains(helene.EmailAddress, settings.PreviewText, StringComparison.Ordinal);
        Assert.False(settings.HasPreviewWarning);
        UiHarness.Pump();
        UiHarness.Capture(window, $"smime-settings-preview-{theme.ToString().ToLowerInvariant()}");

        UiHarness.Run(() => settings.ConfirmImportCommand.ExecuteAsync(null));
        Assert.False(settings.IsImporting);
        Assert.Equal(string.Empty, settings.ImportPassword);
        var row = Assert.Single(settings.Identities);
        Assert.True(row.Identity.SignsNewMessages);
        Assert.True(row.Identity.ReceivesEncryptedMessages);

        settings.SignByDefault = true;
        UiHarness.Pump();
        Assert.True(UiHarness.Run(() => harness.SmimeKeys.GetDefaultsAsync(helene.Id, CancellationToken.None)).Sign);
        UiHarness.Capture(window, $"smime-settings-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }
}
