// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Data;
using Avalonia.Markup.Xaml;

namespace Shirmail.Desktop.Localization;

/// <summary>
/// XAML access to translations: <c>Text="{l:Tr nav.inbox}"</c>. Produces a binding on the
/// localizer indexer so the text follows language changes without restarting.
/// </summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key) => Key = key;

    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var localizer = Localizer.Current;
        if (localizer is null)
        {
            return $"[{Key}]";
        }

        return new Binding
        {
            Source = localizer,
            Path = $"[{Key}]",
            Mode = BindingMode.OneWay,
        };
    }
}
