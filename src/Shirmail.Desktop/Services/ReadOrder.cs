// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Services;

/// <summary>
/// Orders reads of the same thing that overlap: a read that started before the one on screen is out of date (an unread
/// count from before the message was read), and is left out however late it ends. For the interface's thread only.
/// </summary>
internal sealed class ReadOrder
{
    private int _started;
    private int _shown;

    /// <summary>A read starts; the number it gets is given back to <see cref="Shows"/> once it has ended.</summary>
    public int Start() => ++_started;

    /// <summary>Whether what this read found is to be shown: false when a later read already is.</summary>
    public bool Shows(int read)
    {
        if (read < _shown)
        {
            return false;
        }

        _shown = read;
        return true;
    }
}
