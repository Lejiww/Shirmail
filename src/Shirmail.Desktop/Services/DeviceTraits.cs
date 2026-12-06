// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Services;

/// <summary>
/// What kind of device the shared presentation runs on, set once by the host before the first view: a phone has
/// no windows, no notification area and no mouse.
/// </summary>
public static class DeviceTraits
{
    public static bool IsPhone { get; set; }
}
