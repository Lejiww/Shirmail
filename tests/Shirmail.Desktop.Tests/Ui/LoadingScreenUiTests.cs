// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The loading screen at launch, the launch at sign-in in the settings, and a window that starts hidden.</summary>
public sealed class LoadingScreenUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_loading_screen_covers_the_window_then_leaves(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        shell.IsStarting = true;
        var window = harness.ShowMainWindow(shell);
        var screen = UiHarness.Find<LoadingView>(window, "LoadingScreen");

        Assert.True(screen.IsVisible);
        Assert.Equal(window.Bounds.Size, screen.Bounds.Size);
        Assert.Equal(harness.Localizer["startup.loading"], UiHarness.Find<TextBlock>(screen, "LoadingText").Text);
        UiHarness.Settle(1200); // the arrival of the logo and of the texts
        var frame = UiHarness.Capture(window, $"loading-{theme.ToString().ToLowerInvariant()}-{language}");
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Nav.Background"), UiHarness.PixelAt(frame, 40, (int)window.Height - 40));

        // Nothing under it answers: no shortcut opens an editor.
        window.KeyPress(Key.N, RawInputModifiers.Control, PhysicalKey.N, null);
        UiHarness.Pump();
        Assert.Empty(shell.ComposeWindows);
        Assert.Null(shell.Overlay);

        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.IsStarting = false;
        Assert.False(screen.IsHitTestVisible);
        UiHarness.WaitUntil(() => !screen.IsVisible, "the loading screen to leave");

        window.KeyPress(Key.N, RawInputModifiers.Control, PhysicalKey.N, null);
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 1 || shell.Overlay is not null, "the shortcut to answer again");
        window.Close();
    }

    /// <summary>
    /// At launch, the mail stored on this computer is shown at once: the loading screen leaves without waiting
    /// for the servers, which may be slow or many (the unified inbox reads every account).
    /// </summary>
    [AvaloniaFact]
    public void The_local_copy_is_shown_before_the_servers_answer()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var first = harness.CreateShell();
        UiHarness.Run(() => first.InitializeAsync(CancellationToken.None));
        var cached = first.Mailbox!.Messages.Count;
        Assert.True(cached > 0);
        first.Dispose();

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Server.HeldFolders["INBOX"] = held;
        var shell = harness.CreateShell();
        var initializing = shell.InitializeAsync(CancellationToken.None);
        UiHarness.WaitUntil(() => shell.ShownFromCache.IsCompleted, "the local copy shown");
        Assert.False(initializing.IsCompleted, "the server is still being read");
        Assert.Equal(cached, shell.Mailbox!.Messages.Count);

        held.SetResult();
        UiHarness.Run(() => initializing);
        shell.Dispose();
    }

    [AvaloniaFact]
    public void Without_a_launch_in_progress_the_screen_takes_no_place()
    {
        using var harness = new UiHarness();
        var window = harness.ShowMainWindow();
        Assert.False(UiHarness.Find<LoadingView>(window, "LoadingScreen").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_window_never_shown_closes_for_real_when_quitting()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        shell.TrayAvailable = true;
        var window = new MainWindow { DataContext = shell };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        shell.QuitRequested += (_, _) => window.Close();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        // Launched again: the window shows for the first time.
        shell.ShowWindowCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(window.IsVisible);
        window.Close();
        UiHarness.Pump();
        Assert.False(window.IsVisible);
        Assert.False(closed);

        shell.QuitCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void Quitting_closes_a_window_that_was_never_shown()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        shell.TrayAvailable = true;
        var window = new MainWindow { DataContext = shell };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        shell.QuitRequested += (_, _) => window.Close();

        shell.QuitCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void The_launch_at_sign_in_shows_what_the_system_holds_and_changes_it()
    {
        using var harness = new UiHarness();
        var startup = new FakeStartup { IsEnabled = true };
        using var settings = harness.CreateSettings();
        Assert.False(settings.CanStartWithSystem);

        settings.Startup = startup;
        Assert.True(settings.CanStartWithSystem);
        Assert.True(settings.StartsWithSystem);
        Assert.Empty(startup.Asked); // reading it changes nothing

        settings.StartsWithSystem = false;
        Assert.Equal([false], startup.Asked);
        Assert.False(startup.IsEnabled);

        // Refused by the system: the switch goes back to what is registered.
        startup.Refuses = true;
        settings.StartsWithSystem = true;
        UiHarness.Pump();
        Assert.False(settings.StartsWithSystem);
        Assert.False(startup.IsEnabled);

        settings.Startup = new FakeStartup { IsSupported = false, IsEnabled = true };
        Assert.False(settings.CanStartWithSystem);
        Assert.False(settings.StartsWithSystem);
    }

    [AvaloniaFact]
    public void The_general_settings_offer_the_launch_at_sign_in_only_where_it_exists()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        var row = UiHarness.Find<StackPanel>(window, "StartWithSystemRow");
        Assert.False(row.IsVisible);

        var startup = new FakeStartup();
        settings.Startup = startup;
        UiHarness.Pump();
        Assert.True(row.IsVisible);
        var box = UiHarness.Find<ToggleSwitch>(window, "StartWithSystemBox");
        Assert.False(box.IsChecked);
        box.IsChecked = true;
        UiHarness.Pump();
        Assert.True(startup.IsEnabled);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-general-start-with-system");

        settings.SearchText = harness.Localizer["settings.startWithSystem.title"];
        Assert.Equal([SettingsSection.General], settings.Sections.Where(s => s.IsMatch).Select(s => s.Section));
        window.Close();
    }

    private sealed class FakeStartup : IStartupRegistration
    {
        public bool IsSupported { get; init; } = true;

        public bool IsEnabled { get; set; }

        public bool Refuses { get; set; }

        public List<bool> Asked { get; } = [];

        public bool TrySetEnabled(bool enabled)
        {
            Asked.Add(enabled);
            if (Refuses)
            {
                return false;
            }

            IsEnabled = enabled;
            return true;
        }
    }
}
