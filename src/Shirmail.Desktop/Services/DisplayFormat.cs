// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.Services;

/// <summary>Presentation formatting of dates, sizes and colours, following the UI language.</summary>
public static class DisplayFormat
{
    public const int AvatarPaletteSize = 6;
    public const int CategoryPaletteSize = 5;

    private static readonly string[] CategoryKeys =
        ["Brush.Category.Blue", "Brush.Category.Green", "Brush.Category.Orange", "Brush.Category.Purple", "Brush.Category.Grey"];

    /// <summary>Message list time: time today, "Yesterday", day + month this year, short date otherwise.</summary>
    public static string ListTime(DateTimeOffset date, DateTimeOffset now, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var culture = localizer.Culture;
        var local = date.ToLocalTime();
        var today = now.ToLocalTime().Date;
        if (local.Date == today)
        {
            return local.ToString("t", culture);
        }

        if (local.Date == today.AddDays(-1))
        {
            return localizer["date.yesterday"];
        }

        return local.Year == today.Year
            ? local.ToString(DayMonthPattern(culture), culture)
            : local.ToString("d", culture);
    }

    /// <summary>Full date shown in the reading pane.</summary>
    public static string FullDate(DateTimeOffset date, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return date.ToLocalTime().ToString("f", localizer.Culture);
    }

    public static string FileSize(long bytes, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var culture = localizer.Culture;
        return bytes switch
        {
            < 1024 => localizer.Format("size.bytes", ("value", bytes)),
            < 1024 * 1024 => localizer.Format("size.kilobytes", ("value", Math.Max(1, (int)Math.Round(bytes / 1024.0)))),
            < 1024L * 1024 * 1024 => localizer.Format("size.megabytes", ("value", Math.Round(bytes / (1024.0 * 1024.0), 1).ToString("0.#", culture))),
            _ => localizer.Format("size.gigabytes", ("value", Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1).ToString("0.#", culture))),
        };
    }

    /// <summary>Stable palette index for an address, so a sender keeps the same avatar colour.</summary>
    public static int PaletteIndex(string? seed, int size)
    {
        if (string.IsNullOrEmpty(seed))
        {
            return 0;
        }

        var hash = 17u;
        foreach (var c in seed.ToUpperInvariant())
        {
            hash = unchecked((hash * 31) + c);
        }

        return (int)(hash % (uint)size);
    }

    public static string AvatarBrushKey(string? address) => $"Brush.Avatar.{PaletteIndex(address, AvatarPaletteSize)}";

    /// <summary>Colour of an account: the one chosen by the user, otherwise one from its address.</summary>
    public static string AccountBrushKey(Domain.Accounts.Account? account) =>
        account?.ColorIndex is { } index && index >= 0 && index < AvatarPaletteSize ? $"Brush.Avatar.{index}" : AvatarBrushKey(account?.EmailAddress);

    /// <summary>Folder colours cycle through the category palette (blue, green, orange, purple, grey).</summary>
    public static string CategoryBrushKey(int position) => CategoryKeys[Math.Abs(position) % CategoryPaletteSize];

    /// <summary>First letter or digit of a display name, upper-cased with the UI culture.</summary>
    public static string Initial(string? label, CultureInfo culture)
    {
        var first = label?.FirstOrDefault(char.IsLetterOrDigit) ?? '?';
        return first == default ? "?" : char.ToUpper(first, culture).ToString();
    }

    private static string DayMonthPattern(CultureInfo culture)
    {
        // "MMMM d" / "d MMMM" from the culture, shortened to the abbreviated month.
        var pattern = culture.DateTimeFormat.MonthDayPattern;
        return pattern.Replace("MMMM", "MMM", StringComparison.Ordinal);
    }
}
