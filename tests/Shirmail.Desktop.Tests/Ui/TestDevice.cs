// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Contacts;
using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The contacts of a phone, changed by the test; read only while the permission is given.</summary>
internal sealed class TestDeviceContacts(params DeviceContact[] contacts) : IDeviceContacts
{
    public List<DeviceContact> Contacts { get; } = [.. contacts];

    public bool IsAllowed { get; set; } = true;

    public event EventHandler? Changed;

    public void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    public Task<IReadOnlyList<DeviceContact>> ReadAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DeviceContact>>(IsAllowed ? [.. Contacts] : []);
}

/// <summary>The permissions of a phone, answered by the test.</summary>
internal sealed class TestPermissions : IDevicePermissions
{
    private readonly Dictionary<DevicePermission, DevicePermissionState> _states = [];

    /// <summary>The answer of the user to a question; null: Shirmail is left for a page, and nothing is answered yet.</summary>
    public DevicePermissionState? Answer { get; set; }

    /// <summary>The phone can show its questions and its pages.</summary>
    public bool Opens { get; set; } = true;

    public List<DevicePermission> Asked { get; } = [];

    public List<DevicePermission> Opened { get; } = [];

    public IReadOnlyList<DevicePermission> Offered { get; init; } = Enum.GetValues<DevicePermission>();

    public event EventHandler<DevicePermission>? Changed;

    public DevicePermissionState this[DevicePermission permission]
    {
        get => _states.GetValueOrDefault(permission);
        set
        {
            _states[permission] = value;
            Changed?.Invoke(this, permission);
        }
    }

    public DevicePermissionState StateOf(DevicePermission permission) => this[permission];

    public Task<bool> RequestAsync(DevicePermission permission, CancellationToken cancellationToken)
    {
        Asked.Add(permission);
        if (Answer is { } answer)
        {
            this[permission] = answer;
        }

        return Task.FromResult(Opens);
    }

    public bool OpenSettings(DevicePermission permission)
    {
        Opened.Add(permission);
        return Opens;
    }
}
