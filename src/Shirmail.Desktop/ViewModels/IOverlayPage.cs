// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A page or a question shown over the main window. Escape (or the shell) asks it to close: it closes the way its
/// own Close or Cancel button does (a question is answered with its safe choice, a page with unsaved changes asks
/// first), and raises its usual event.
/// </summary>
public interface IOverlayPage
{
    void RequestClose();
}

/// <summary>A question over the main window, waiting for its answer.</summary>
internal interface IOverlayQuestion : IOverlayPage
{
    /// <summary>The question has been answered (or cancelled).</summary>
    bool IsAnswered { get; }
}
