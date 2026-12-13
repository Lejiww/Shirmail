// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A selectable choice whose label is a translation key, refreshed on language change.</summary>
public abstract class LocalizedOption : ObservableObject, IDisposable
{
    /// <summary>The icon shown with the choice, when it is shown as a tile.</summary>
    public Icons.IconKind Icon { get; init; }

    /// <summary>The layout drawn on the choice, when it is a mail layout.</summary>
    public Application.Preferences.MailLayout Sketch { get; init; }

    /// <summary>Translation key of a sentence under the label (none: no sentence).</summary>
    public string? DescriptionKey { get; init; }

    public string Description => DescriptionKey is null ? string.Empty : _localizer[DescriptionKey];

    private readonly Localizer _localizer;
    private readonly Func<Localizer, string>? _format;

    protected LocalizedOption(string labelKey, Localizer localizer, Func<Localizer, string>? format = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        LabelKey = labelKey;
        _localizer = localizer;
        _format = format;
        _localizer.PropertyChanged += OnLocalizerChanged;
    }

    public string LabelKey { get; }

    /// <summary>The translation of <see cref="LabelKey"/>, or a label built from it (a count, a size).</summary>
    public string Label => _format?.Invoke(_localizer) ?? _localizer[LabelKey];

    public override string ToString() => Label;

    public void Dispose()
    {
        _localizer.PropertyChanged -= OnLocalizerChanged;
        GC.SuppressFinalize(this);
    }

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Description));
    }
}

/// <summary>A <see cref="LocalizedOption"/> carrying a typed value.</summary>
public sealed class OptionItem<T>(T value, string labelKey, Localizer localizer, Func<Localizer, string>? format = null) : LocalizedOption(labelKey, localizer, format)
{
    public T Value { get; } = value;
}
