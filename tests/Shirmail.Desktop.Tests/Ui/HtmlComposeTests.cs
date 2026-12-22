// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using MimeKit;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Formatted (HTML) composition. The web view itself cannot run headless: these tests drive the view
/// model as the editor page would, check the message protocol, and check the shipped editor page.
/// </summary>
public sealed class HtmlComposeTests
{
    private static readonly HtmlEditorSupport Formatted = new(true, "editor.html", "profile");

    private static (UiHarness Harness, ComposeViewModel Compose) OpenFormatted()
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var account = UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single();
        var compose = new ComposeViewModel(account, harness.Composer.CreateNew(account), ComposeKind.New, harness.Composer, harness.Send, harness.Files, new NoFeedback(), harness.Localizer, Formatted);
        return (harness, compose);
    }

    [AvaloniaFact]
    public void Formatted_message_is_sent_as_html_and_text_after_reading_the_editor()
    {
        var (harness, compose) = OpenFormatted();
        using var _ = harness;
        Assert.True(compose.IsFormatted);
        var flushed = 0;
        compose.FlushEditor = () =>
        {
            flushed++;
            compose.OnEditorChanged("<p>Hello <strong>Ada</strong></p>", "Hello Ada");
            return Task.CompletedTask;
        };
        compose.To = "ada@example.org";
        compose.Subject = "Formatted";

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));

        Assert.Equal(1, flushed);
        var sent = MimeMessage.Load(new MemoryStream(Assert.Single(harness.Smtp.Sent).Mime));
        Assert.Contains("<strong>Ada</strong>", sent.HtmlBody, StringComparison.Ordinal);
        Assert.Equal("Hello Ada", sent.TextBody!.Trim());
    }

    [AvaloniaFact]
    public void Plain_text_drafts_open_as_paragraphs_and_the_editor_can_fall_back_to_text()
    {
        var harness = new UiHarness();
        using var _ = harness;
        UiHarness.Run(harness.AddAccountAsync);
        var account = UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single();
        var draft = harness.Composer.CreateNew(account) with { Body = "Line <1>\nLine 2\n\nSecond paragraph" };
        var compose = new ComposeViewModel(account, draft, ComposeKind.Draft, harness.Composer, harness.Send, harness.Files, new NoFeedback(), harness.Localizer, Formatted);

        Assert.Equal("<p>Line &lt;1&gt;<br>Line 2</p><p>Second paragraph</p>", compose.HtmlBody);

        compose.OnEditorUnavailable();
        Assert.False(compose.IsFormatted);
        Assert.Null(compose.CurrentDraft.HtmlBody);
        Assert.Equal("Line <1>\nLine 2\n\nSecond paragraph", compose.CurrentDraft.Body);
        Assert.Equal(harness.Localizer["editor.unavailable"], compose.StatusText);
    }

    [AvaloniaFact]
    public void Inserted_images_are_limited_to_small_raster_files()
    {
        var (harness, compose) = OpenFormatted();
        using var _ = harness;
        var inserted = new List<string>();
        compose.ImagePicked += (_, uri) => inserted.Add(uri);
        harness.Files.ToPick.Add(new PickedFile("logo.png", "image/png", [1, 2, 3]));
        harness.Files.ToPick.Add(new PickedFile("vector.svg", "image/svg+xml", [1]));
        harness.Files.ToPick.Add(new PickedFile("huge.jpg", "image/jpeg", new byte[(int)ComposeViewModel.MaxInlineImageBytes + 1]));

        UiHarness.Run(() => compose.InsertImageCommand.ExecuteAsync(null));

        Assert.Equal(["data:image/png;base64,AQID"], inserted);
        Assert.Equal(harness.Localizer["editor.image.rejected"], compose.StatusText);
    }

    [AvaloniaFact]
    public void Plain_text_mode_is_used_when_no_editor_is_available()
    {
        var harness = new UiHarness();
        using var _ = harness;
        UiHarness.Run(harness.AddAccountAsync);
        var account = UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single();
        var compose = new ComposeViewModel(account, harness.Composer.CreateNew(account) with { HtmlBody = "<p>x</p>" }, ComposeKind.Draft, harness.Composer, harness.Send, harness.Files, new NoFeedback(), harness.Localizer, HtmlEditorSupport.Unavailable);

        Assert.False(compose.IsFormatted);
        Assert.Null(compose.CurrentDraft.HtmlBody);
        compose.OnEditorChanged("<p>ignored</p>", "ignored");
        Assert.NotEqual("ignored", compose.Body);
    }

    [Theory]
    [InlineData("""{"type":"changed","html":"<p>a</p>","text":"a"}""", "changed", "<p>a</p>", "a")]
    [InlineData("""{"type":"shortcut","name":"send"}""", "shortcut", null, null)]
    [InlineData("""{"type":"changed","html":42}""", "changed", null, null)]
    public void Editor_messages_are_read_defensively(string json, string type, string? html, string? text)
    {
        var message = EditorMessage.Parse(json);
        Assert.Equal((type, html, text), (message.Type, message.Html, message.Text));
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("""{"html":"<p>no type</p>"}""")]
    [InlineData("not json")]
    public void Malformed_editor_messages_are_rejected(string json)
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => EditorMessage.Parse(json));
    }

    [Fact]
    public void Script_results_of_the_editor_are_unwrapped()
    {
        var content = EditorMessage.ParseScriptResult("\"{\\\"html\\\":\\\"<p>x</p>\\\",\\\"text\\\":\\\"x\\\",\\\"empty\\\":false}\"");
        Assert.Equal(("<p>x</p>", "x"), (content!.Html, content.Text));
        Assert.Null(EditorMessage.ParseScriptResult("null"));
        Assert.Null(EditorMessage.ParseScriptResult("\"oops\""));
    }

    [Fact]
    public void Shipped_editor_page_is_locked_down_and_its_bundle_and_licenses_are_present()
    {
        var folder = Path.Combine(Localization.LocalizationTests.RepositoryRoot(), "src", "Shirmail.Desktop", "editor");
        var page = File.ReadAllText(Path.Combine(folder, "editor.html"));
        Assert.Contains("default-src 'none'", page, StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", page, StringComparison.Ordinal);
        Assert.Contains("img-src data:", page, StringComparison.Ordinal);
        Assert.Contains("connect-src 'none'", page, StringComparison.Ordinal);

        var bundle = File.ReadAllText(Path.Combine(folder, "editor.js"));
        Assert.StartsWith("/* Shirmail editor - AGPL-3.0-or-later.", bundle, StringComparison.Ordinal);
        Assert.True(bundle.Length > 100_000);

        var licenses = File.ReadAllText(Path.Combine(folder, "THIRD-PARTY-LICENSES.txt"));
        Assert.Contains("@tiptap/core", licenses, StringComparison.Ordinal);
        Assert.Contains("prosemirror-model", licenses, StringComparison.Ordinal);
        Assert.DoesNotContain("(license text not shipped by the package)", licenses, StringComparison.Ordinal);
    }

    internal sealed class NoFeedback : IShellFeedback
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel, bool destructive) => Task.FromResult(true);

        public void Notify(string message)
        {
        }

        public void ReportSent(string recipients, string subject, bool delivered)
        {
        }

        public void OpenCompose(Application.Compose.Draft draft, ComposeKind kind)
        {
        }

        public object? OfferUndo(string text, Action undo) => null;

        public void WithdrawUndo(object? offer)
        {
        }

        public void SendAfterDelay(Application.Compose.OutboxItem item, Application.Compose.Draft draft, ComposeKind kind, TimeSpan delay)
        {
        }

        public void RequestSync()
        {
        }

        public void RequestPrefetch(Domain.Accounts.AccountId accountId, Domain.Mail.FolderId folderId)
        {
        }

        public bool CanCreateFolder => false;

        public Task<Domain.Mail.MailFolder?> CreateFolderAsync(Domain.Accounts.AccountId accountId) => Task.FromResult<Domain.Mail.MailFolder?>(null);
    }
}
