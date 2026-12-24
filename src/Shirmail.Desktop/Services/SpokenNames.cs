// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Services;

/// <summary>
/// A button that holds an icon and a text, or several texts, is announced with what it shows: the framework reads a text
/// alone, and gives the type of the panel for anything else. A button that has a name of its own keeps it.
/// </summary>
public static class SpokenNames
{
    private static readonly AttachedProperty<bool> IsFollowedProperty =
        AvaloniaProperty.RegisterAttached<Button, bool>("IsNameFollowed", typeof(SpokenNames));

    private static bool _installed;

    /// <summary>For every button of the application, as it is shown for the first time.</summary>
    public static void Install()
    {
        if (!_installed)
        {
            _installed = true;
            Control.LoadedEvent.AddClassHandler<Button>((button, _) => Follow(button), RoutingStrategies.Direct);
        }
    }

    private static void Follow(Button button)
    {
        // Its content as written: in a part not shown yet, the button is not laid out and presents nothing.
        if ((button.Content as Control ?? button.Presenter?.Child) is not { } content || content is TextBlock
            || button.GetValue(IsFollowedProperty) || button.IsSet(AutomationProperties.NameProperty))
        {
            return;
        }

        var parts = Parts(content).ToList();
        if (!parts.Exists(p => p is TextBlock))
        {
            return;
        }

        button.SetValue(IsFollowedProperty, true);
        foreach (var part in parts)
        {
            // They live and go with the button: nothing to undo.
            part.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty || e.Property == Visual.IsVisibleProperty)
                {
                    Name(button, content);
                }
            };
        }

        Name(button, content);
    }

    private static void Name(Button button, Control content) =>
        button.SetCurrentValue(AutomationProperties.NameProperty, Localizer.Current is { } localizer ? DisplayText.List(localizer, ShownTexts(content)) : string.Join(" ", ShownTexts(content)));

    /// <summary><paramref name="part"/> and what it holds, without the icons.</summary>
    private static IEnumerable<Control> Parts(Control part) =>
        part is IconView ? [] : [part, .. part.GetLogicalChildren().OfType<Control>().SelectMany(Parts)];

    private static IEnumerable<string> ShownTexts(Control part)
    {
        if (!part.IsVisible || part is IconView)
        {
            return [];
        }

        return part is TextBlock text
            ? string.IsNullOrWhiteSpace(text.Text) || text.Classes.Contains("icon") ? [] : [text.Text]
            : part.GetLogicalChildren().OfType<Control>().SelectMany(ShownTexts);
    }
}
