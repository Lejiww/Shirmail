// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Shirmail.Desktop.Services;

/// <summary>Theme brushes handed to the web pages (reader, editor) as CSS colours.</summary>
internal static class WebColors
{
    /// <summary>The colour of the solid brush <paramref name="key"/> in <paramref name="theme"/>, as <c>rgba(r,g,b,a)</c>.</summary>
    public static string? Find(Control scope, string key, ThemeVariant? theme) =>
        scope.TryFindResource(key, theme, out var value) && value is ISolidColorBrush { Color: var color } ? ToCss(color) : null;

    public static string ToCss(Color color) =>
        string.Create(CultureInfo.InvariantCulture, $"rgba({color.R},{color.G},{color.B},{color.A / 255.0:0.###})");
}
