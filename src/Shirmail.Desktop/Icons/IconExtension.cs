// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Shirmail.Desktop.Icons;

/// <summary>XAML access to <see cref="IconFactory"/>: <c>Content="{ui:Icon Inbox}"</c>.</summary>
public sealed class IconExtension : MarkupExtension
{
    public IconExtension()
    {
    }

    public IconExtension(IconKind kind) => Kind = kind;

    public IconKind Kind { get; set; }

    /// <summary>Explicit size in pixels; 0 keeps the size defined by the theme. Prefer <see cref="SizeKey"/>.</summary>
    public double Size { get; set; }

    /// <summary>
    /// A size token (<c>Size.Icon.Small</c>…): the icon follows the user's text size, as the text next to it does.
    /// Takes precedence over <see cref="Size"/>.
    /// </summary>
    public string? SizeKey { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (string.IsNullOrEmpty(SizeKey))
        {
            return IconFactory.Create(Kind, Size > 0 ? Size : null);
        }

        var icon = IconFactory.Create(Kind);
        icon.Bind(TextBlock.FontSizeProperty, icon.GetResourceObservable(SizeKey));
        return icon;
    }
}
