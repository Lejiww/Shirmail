// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Preferences;

/// <summary>What Shirmail asks the user of a phone to allow, in the order of the settings.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711", Justification = "A permission of a phone, the word its user reads; not a code access permission.")]
public enum DevicePermission
{
    /// <summary>Reading the contacts, to show the names saved there.</summary>
    Contacts,

    /// <summary>Showing notifications.</summary>
    Notifications,

    /// <summary>Checking the mail while the phone sleeps (left out of its battery optimization).</summary>
    Background,

    /// <summary>Waking up at the exact time of the next check.</summary>
    ExactAlarms,

    /// <summary>Handing a new version of Shirmail to the installer of the system.</summary>
    InstallUpdates,
}

public enum DevicePermissionState
{
    Refused,

    Granted,

    /// <summary>Granted by another permission: there is nothing to take back here.</summary>
    Included,
}

/// <summary>
/// The permissions the operating system of a phone keeps. They are read from it each time, never copied: the user also
/// changes them in the settings of the phone. An application can ask for a permission but not take it back by itself:
/// the page of the phone where the user does it is opened.
/// </summary>
public interface IDevicePermissions
{
    /// <summary>The permissions this version of the system knows.</summary>
    IReadOnlyList<DevicePermission> Offered { get; }

    /// <summary>Raised, on any thread, with each permission given or taken back, in Shirmail or outside.</summary>
    event EventHandler<DevicePermission>? Changed;

    DevicePermissionState StateOf(DevicePermission permission);

    /// <summary>
    /// Asks for a permission: the question of the system, or its page when it has no question or asks it no more.
    /// Completes once the question is answered or the page opened; false when the system could show neither.
    /// </summary>
    Task<bool> RequestAsync(DevicePermission permission, CancellationToken cancellationToken);

    /// <summary>Opens the page of the phone where the permission is taken back. False when there is none.</summary>
    bool OpenSettings(DevicePermission permission);
}
