// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Mobile.Views;

/// <summary>
/// The pages over the list. The settings are the largest: they are built once, a piece at a time while nothing
/// moves, then kept, so that opening them only shows what is already laid out.
/// </summary>
public sealed partial class PhoneShellView
{
    /// <summary>Nothing is prepared until the fingers and the pages have been still for this long.</summary>
    private static readonly TimeSpan StillFor = TimeSpan.FromMilliseconds(700);

    /// <summary>Time left to the rest of the application between two pieces.</summary>
    private static readonly TimeSpan BetweenPieces = TimeSpan.FromMilliseconds(60);

    private SettingsView? _settingsPage;
    private bool _preparing;
    private bool _layOutNext;
    private long _movedAt;

    /// <summary>The settings are built, laid out, and their pages too (tests).</summary>
    internal bool AreSettingsPrepared { get; private set; }

    private void NoteMovement() => _movedAt = Stopwatch.GetTimestamp();

    /// <summary>Builds the page of <paramref name="overlay"/>, there at once: only a short question comes with a movement.</summary>
    private Control? BuildPage(object overlay, bool alert)
    {
        if (this.FindDataTemplate(overlay)?.Build(overlay) is not { } page)
        {
            return null;
        }

        page.DataContext = overlay;
        if (!alert)
        {
            Entrance.Skip(page);
        }

        return page;
    }

    /// <summary>The settings page shows <paramref name="settings"/>, whatever was prepared of it.</summary>
    private void FillSettingsPage(SettingsViewModel settings)
    {
        var page = BuildSettingsPage();
        if (!ReferenceEquals(page.DataContext, settings))
        {
            // Other settings: the pages join again one by one, instead of all being filled at once.
            page.HoldPages();
            page.DataContext = settings;
        }

        SettingsHost.Content ??= page;
    }

    private SettingsView BuildSettingsPage() => _settingsPage ??= new SettingsView();

    private void PrepareSettingsSoon()
    {
        AreSettingsPrepared = false;
        if (_preparing || _shell is null || _topLevel is null)
        {
            return;
        }

        _preparing = true;
        UiTasks.Observe(PrepareSettingsAsync());
    }

    /// <summary>One piece at a time, with time in between, so that a finger put down meanwhile is followed without delay.</summary>
    private async Task PrepareSettingsAsync()
    {
        try
        {
            // Interrupted by the start or by a page, it goes on once that is over.
            while (_shell is { IsStarting: false, HasOverlay: false } shell && _topLevel is not null && !AreSettingsPrepared)
            {
                var still = Stopwatch.GetElapsedTime(_movedAt);
                if (still < StillFor)
                {
                    await Task.Delay(StillFor - still);
                    continue;
                }

                AreSettingsPrepared = !await PrepareNextPieceAsync(shell);
                await Task.Delay(BetweenPieces);
            }
        }
        finally
        {
            _preparing = false;
        }
    }

    /// <summary>False when nothing was left to prepare.</summary>
    private async Task<bool> PrepareNextPieceAsync(ShellViewModel shell)
    {
        if (shell.ReadySettings is not { } settings)
        {
            await shell.PrepareSettingsAsync();
            return true;
        }

        if (_settingsPage is null)
        {
            BuildSettingsPage();
            return true;
        }

        if (!ReferenceEquals(_settingsPage.DataContext, settings) || SettingsHost.Content is null)
        {
            FillSettingsPage(settings);
            _layOutNext = true;
            return true;
        }

        if (_layOutNext)
        {
            _layOutNext = false;
            LayOutSettings();
            return true;
        }

        _layOutNext = true;
        if (_settingsPage.PrepareNextPage())
        {
            return true;
        }

        // Every section was laid out in turn: back to the list of them.
        if (settings.OpensOnSection)
        {
            settings.Rewind();
            return true;
        }

        _layOutNext = false;
        return false;
    }

    /// <summary>
    /// Lays the settings out at the size they will have, although their host is hidden: shown, they are drawn as they are.
    /// </summary>
    private void LayOutSettings()
    {
        if (OverlayHost.Child is not { } page || OverlayHost.GetVisualParent() is not { } room)
        {
            return;
        }

        InvalidateTo(page);
        var size = room.Bounds.Size.Deflate(OverlayHost.Margin).Deflate(OverlayHost.BorderThickness).Deflate(OverlayHost.Padding);
        page.Measure(size);
        page.Arrange(new Rect(new Point(OverlayHost.Padding.Left, OverlayHost.Padding.Top), size));
    }

    /// <summary>
    /// Out of sight, a part to measure again waits to be shown without telling what contains it: everything down to it
    /// is measured again. True when something in <paramref name="part"/>, or itself, has to be.
    /// </summary>
    private static bool InvalidateTo(Layoutable part)
    {
        if (!part.IsVisible)
        {
            return false;
        }

        var inside = false;
        foreach (var child in part.GetVisualChildren().OfType<Layoutable>())
        {
            inside |= InvalidateTo(child);
        }

        if (!inside && part.IsMeasureValid && part.IsArrangeValid)
        {
            return false;
        }

        part.InvalidateMeasure();
        return true;
    }
}
