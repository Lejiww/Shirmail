// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Platform;

namespace Shirmail.Desktop.Services;

/// <summary>
/// The font of the application (Inter) for the pages of the web view (editor, reader), so that a message is
/// written and read in the same letters as the rest of Shirmail. Where the pages are copied to a private
/// folder (a phone), the font files are written beside them, in <c>fonts/</c>; elsewhere the pages fall back
/// to the system's font. The pages may load these files and nothing else from that folder.
/// </summary>
public static class WebFonts
{
    /// <summary>The weights the pages use.</summary>
    public static IReadOnlyList<string> Files { get; } = ["Inter-Regular.ttf", "Inter-Medium.ttf", "Inter-SemiBold.ttf", "Inter-Bold.ttf"];

    private const string Folder = "fonts";
    private const string Source = "avares://Avalonia.Fonts.Inter/Assets/";

    /// <summary>
    /// Writes the font files into <c>fonts/</c> of <paramref name="bundle"/> (those already there are kept); false when
    /// they could not be: the pages then use the system's font.
    /// </summary>
    public static bool WriteTo(string bundle)
    {
        ArgumentException.ThrowIfNullOrEmpty(bundle);
        try
        {
            Write(bundle);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FileNotFoundException)
        {
            return false;
        }
    }

    private static void Write(string bundle)
    {
        var folder = Path.Combine(bundle, Folder);
        Directory.CreateDirectory(folder);
        foreach (var name in Files)
        {
            var path = Path.Combine(folder, name);
            if (File.Exists(path))
            {
                continue;
            }

            using var input = AssetLoader.Open(new Uri(Source + name));
            var temporary = path + ".part";
            using (var output = File.Create(temporary))
            {
                input.CopyTo(output);
            }

            File.Move(temporary, path, overwrite: true);
        }
    }

    /// <summary>A font file of <c>fonts/</c>, beside the folder of the page in <paramref name="pageDirectory"/>.</summary>
    public static bool IsFont(Uri? uri, string? pageDirectory)
    {
        if (uri is not { IsFile: true } || string.IsNullOrEmpty(pageDirectory) || Path.GetDirectoryName(pageDirectory) is not { } bundle)
        {
            return false;
        }

        return string.Equals(Path.GetDirectoryName(uri.LocalPath), Path.Combine(bundle, Folder), StringComparison.OrdinalIgnoreCase)
            && Files.Contains(Path.GetFileName(uri.LocalPath), StringComparer.OrdinalIgnoreCase);
    }
}
