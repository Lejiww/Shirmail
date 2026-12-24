// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// The field of a password. A plain text box draws dots but gives its text as it is to accessibility, that is to every
/// application allowed to read the screen: this one gives dots there too, unless the user shows the password.
/// </summary>
public sealed class PasswordField : TextBox
{
    public const char Dot = '•';

    public PasswordField()
    {
        PasswordChar = Dot;
    }

    protected override Type StyleKeyOverride => typeof(TextBox);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private string? Shown(string? text) => RevealPassword || string.IsNullOrEmpty(text) ? text : new string(Dot, text.Length);

    private sealed class Peer(PasswordField owner) : TextBoxAutomationPeer(owner), IValueProvider
    {
        string? IValueProvider.Value => owner.Shown(owner.Text);

        protected override string GetClassNameCore() => nameof(TextBox);

        protected override void OwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == TextProperty)
            {
                RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, owner.Shown(e.OldValue as string), owner.Shown(e.NewValue as string));
            }
        }
    }
}
