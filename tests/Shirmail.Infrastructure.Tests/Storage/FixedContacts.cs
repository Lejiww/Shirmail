// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Contacts;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Contacts of a device that never change.</summary>
internal sealed class FixedContacts(params DeviceContact[] contacts) : IDeviceContacts
{
    public bool IsAllowed => true;

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    public Task<IReadOnlyList<DeviceContact>> ReadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DeviceContact>>(contacts);
}
