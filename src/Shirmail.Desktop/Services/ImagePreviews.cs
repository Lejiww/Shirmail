// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Services;

/// <summary>
/// The images the application shows itself, with its own tools: still images whose header gives their size. An
/// animated GIF, an SVG or an AVIF stays with the web view, which plays or draws them.
/// </summary>
public static class ImagePreviews
{
    /// <summary>Larger files open in the web view: a whole file is held in memory while it is decoded.</summary>
    public const long MaxBytes = 40L * 1024 * 1024;

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

    public static bool IsViewable(string? fileName) => Extensions.Contains(Path.GetExtension(fileName ?? string.Empty));
}
