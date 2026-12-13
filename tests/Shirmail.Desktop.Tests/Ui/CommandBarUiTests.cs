// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The command bar and the single-key shortcuts of the mail.</summary>
public sealed class CommandBarUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Find<ListBox>(window, "MessageList").Focus();
        UiHarness.Pump();
        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void J_and_K_walk_the_list_and_letters_typed_in_a_field_stay_text()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Pump();

        window.KeyTextInput("j");
        UiHarness.Pump();
        Assert.Same(mailbox.Messages[1], mailbox.SelectedMessage);
        window.KeyTextInput("J");
        UiHarness.Pump();
        Assert.Same(mailbox.Messages[2], mailbox.SelectedMessage);
        window.KeyTextInput("k");
        UiHarness.Pump();
        Assert.Same(mailbox.Messages[1], mailbox.SelectedMessage);

        // In the search field, the same letters are text.
        window.KeyTextInput("/");
        UiHarness.Pump();
        var search = Assert.IsType<TextBox>(window.FocusManager!.GetFocusedElement());
        window.KeyTextInput("j");
        window.KeyTextInput("?");
        UiHarness.Pump();
        Assert.Equal("j?", search.Text);
        Assert.Same(mailbox.Messages[1], mailbox.SelectedMessage);
        Assert.Null(shell.Overlay);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("r")]
    [InlineData("c")]
    public void R_replies_and_C_writes_a_new_message(string key)
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Find<ListBox>(window, "MessageList").Focus();

        var before = shell.ComposeWindows.Count;
        window.KeyTextInput(key);
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == before + 1, "message being written");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_command_bar_lists_what_can_be_done_with_its_keys_and_runs_the_line_chosen(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Find<ListBox>(window, "MessageList").Focus();
        UiHarness.Pump();

        window.KeyTextInput("?");
        UiHarness.Pump();
        var bar = Assert.IsType<CommandBarViewModel>(shell.Overlay);
        Assert.Contains(bar.Items, i => i.Shortcut == "J");
        Assert.Contains(bar.Items, i => i.Shortcut == "Ctrl+," && i.Title == harness.Localizer["settings.title"]);
        Assert.Contains(bar.Items, i => i.Title == harness.Localizer["sender.unsubscribe"]);
        Assert.IsType<TextBox>(window.FocusManager!.GetFocusedElement());
        UiHarness.Capture(window, $"command-bar-{theme.ToString().ToLowerInvariant()}-{language}");

        // Typing narrows the list, capitals and accents ignored; nothing found is said.
        bar.Query = "zzzz";
        UiHarness.Pump();
        Assert.True(bar.IsEmpty);
        Assert.True(UiHarness.Find<TextBlock>(window, "CommandEmpty").IsVisible);
        bar.Query = harness.Localizer["settings.title"].ToUpperInvariant().Replace('È', 'E');
        UiHarness.Pump();
        Assert.Equal(harness.Localizer["settings.title"], bar.SelectedItem!.Title);

        // The arrows stay in the list; Enter runs the line and the bar is gone.
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        Assert.Same(bar.Items[0], bar.SelectedItem);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        UiHarness.WaitUntil(() => shell.OpenedSettings is SettingsViewModel, "settings opened");
        window.Close();
    }

    [AvaloniaFact]
    public void The_command_bar_goes_to_a_folder_and_closes_with_escape()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;

        shell.OpenCommandBarCommand.Execute(null);
        UiHarness.Pump();
        var bar = Assert.IsType<CommandBarViewModel>(shell.Overlay);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        UiHarness.Pump();
        Assert.Null(shell.Overlay);

        shell.OpenCommandBarCommand.Execute(null);
        bar = Assert.IsType<CommandBarViewModel>(shell.Overlay);
        var trash = mailbox.SystemFolders.Single(f => f.Folder.Role == Domain.Mail.SpecialFolder.Trash);
        bar.Query = trash.FullName;
        var line = Assert.Single(bar.Items, i => ReferenceEquals(i.Parameter, trash));
        bar.RunCommand.Execute(line);
        UiHarness.Pump();
        Assert.Null(shell.Overlay);
        Assert.Same(trash, mailbox.SelectedFolder);

        // While a page is open, the letters are not shortcuts.
        UiHarness.Run(() => shell.OpenRulesPageCommand.ExecuteAsync(null));
        Assert.False(shell.TryRunShortcut("j"));
        Assert.False(shell.TryRunShortcut("?"));
        window.Close();
    }
}
