// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Avalonia.Data.Converters;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// A length of the layout computed in the view from what a view model gives: a share (0 to 1) of a bar, or a depth in
/// a tree. <see cref="Unit"/> is the length of one (the whole bar, one level of indentation); the result is never
/// below <see cref="Minimum"/>, so that an almost empty bar still shows.
/// </summary>
public sealed class LengthConverter : IValueConverter
{
    public double Unit { get; set; }

    public double Minimum { get; set; }

    public double Length(double amount) => Math.Max(Minimum, (double.IsFinite(amount) ? Math.Max(0, amount) : 0) * Unit);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        double amount => Length(amount),
        int amount => Length(amount),
        _ => Minimum,
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
