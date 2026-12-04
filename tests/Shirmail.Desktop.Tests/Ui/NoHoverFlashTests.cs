// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Design rule: hover and press colours change instantly, everywhere. A brush fade from a transparent
/// background passes through translucent white and flashes once; there is no brush transition in the app.
/// </summary>
public sealed class NoHoverFlashTests
{
    [Fact]
    public void No_view_or_style_declares_a_brush_transition()
    {
        var root = Path.Combine(Localization.LocalizationTests.RepositoryRoot(), "src", "Shirmail.Desktop");
        var offenders = Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && File.ReadAllText(file).Contains("BrushTransition"))
            .Select(file => Path.GetRelativePath(root, file))
            .ToList();
        Assert.True(offenders.Count == 0, $"Brush transitions make hover flash: {string.Join(", ", offenders)}");
    }

    [AvaloniaFact]
    public void No_control_of_the_main_window_animates_a_brush()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        var animated = window.GetVisualDescendants().OfType<Animatable>()
            .Where(element => element.Transitions?.OfType<BrushTransition>().Any() == true)
            .Select(element => element.GetType().Name + (element is Control { Name: { } name } ? "#" + name : ""))
            .ToList();
        window.Close();
        Assert.True(animated.Count == 0, $"Brush transitions make hover flash: {string.Join(", ", animated)}");
    }
}
