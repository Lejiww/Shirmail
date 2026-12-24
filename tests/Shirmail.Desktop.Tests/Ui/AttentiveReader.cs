// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// A screen reader as Android runs one: it follows every part it has met, and asks for everything about it again the very
/// moment it changes, in the middle of what is being changed.
/// </summary>
internal sealed class AttentiveReader
{
    private readonly HashSet<AutomationPeer> _known = [];
    private readonly AutomationPeer _root;

    public AttentiveReader(TopLevel window)
    {
        _root = ControlAutomationPeer.CreatePeerForElement(window);
        Follow(_root);
    }

    public int Questions { get; private set; }

    /// <summary>Goes through all that is shown, as when the page is read from top to bottom.</summary>
    public void ReadAll() => Read(_root);

    private void Read(AutomationPeer peer)
    {
        Ask(peer);
        foreach (var child in peer.GetChildren())
        {
            Read(child);
        }
    }

    private void Follow(AutomationPeer peer)
    {
        if (!_known.Add(peer))
        {
            return;
        }

        EventHandler changed = (_, _) => Ask(peer);
        EventHandler<AutomationPropertyChangedEventArgs> told = (_, e) =>
        {
            if (e.Property == AutomationElementIdentifiers.NameProperty || e.Property == AutomationElementIdentifiers.HelpTextProperty
                || e.Property == AutomationElementIdentifiers.BoundingRectangleProperty || e.Property == AutomationElementIdentifiers.ClassNameProperty)
            {
                Ask(peer);
            }
        };
        peer.ChildrenChanged += changed;
        peer.PropertyChanged += told;
        if (!ReferenceEquals(peer, _root) && peer is ControlAutomationPeer { Owner: var owner })
        {
            EventHandler<VisualTreeAttachmentEventArgs>? gone = null;
            gone = (_, _) =>
            {
                owner.DetachedFromVisualTree -= gone;
                peer.ChildrenChanged -= changed;
                peer.PropertyChanged -= told;
                _known.Remove(peer);
            };
            owner.DetachedFromVisualTree += gone;
        }
    }

    private void Ask(AutomationPeer peer)
    {
        Questions++;
        foreach (var child in peer.GetChildren())
        {
            Follow(child);
        }

        if (peer.GetLabeledBy() is { } label)
        {
            Follow(label);
        }

        _ = peer.GetClassName();
        _ = peer.GetAutomationId();
        _ = peer.IsEnabled();
        _ = peer.IsControlElement() && !peer.IsOffscreen() && peer.IsKeyboardFocusable();
        _ = peer.HasKeyboardFocus();
        _ = peer.GetBoundingRectangle();
        _ = peer.GetProvider<IExpandCollapseProvider>()?.ExpandCollapseState;
        _ = peer.GetProvider<IRangeValueProvider>()?.Value;
        _ = peer.GetProvider<IScrollProvider>()?.VerticallyScrollable;
        _ = peer.GetProvider<ISelectionItemProvider>()?.IsSelected;
        _ = peer.GetProvider<IToggleProvider>()?.ToggleState;
        _ = peer.GetProvider<IValueProvider>()?.Value;
        _ = peer.GetName();
        _ = peer.GetHelpText();
    }
}
