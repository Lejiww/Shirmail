// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>"Message details": full headers, SPF / DKIM / DMARC and the route, from a button on the message.</summary>
public sealed class MessageDetailsUiTests
{
    private const string Subject = "Devis site internet";

    private static readonly (string Name, string Value)[] Forged =
    [
        ("Authentication-Results", "mx.example.org; spf=softfail (domain of x@relay.example does not designate 198.51.100.7 as permitted sender) smtp.mailfrom=relay.example; dkim=fail (bad signature) header.d=example.org header.s=k1; dmarc=fail (p=QUARANTINE) header.from=example.org"),
        ("Received", "from relay.example (relay.example [198.51.100.7]) by mx.example.org with ESMTP id 77; Thu, 13 Nov 2026 09:00:12 +0000"),
        ("Received", "from pc ([192.168.1.20]) by relay.example with ESMTPSA id 12; Thu, 13 Nov 2026 08:59:40 +0000"),
        ("From", "\"sophie.martin@example.org\" <sophie@relay.example>"),
        ("Reply-To", "<pay@elsewhere.example>"),
        ("Subject", Subject),
    ];

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_details_of_a_message_show_its_checks_route_and_full_headers(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        harness.Server.HeaderSections[Subject] = [.. Forged.Select(f => new HeaderField(f.Name, f.Value, $"{f.Name}: {f.Value}"))];
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.Subject == Subject);
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();

        var button = UiHarness.Find<Button>(window, "MessageDetailsButton");
        Assert.True(button.IsEffectivelyVisible);
        button.Command!.Execute(null);
        UiHarness.WaitUntil(() => shell.Overlay is MessageDetailsViewModel { IsLoaded: true }, "details loaded");
        var page = (MessageDetailsViewModel)shell.Overlay!;

        Assert.Equal(OriginVerdict.Failed, page.Report!.Verdict);
        Assert.Equal(harness.Localizer["details.verdict.Failed.title"], page.VerdictTitle);
        Assert.Equal(
            [harness.Localizer["details.check.Dmarc.name"], harness.Localizer["details.check.Spf.name"], harness.Localizer["details.check.Dkim.name"]],
            page.Checks.Select(c => c.Name));
        Assert.Equal(harness.Localizer["details.result.Fail"], page.Checks[0].ResultText);
        Assert.Equal(harness.Localizer["details.result.SoftFail"], page.Checks[1].ResultText);
        Assert.Contains(harness.Localizer["details.warning.DisplayNameHasOtherAddress"], page.Warnings);
        Assert.Contains(harness.Localizer["details.warning.ReplyToOtherDomain"], page.Warnings);
        Assert.Contains(page.Identity, r => r.Value.Contains("198.51.100.7", StringComparison.Ordinal));
        UiHarness.Pump();
        UiHarness.Capture(window, $"message-details-origin-{theme.ToString().ToLowerInvariant()}-{language}");

        page.ShowTabCommand.Execute(MessageDetailsTab.Route);
        Assert.Equal(2, page.Route.Count);
        Assert.Contains("192.168.1.20", page.Route[0].FromText, StringComparison.Ordinal);
        Assert.Contains("198.51.100.7", page.Route[1].FromText, StringComparison.Ordinal);
        Assert.Equal(harness.Localizer["details.hop.plain"], page.Route[1].EncryptionText);
        Assert.True(page.Route[1].HasDelay);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ItemsControl>(window, "DetailsHops").IsEffectivelyVisible);
        UiHarness.Capture(window, $"message-details-route-{theme.ToString().ToLowerInvariant()}-{language}");

        page.ShowTabCommand.Execute(MessageDetailsTab.Headers);
        UiHarness.Pump();
        var text = UiHarness.Find<TextBox>(window, "DetailsHeadersText");
        Assert.True(text.IsEffectivelyVisible);
        Assert.StartsWith("Authentication-Results: mx.example.org;", text.Text, StringComparison.Ordinal);
        Assert.Contains("Reply-To: <pay@elsewhere.example>", text.Text, StringComparison.Ordinal);
        UiHarness.Capture(window, $"message-details-headers-{theme.ToString().ToLowerInvariant()}-{language}");

        // The complete report, in the format the user chooses.
        Assert.True(UiHarness.Find<Button>(window, "DetailsSaveButton").IsEffectivelyVisible);
        UiHarness.Run(() => page.SaveJsonCommand.ExecuteAsync(null));
        Assert.EndsWith(".json", harness.Files.SavedName, StringComparison.Ordinal);
        using (var json = System.Text.Json.JsonDocument.Parse(harness.Files.Saved!.ToArray()))
        {
            Assert.Equal("shirmail.message-details", json.RootElement.GetProperty("format").GetString());
            Assert.Equal("failed", json.RootElement.GetProperty("verdict").GetProperty("result").GetString());
            Assert.Equal(Forged.Length, json.RootElement.GetProperty("headers").GetArrayLength());
        }

        Assert.Equal(harness.Localizer["details.save.done"], page.SaveStatusText);
        UiHarness.Run(() => page.SaveTextCommand.ExecuteAsync(null));
        Assert.EndsWith(".txt", harness.Files.SavedName, StringComparison.Ordinal);
        var report = System.Text.Encoding.UTF8.GetString(harness.Files.Saved!.ToArray()).TrimStart('﻿');
        Assert.StartsWith(harness.Localizer["details.title"], report, StringComparison.Ordinal);
        foreach (var expected in new[]
                 {
                     harness.Localizer["details.verdict.Failed.title"], harness.Localizer["details.warning.ReplyToOtherDomain"],
                     page.Checks[1].ResultText, page.Route[1].FromText, "Reply-To: <pay@elsewhere.example>", "with ESMTPSA id 12",
                     harness.Localizer["details.tab.headers"].ToUpper(harness.Localizer.Culture),
                 })
        {
            Assert.Contains(expected, report, StringComparison.Ordinal);
        }

        Assert.Equal(report.TrimEnd(), page.BuildText().TrimEnd());
        UiHarness.Pump();
        UiHarness.Capture(window, $"message-details-saved-{theme.ToString().ToLowerInvariant()}-{language}");

        page.CloseCommand.Execute(null);
        Assert.Null(shell.Overlay);
        window.Close();
    }

    [AvaloniaFact]
    public void Headers_that_cannot_be_read_say_so_and_can_be_tried_again()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");

        harness.Server.FailWith = ProbeOutcome.Unreachable;
        var opening = shell.ShowMessageDetailsCommand.ExecuteAsync(null);
        UiHarness.Run(() => opening);
        var page = Assert.IsType<MessageDetailsViewModel>(shell.Overlay);
        Assert.True(page.HasError);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Button>(window, "DetailsRetry").IsEffectivelyVisible);

        harness.Server.FailWith = null;
        UiHarness.Run(() => page.RetryCommand.ExecuteAsync(null));
        Assert.True(page.IsLoaded);
        Assert.Contains(harness.Localizer["details.warning.NoAuthenticationResults"], page.Warnings);
        Assert.Equal(OriginVerdict.Unverified, page.Report!.Verdict);
        window.Close();
    }
}
