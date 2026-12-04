// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Preferences;

/// <summary>
/// Shirmail runs once per user: launching it again asks the running one to show its window.
/// </summary>
public interface IAppActivation
{
    /// <summary>
    /// Sets what happens when Shirmail is launched again. <paramref name="handler"/> is called on a background
    /// thread; a launch that came before it was set is delivered at once.
    /// </summary>
    void OnRequested(Action handler);
}
