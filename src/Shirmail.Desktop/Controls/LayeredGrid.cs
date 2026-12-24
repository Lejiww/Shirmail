// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// A grid whose children lie over each other. While one that <see cref="CoversProperty">covers</see> the others is shown,
/// what is under it is left out of accessibility, as it is out of reach of a finger or a pointer: a screen reader would
/// otherwise go on through a page that nobody sees.
/// </summary>
public sealed class LayeredGrid : Grid
{
    /// <summary>The child hides, or blocks, everything before it.</summary>
    public static readonly AttachedProperty<bool> CoversProperty = AvaloniaProperty.RegisterAttached<LayeredGrid, Control, bool>("Covers");

    public static bool GetCovers(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(CoversProperty);
    }

    public static void SetCovers(Control control, bool value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(CoversProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Grid);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    // A child shown or hidden makes the peer read its children again.
    private sealed class Peer(LayeredGrid owner) : NoneAutomationPeer(owner)
    {
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore()
        {
            var children = base.GetChildrenCore();
            return owner.Children.LastOrDefault(c => c.IsVisible && GetCovers(c)) is { } top
                ? children?.SkipWhile(p => p != CreatePeerForElement(top)).ToList()
                : children;
        }
    }
}
