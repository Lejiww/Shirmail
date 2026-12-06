// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Views;

/// <summary>
/// A view with steps of its own on a narrow screen (the welcome's two pages, the settings' list then section):
/// Back first returns to the previous step, and only then closes the view.
/// </summary>
public interface IStepBack
{
    /// <summary>Goes one step back; false when the view is already at its first step.</summary>
    bool GoBack();
}
