// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace Shirmail.Desktop.Services;

/// <summary>Puts text on the clipboard, once, when the user asks for it. Never reads it.</summary>
public interface ITextClipboard
{
    /// <summary>
    /// Copies <paramref name="text"/>. <paramref name="sensitive"/> asks the system to keep it out of previews and
    /// clipboard history where it can (a one-time code).
    /// </summary>
    Task SetTextAsync(string text, bool sensitive, CancellationToken cancellationToken);
}

/// <summary>The clipboard of the window a control is in; a host replaces it where the system offers more (Android).</summary>
public static class TextClipboards
{
    /// <summary>Set once by the host, before the first view: its own clipboard for a window. Null: Avalonia's.</summary>
    public static Func<TopLevel, ITextClipboard?>? Platform { get; set; }

    /// <summary>The clipboard for <paramref name="visual"/>'s window, or null when it has none.</summary>
    public static ITextClipboard? For(Visual visual)
    {
        if (TopLevel.GetTopLevel(visual) is not { } top)
        {
            return null;
        }

        return Platform?.Invoke(top) ?? (top.Clipboard is { } clipboard ? new AvaloniaTextClipboard(clipboard) : null);
    }

    private sealed class AvaloniaTextClipboard(IClipboard clipboard) : ITextClipboard
    {
        public Task SetTextAsync(string text, bool sensitive, CancellationToken cancellationToken) => clipboard.SetTextAsync(text);
    }
}
