// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Layout;

namespace Shirmail.Desktop.Views;

/// <summary>
/// Sizes a dialog's card to the window: as large as its design allows, smaller in a small window, never past it.
/// One rule for the large dialogs (subscriptions, clean-up, message details, account settings, templates).
/// </summary>
internal static class DialogFit
{
    /// <summary>Room kept around a card inside the window's overlay.</summary>
    public const double WindowMargin = 32;

    /// <summary>The length a card takes: <paramref name="max"/>, or the space left after <paramref name="margin"/>, at least <paramref name="min"/>.</summary>
    public static double Length(double available, double max, double margin = WindowMargin, double min = 0) =>
        double.IsInfinity(available) ? max : Math.Max(min, Math.Min(max, available - margin));

    /// <summary>On a phone every dialog is a full-screen page: cards are not sized, they fill the screen.</summary>
    public static bool FillsScreen { get; set; }

    /// <summary>Sets <paramref name="property"/> only when it changes (a measure pass must not invalidate itself).</summary>
    public static void Set(Layoutable target, StyledProperty<double> property, double value)
    {
        if (FillsScreen)
        {
            value = property == Layoutable.MaxWidthProperty || property == Layoutable.MaxHeightProperty ? double.PositiveInfinity : double.NaN;
        }

        if (!target.GetValue(property).Equals(value))
        {
            target.SetValue(property, value);
        }
    }
}
