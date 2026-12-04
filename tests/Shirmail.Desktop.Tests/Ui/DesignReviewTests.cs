// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Renders the key screens in one pass (headless, no visible window) at common window sizes, for
/// side-by-side review against the reference design: artifacts/screenshots/review-*.png.
/// </summary>
public sealed class DesignReviewTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Key_screens_are_rendered_for_review(AppTheme theme)
    {
        var suffix = theme.ToString().ToLowerInvariant();
        foreach (var (width, height) in new[] { (1572, 1001), (1366, 768), (1920, 1080) })
        {
            using var harness = new UiHarness(theme: theme);
            UiHarness.Run(harness.AddAccountAsync);
            var shell = harness.CreateShell();
            var window = harness.ShowMainWindow(shell, width, height);
            UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
            shell.OnWidthChanged(width);
            var mailbox = shell.Mailbox!;
            mailbox.SelectedMessage = mailbox.Messages[0];
            UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
            UiHarness.Capture(window, $"review-mailbox-{suffix}-{width}");

            if (width == 1572)
            {
                if (!shell.IsNavigationCollapsed)
                {
                    shell.ToggleNavigationCommand.Execute(null);
                }

                UiHarness.Pump();
                UiHarness.Capture(window, $"review-collapsed-{suffix}");
                shell.ToggleNavigationCommand.Execute(null);

                shell.NewMessageCommand.Execute(null);
                UiHarness.Pump();
                UiHarness.Capture(Assert.Single(window.ChildWindows), $"review-compose-{suffix}");
                UiHarness.Run(() => shell.ComposeWindows[0].Compose.CloseCommand.ExecuteAsync(null));

                shell.OpenMessageWindowCommand.Execute(mailbox.Messages[0]);
                UiHarness.WaitUntil(() => shell.MessageWindows.Count == 1 && shell.MessageWindows[0].Reading.IsLoaded, "message window loaded");
                UiHarness.Capture(Assert.Single(window.ChildWindows), $"review-message-window-{suffix}");
                shell.MessageWindows[0].CloseCommand.Execute(null);
                UiHarness.Pump();

                UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
                UiHarness.Pump();
                UiHarness.Capture(window, $"review-settings-{suffix}");
                shell.CloseOverlayCommand.Execute(null);

                shell.OpenAddAccountCommand.Execute(null);
                UiHarness.Pump();
                UiHarness.Capture(window, $"review-add-account-{suffix}");
                Assert.IsType<AddAccountViewModel>(shell.Overlay).ToggleSettingsCommand.Execute(null);
                UiHarness.Pump();
                UiHarness.Capture(window, $"review-add-account-manual-{suffix}");
                shell.CloseOverlayCommand.Execute(null);
                UiHarness.Pump();
            }

            window.Close();
        }

        using var narrowHarness = new UiHarness(theme: theme);
        UiHarness.Run(narrowHarness.AddAccountAsync);
        var narrowShell = narrowHarness.CreateShell();
        var narrow = narrowHarness.ShowMainWindow(narrowShell, 820, 720);
        UiHarness.Run(() => narrowShell.InitializeAsync(CancellationToken.None));
        narrowShell.OnWidthChanged(820);
        UiHarness.Pump();
        UiHarness.Capture(narrow, $"review-narrow-list-{suffix}");
        narrowShell.Mailbox!.SelectedMessage = narrowShell.Mailbox.Messages[0];
        UiHarness.WaitUntil(() => narrowShell.Mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Capture(narrow, $"review-narrow-reading-{suffix}");
        narrow.Close();
    }
}
