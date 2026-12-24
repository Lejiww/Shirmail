// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.Controls;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A password hidden on screen is hidden from the applications that read the screen as well.</summary>
public sealed class PasswordFieldTests
{
    [AvaloniaFact]
    public void Accessibility_reads_dots_until_the_password_is_shown()
    {
        var field = new PasswordField { Text = "integration-only-password" };
        var peer = ControlAutomationPeer.CreatePeerForElement(field);
        var value = peer.GetProvider<IValueProvider>()!;
        var announced = new List<object?>();
        peer.PropertyChanged += (_, e) => announced.AddRange(e.Property == ValuePatternIdentifiers.ValueProperty ? [e.OldValue, e.NewValue] : []);

        Assert.Equal(new string('•', 25), value.Value);
        field.Text = "integration-only-password2";
        Assert.Equal([new string('•', 25), new string('•', 26)], announced);

        field.RevealPassword = true;
        Assert.Equal("integration-only-password2", value.Value);
        value.SetValue("typed by a password manager");
        Assert.Equal("typed by a password manager", field.Text);
    }

    [Fact]
    public void Every_field_that_hides_its_text_is_a_password_field()
    {
        var source = Path.Combine(Localization.LocalizationTests.RepositoryRoot(), "src");
        var plain = Directory.EnumerateFiles(source, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && File.ReadAllText(f).Contains("PasswordChar", StringComparison.Ordinal))
            .Select(Path.GetFileName);
        Assert.Empty(plain);
    }
}
