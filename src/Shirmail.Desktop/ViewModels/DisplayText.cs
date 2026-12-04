// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// Pieces of visible text put together with the separators of the language (no separator written in code):
/// lists and accessible names (", "), details on one line (" · "), folder paths (" › ").
/// Empty pieces are left out.
/// </summary>
public static class DisplayText
{
    public const string ListSeparatorKey = "text.separator.list";
    public const string DotSeparatorKey = "text.separator.dot";
    public const string PathSeparatorKey = "text.separator.path";
    public const string EllipsisKey = "text.ellipsis";
    public const string SentenceSeparatorKey = "text.separator.sentence";

    /// <summary>A list, or the parts of an accessible name: "Pierre, Meeting, Yesterday".</summary>
    public static string List(Localizer localizer, IEnumerable<string?> parts) => Join(localizer, ListSeparatorKey, parts);

    public static string List(Localizer localizer, params string?[] parts) => Join(localizer, ListSeparatorKey, parts);

    /// <summary>Details on one line: "10:00 · Room 2".</summary>
    public static string Dotted(Localizer localizer, IEnumerable<string?> parts) => Join(localizer, DotSeparatorKey, parts);

    public static string Dotted(Localizer localizer, params string?[] parts) => Join(localizer, DotSeparatorKey, parts);

    /// <summary>Sentences one after the other: "2 lists left. 30 messages moved to the Trash."</summary>
    public static string Sentences(Localizer localizer, IEnumerable<string?> parts) => Join(localizer, SentenceSeparatorKey, parts);

    /// <summary>A folder path: "Projects › 2026".</summary>
    public static string Path(Localizer localizer, IEnumerable<string?> parts) => Join(localizer, PathSeparatorKey, parts);

    /// <summary>A text cut at <paramref name="length"/> characters, followed by the ellipsis of the language.</summary>
    public static string Shorten(Localizer localizer, string text, int length)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= length ? text : text[..length].TrimEnd() + localizer[EllipsisKey];
    }

    private static string Join(Localizer localizer, string separatorKey, IEnumerable<string?> parts)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(parts);
        return string.Join(localizer[separatorKey], parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }
}
