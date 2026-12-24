// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Compose;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Ready-made replies: the Templates page (create, check, duplicate, move, delete) and the editor (insert, save as).</summary>
public sealed class TemplatesUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window) Open(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    internal static MessageTemplate New(string name, string body, string subject = "") => new(new TemplateId(0), name, subject, body, 0, default);

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Templates_page_explains_itself_then_creates_and_checks_templates(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";
        UiHarness.Run(() => shell.OpenTemplatesCommand.ExecuteAsync(null));
        var page = Assert.IsType<TemplatesViewModel>(shell.Overlay);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "TemplatesEmpty").IsVisible);
        UiHarness.Capture(window, $"templates-empty-{suffix}");

        page.NewCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Grid>(window, "TemplateEditor").IsEffectivelyVisible);
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.False(page.SaveCommand.CanExecute(null), "nothing typed yet: nothing to save");

        page.EditName = "Thanks";
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["templates.problem.BodyMissing"], page.ErrorText);
        Assert.False(page.CanChooseAnother, "the list waits while a change is unsaved");

        page.EditSubject = "Your order";
        page.EditBody = "Thank you for your order.\n\nIt leaves tomorrow.";
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Equal(string.Empty, page.ErrorText);
        Assert.Equal(["Thanks"], page.Items.Select(i => i.Name));
        Assert.True(page.CanChooseAnother);

        page.NewCommand.Execute(null);
        page.EditName = "Directions";
        page.EditBody = "Take the second street on the left.";
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.Equal(["Thanks", "Directions"], page.Items.Select(i => i.Name));
        UiHarness.Capture(window, $"templates-page-{suffix}");

        page.NewCommand.Execute(null);
        page.EditName = "thanks";
        page.EditBody = "Other";
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["templates.problem.NameTaken"], page.ErrorText);
        UiHarness.Capture(window, $"templates-error-{suffix}");
        page.RevertCommand.Execute(null);
        Assert.False(page.IsNew);
        Assert.Equal(2, page.Items.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Templates_are_written_formatted_like_messages()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var support = new HtmlEditorSupport(true, "file:///editor/editor.html", Path.GetTempPath());
        var page = new TemplatesViewModel(harness.Templates, shell, harness.Localizer, support);
        var shown = new List<string>();
        page.ContentReplaced += (_, html) => shown.Add(html);
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        Assert.True(page.IsFormatted);

        page.NewCommand.Execute(null);
        page.OnEditorChanged("<p></p>", string.Empty); // the editor shows the empty template: not a change
        Assert.False(page.HasChanges);

        page.EditName = "Bold hello";
        page.OnEditorChanged("<p>Hello <strong>you</strong></p>", "Hello you");
        Assert.True(page.HasChanges);
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        var saved = Assert.Single(UiHarness.Run(() => harness.Templates.ListAsync(CancellationToken.None)));
        Assert.Equal("<p>Hello <strong>you</strong></p>", saved.HtmlBody);
        Assert.Equal("Hello you", saved.Body);

        // Chosen again: the editor is given the formatted text, and its echo is not a change.
        page.SelectedItem = null;
        page.SelectedItem = page.Items[0];
        Assert.Equal("<p>Hello <strong>you</strong></p>", shown[^1]);
        page.OnEditorChanged("<p>Hello <strong>you</strong></p>", "Hello you");
        Assert.False(page.HasChanges);

        // Files dropped on a template are not kept, and that is said.
        page.AddFiles([new PickedFile("a.pdf", "application/pdf", [1])]);
        Assert.Equal(harness.Localizer["templates.noFiles"], page.ErrorText);
    }

    [AvaloniaFact]
    public void Templates_are_searched_duplicated_moved_and_deleted_after_confirmation()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => harness.Templates.SaveAsync(New("Thanks", "Thank you!"), CancellationToken.None));
        UiHarness.Run(() => harness.Templates.SaveAsync(New("Directions", "Second street on the left."), CancellationToken.None));
        UiHarness.Run(() => shell.OpenTemplatesCommand.ExecuteAsync(null));
        var page = Assert.IsType<TemplatesViewModel>(shell.Overlay);

        var directions = page.Items.Single(i => i.Name == "Directions");
        page.SearchText = "street";
        Assert.Equal(["Directions"], page.Items.Select(i => i.Name));
        Assert.Same(directions, page.Items[0]);
        Assert.False(page.CanMove, "no moving inside a search");
        page.SearchText = "nothing like this";
        Assert.True(page.HasNoMatch);
        page.SearchText = string.Empty;

        page.SelectedItem = page.Items[1];
        UiHarness.Run(() => page.MoveUpCommand.ExecuteAsync(null));
        Assert.Equal(["Directions", "Thanks"], page.Items.Select(i => i.Name));
        Assert.Equal("Directions", page.SelectedItem!.Name);

        UiHarness.Run(() => page.DuplicateCommand.ExecuteAsync(null));
        Assert.Equal(["Directions", "Thanks", "Directions (copy)"], page.Items.Select(i => i.Name));
        Assert.Equal("Directions (copy)", page.SelectedItem!.Name);

        var deleting = page.DeleteCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "delete confirmation");
        Assert.True(((ConfirmViewModel)shell.Overlay!).IsDestructive);
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => deleting);
        Assert.Same(page, shell.Overlay);
        Assert.Equal(["Directions", "Thanks"], page.Items.Select(i => i.Name));
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_with_unsaved_changes_asks_first()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenTemplatesCommand.ExecuteAsync(null));
        var page = Assert.IsType<TemplatesViewModel>(shell.Overlay);
        page.NewCommand.Execute(null);
        page.EditName = "Draft template";

        var closing = page.CloseCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "unsaved changes confirmation");
        ((ConfirmViewModel)shell.Overlay!).CancelCommand.Execute(null);
        UiHarness.Run(() => closing);
        Assert.Same(page, shell.Overlay);
        Assert.Equal("Draft template", page.EditName);
        window.Close();
    }

    [AvaloniaFact]
    public void A_template_goes_into_the_message_at_the_caret_and_fills_an_empty_subject()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => harness.Templates.SaveAsync(New("Thanks", "Thank you for your order.", "Your order"), CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        var editor = Assert.Single(window.ChildWindows);
        compose.Body = "Hello Ada,\n\n";
        var body = UiHarness.Find<TextBox>(editor, "BodyBox");
        body.CaretIndex = compose.Body.Length;

        UiHarness.Find<Button>(editor, "TemplatesButton").Flyout!.ShowAt(UiHarness.Find<Button>(editor, "TemplatesButton"));
        UiHarness.WaitUntil(() => compose.TemplateChoices.Count == 1, "templates listed");
        UiHarness.Capture(editor, "compose-templates-picker");

        compose.InsertTemplateCommand.Execute(compose.TemplateChoices[0]);
        UiHarness.Pump();
        Assert.Equal("Hello Ada,\n\nThank you for your order.", compose.Body);
        Assert.Equal("Your order", compose.Subject);

        compose.Subject = "Kept";
        compose.InsertTemplateCommand.Execute(compose.TemplateChoices[0]);
        Assert.Equal("Kept", compose.Subject);
        window.Close();
    }

    [AvaloniaFact]
    public void The_message_being_written_becomes_a_template_reviewed_before_saving()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(shell.ComposeWindows);
        var compose = composeWindow.Compose;
        compose.Subject = "Opening hours";
        compose.Body = "We are open from 9 to 18.\n\n-- \nHélène";

        UiHarness.Run(() => compose.SaveAsTemplateCommand.ExecuteAsync(null));
        var page = Assert.IsType<TemplatesViewModel>(composeWindow.Dialog);
        Assert.True(page.IsNew);
        // The message's web editor would paint over the page: it hides while the page is open.
        var messageEditor = UiHarness.Find<HtmlEditorView>(Assert.Single(window.ChildWindows), "FormattedEditor");
        Assert.True(messageEditor.IsSuspended);
        Assert.Equal("Opening hours", page.EditName);
        Assert.Equal("We are open from 9 to 18.", page.EditBody);
        UiHarness.Pump();
        UiHarness.Capture(Assert.Single(window.ChildWindows), "compose-save-as-template");

        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        var saved = Assert.Single(UiHarness.Run(() => harness.Templates.ListAsync(CancellationToken.None)));
        Assert.Equal("Opening hours", saved.Name);
        UiHarness.WaitUntil(() => compose.TemplateChoices.Count == 1, "editor list refreshed");

        UiHarness.Run(() => page.CloseCommand.ExecuteAsync(null));
        Assert.Null(composeWindow.Dialog);
        Assert.False(messageEditor.IsSuspended);
        window.Close();
    }
}
