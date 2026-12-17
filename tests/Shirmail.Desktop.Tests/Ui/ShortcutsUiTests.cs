// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.Shortcuts;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Settings → Keyboard shortcuts, and the shortcuts changed there at work in the windows.</summary>
public sealed class ShortcutsUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window, ListBox List) Open(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = new UiHarness(language, theme) { UndoWindow = TimeSpan.FromMinutes(5) };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var list = UiHarness.Find<ListBox>(window, "MessageList");
        list.Selection.Select(0);
        UiHarness.Pump();
        Assert.True(list.ContainerFromIndex(0)!.Focus());
        UiHarness.Pump();
        return (harness, shell, window, list);
    }

    private static ShortcutSettingsViewModel OpenShortcutSettings(ShellViewModel shell)
    {
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Shortcuts));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        Assert.True(settings.IsShortcuts);
        return settings.Shortcuts!;
    }

    private static void CloseSettings(ShellViewModel shell)
    {
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Run(() => settings.PendingSave);
        settings.CloseCommand.Execute(null);
        UiHarness.Pump();
    }

    private static ShortcutRow Row(ShortcutSettingsViewModel page, string action) => page.Rows.Single(r => r.Action.Id == action);

    [AvaloniaFact]
    public void Archive_moved_from_E_to_X_works_at_once_shows_everywhere_and_survives_a_restart()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var page = OpenShortcutSettings(shell);
        var archive = Row(page, "list.archive");

        // Recorded by pressing it: E is replaced by X.
        page.RemoveGestureCommand.Execute(Assert.Single(archive.Gestures));
        page.StartCaptureCommand.Execute(archive);
        Assert.True(page.IsCapturing);
        page.CaptureText("x");
        Assert.False(page.IsCapturing);
        Assert.Equal(["X"], archive.Gestures.Select(g => g.Text));
        Assert.Equal("Changed", archive.StateText);
        CloseSettings(shell);

        // Kept in the preferences as the difference only, and saved.
        var kept = Assert.Single(harness.Session.Current.Shortcuts);
        Assert.Equal(new ShortcutOverride("list.archive", ["x"]) with { Gestures = kept.Gestures }, kept);
        Assert.Equal(["x"], kept.Gestures);
        Assert.Equal(["x"], Assert.Single(harness.Store.Saved!.Shortcuts).Gestures);

        // The palette and the menu say X.
        shell.OpenCommandBarCommand.Execute(null);
        var bar = Assert.IsType<CommandBarViewModel>(shell.Overlay);
        Assert.Equal("X", bar.Items.Single(i => i.Command == mailbox.ArchiveCommand).Shortcut);
        shell.CloseOverlayCommand.Execute(null);
        Assert.Equal(new KeyGesture(Key.X), shell.Shortcuts.Menu["list.archive"]);

        // E does nothing now; X archives (this test account has no Archive folder, which archiving says).
        Assert.True(list.ContainerFromIndex(0)!.Focus());
        mailbox.SelectedMessage = mailbox.Messages[0];
        var status = shell.StatusMessage;
        window.KeyTextInput("e");
        UiHarness.Pump();
        Assert.Equal(status, shell.StatusMessage);
        window.KeyTextInput("x");
        UiHarness.WaitUntil(() => shell.StatusMessage == "This account has no Archive folder.", "archive asked with X");

        // After a restart, from the saved preferences.
        var restarted = new ShortcutService(new PreferencesSession(harness.Store.Saved!), harness.Localizer);
        Assert.Equal("X", restarted.Display("list.archive"));
        window.Close();
    }

    [AvaloniaFact]
    public void A_shortcut_removed_stays_removed_and_the_action_is_still_in_the_palette()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var page = OpenShortcutSettings(shell);
        var star = Row(page, "list.toggleStar");
        page.RemoveGestureCommand.Execute(Assert.Single(star.Gestures));
        Assert.Equal("No shortcut", star.StateText);
        CloseSettings(shell);
        Assert.Equal([], Assert.Single(harness.Store.Saved!.Shortcuts, s => s.Action == "list.toggleStar").Gestures);

        Assert.True(list.ContainerFromIndex(0)!.Focus());
        var message = shell.Mailbox!.Messages[0];
        var flagged = message.IsFlagged;
        window.KeyTextInput("s");
        UiHarness.Pump();
        Assert.Equal(flagged, message.IsFlagged);

        shell.OpenCommandBarCommand.Execute(null);
        var bar = Assert.IsType<CommandBarViewModel>(shell.Overlay);
        Assert.Equal(string.Empty, bar.Items.Single(i => i.Command == shell.Mailbox.ToggleStarCommand).Shortcut);
        shell.CloseOverlayCommand.Execute(null);

        // Reset: the action gets S back.
        page = OpenShortcutSettings(shell);
        page.ResetActionCommand.Execute(Row(page, "list.toggleStar"));
        Assert.Equal(["S"], Row(page, "list.toggleStar").Gestures.Select(g => g.Text));
        CloseSettings(shell);
        Assert.Empty(harness.Session.Current.Shortcuts);
        window.Close();
    }

    [AvaloniaFact]
    public void A_gesture_used_elsewhere_names_the_other_action_and_is_only_taken_when_asked()
    {
        var (harness, shell, window, _) = Open();
        using var __ = harness;
        var page = OpenShortcutSettings(shell);
        var archive = Row(page, "list.archive");

        page.StartCaptureCommand.Execute(archive);
        page.CaptureText("j");
        Assert.True(page.HasConflict);
        Assert.Contains("Next message", page.ConflictText, StringComparison.Ordinal);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-shortcuts-conflict");

        // Cancel: nothing changed.
        page.CancelCaptureCommand.Execute(null);
        Assert.Equal(["E"], archive.Gestures.Select(g => g.Text));
        Assert.Equal(["J"], Row(page, "mail.next").Gestures.Select(g => g.Text));

        // Reassign: J archives, "Next message" loses it, said by its state.
        page.StartCaptureCommand.Execute(archive);
        page.CaptureText("j");
        page.ReassignCommand.Execute(null);
        Assert.Equal(["E", "J"], archive.Gestures.Select(g => g.Text));
        Assert.Equal("No shortcut", Row(page, "mail.next").StateText);
        Assert.Null(shell.Shortcuts.Map.Find(ShortcutGesture.ForCharacter("j"), s => s == ShortcutScope.Mail));

        // Reset all, after a question in the page.
        page.AskResetAllCommand.Execute(null);
        Assert.True(page.IsConfirmingReset);
        page.ResetAllCommand.Execute(null);
        Assert.Equal(["J"], Row(page, "mail.next").Gestures.Select(g => g.Text));
        Assert.Equal(["E"], archive.Gestures.Select(g => g.Text));
        CloseSettings(shell);
        window.Close();
    }

    [AvaloniaFact]
    public void Keys_the_system_or_the_fields_keep_are_refused_and_escape_cancels()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var page = OpenShortcutSettings(shell);
        var archive = Row(page, "list.archive");
        page.StartCaptureCommand.Execute(archive);

        page.CaptureKey(Key.LeftCtrl, KeyModifiers.Control);
        Assert.Contains("alone", page.CaptureError, StringComparison.Ordinal);
        page.CaptureKey(Key.C, KeyModifiers.Control);
        Assert.Contains("kept by the system", page.CaptureError, StringComparison.Ordinal);
        page.CaptureKey(Key.F4, KeyModifiers.Alt);
        Assert.Contains("kept by the system", page.CaptureError, StringComparison.Ordinal);
        Assert.True(page.IsCapturing);

        // While recording, the shortcuts do nothing: Delete in the list deletes nothing.
        var first = shell.Mailbox!.Messages[0];
        Assert.True(list.ContainerFromIndex(0)!.Focus());
        Assert.False(shell.Shortcuts.TryRun(ShortcutGesture.ForKey(Key.Delete, KeyModifiers.None), shell, _ => true, repeated: false));
        UiHarness.Pump();
        Assert.Contains(first, shell.Mailbox.Messages);

        page.CaptureKey(Key.Escape, KeyModifiers.None);
        Assert.False(page.IsCapturing);
        Assert.Equal(["E"], archive.Gestures.Select(g => g.Text));
        CloseSettings(shell);
        window.Close();
    }

    [AvaloniaFact]
    public void Single_key_shortcuts_can_be_turned_off_and_keys_with_ctrl_keep_working()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var page = OpenShortcutSettings(shell);
        page.CharacterShortcuts = false;
        CloseSettings(shell);
        Assert.False(harness.Store.Saved!.CharacterShortcuts);

        mailbox.SelectedMessage = mailbox.Messages[0];
        Assert.True(list.ContainerFromIndex(0)!.Focus());
        window.KeyTextInput("j");
        UiHarness.Pump();
        Assert.Same(mailbox.Messages[0], mailbox.SelectedMessage);
        window.KeyTextInput("?");
        UiHarness.Pump();
        Assert.Null(shell.Overlay);

        // Ctrl+U still marks read or unread, once per press.
        var message = mailbox.Messages[0];
        var unread = message.IsUnread;
        window.KeyPressQwerty(PhysicalKey.U, RawInputModifiers.Control);
        UiHarness.WaitUntil(() => message.IsUnread != unread, "read state toggled");
        UiHarness.Pump();
        Assert.NotEqual(unread, message.IsUnread);

        // The palette names what still works: no single key.
        shell.OpenCommandBarCommand.Execute(null);
        var bar = Assert.IsType<CommandBarViewModel>(shell.Overlay);
        Assert.Equal("Ctrl+N", bar.Items.Single(i => i.Command == shell.NewMessageCommand).Shortcut);
        Assert.Contains("Ctrl+K, F1", bar.Hint, StringComparison.Ordinal);
        Assert.DoesNotContain("?", bar.Hint.Split("with", 2)[1], StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void A_message_window_has_its_own_shortcuts_and_shares_a_gesture_with_the_main_window()
    {
        var (harness, shell, window, _) = Open();
        using var __ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        shell.OpenMessageWindowCommand.Execute(mailbox.Messages[0]);
        var messageWindow = Assert.Single(shell.MessageWindows);
        Assert.Same(shell.Shortcuts, messageWindow.Shortcuts);

        // Ctrl+R answers in both windows: they never meet, so it is no conflict.
        Assert.Empty(shell.Shortcuts.Map.ConflictsWith(ShortcutRegistry.Find("message.reply")!, ShortcutGesture.ForKey(Key.R, KeyModifiers.Control)));

        // Changed for the message window only: Ctrl+Alt+R there, the main window keeps Ctrl+R.
        var page = OpenShortcutSettings(shell);
        var reply = Row(page, "message.reply");
        page.RemoveGestureCommand.Execute(Assert.Single(reply.Gestures));
        page.StartCaptureCommand.Execute(reply);
        page.CaptureKey(Key.R, KeyModifiers.Control | KeyModifiers.Alt);
        CloseSettings(shell);
        Assert.Equal("Ctrl+R, R", shell.Shortcuts.Display("mail.reply"));
        Assert.Equal("Ctrl+Alt+R", shell.Shortcuts.Display("message.reply"));

        var before = shell.ComposeWindows.Count;
        Assert.True(shell.Shortcuts.TryRun(ShortcutGesture.ForKey(Key.R, KeyModifiers.Control | KeyModifiers.Alt), messageWindow, s => s == ShortcutScope.MessageWindow, repeated: false));
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == before + 1, "reply written from the message window");
        Assert.False(shell.Shortcuts.TryRun(ShortcutGesture.ForKey(Key.R, KeyModifiers.Control), messageWindow, s => s == ShortcutScope.MessageWindow, repeated: false));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_page_lists_every_action_finds_them_by_name_or_key_and_is_captured(AppTheme theme, string language)
    {
        var (harness, shell, window, _) = Open(theme, language);
        using var __ = harness;
        var page = OpenShortcutSettings(shell);
        Assert.Equal(ShortcutRegistry.Actions.Count, page.Rows.Count);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(UiHarness.SettingsWindowOr(window), "ShortcutsPage").IsEffectivelyVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-shortcuts-{theme.ToString().ToLowerInvariant()}-{language}");

        page.Search = "ctrl+" + harness.Localizer["keys.Shift"];
        Assert.Equal(["mail.replyAll", "mail.forward", "message.replyAll", "message.forward"], page.Rows.Where(r => r.IsVisible).Select(r => r.Action.Id));
        page.Search = string.Empty;
        page.SelectedCategory = page.Categories.Single(c => c.Category == ShortcutCategory.Writing);
        Assert.Equal(["compose.send", "compose.saveDraft"], page.Rows.Where(r => r.IsVisible).Select(r => r.Action.Id));
        CloseSettings(shell);
        window.Close();
    }
}
