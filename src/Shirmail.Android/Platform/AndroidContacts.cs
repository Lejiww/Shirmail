// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
using Android.Content.PM;
using Android.Database;
using Android.Provider;
using Shirmail.Application.Contacts;

namespace Shirmail.Android.Platform;

/// <summary>
/// The contacts of the phone, read as Android lets an application read them: the addresses and the name of each
/// contact, nothing else. Without the permission, nothing is read nor listened to.
/// </summary>
internal sealed class AndroidContacts(Context context) : IDeviceContacts
{
    private readonly Lock _gate = new();
    private Observer? _observer;

    public event EventHandler? Changed;

    public bool IsAllowed => context.CheckSelfPermission(global::Android.Manifest.Permission.ReadContacts) == Permission.Granted;

    /// <summary>The user allowed Shirmail to read the contacts, or took it back.</summary>
    public void OnPermissionChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public Task<IReadOnlyList<DeviceContact>> ReadAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (!IsAllowed || context.ContentResolver is not { } resolver)
        {
            return (IReadOnlyList<DeviceContact>)[];
        }

        Listen(resolver);
        var found = new List<DeviceContact>();
        string[] columns = [ContactsContract.CommonDataKinds.Email.Address, ContactsContract.Contacts.InterfaceConsts.DisplayName];
        using var signal = new global::Android.OS.CancellationSignal();
        using var stop = cancellationToken.Register(signal.Cancel);
        try
        {
            using var rows = resolver.Query(ContactsContract.CommonDataKinds.Email.ContentUri!, columns, null, null, ContactsContract.CommonDataKinds.Email.InterfaceConsts.ContactId, signal);
            while (rows?.MoveToNext() == true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (rows.GetString(0) is { Length: > 0 } address && rows.GetString(1) is { Length: > 0 } name)
                {
                    found.Add(new DeviceContact(address, name));
                }
            }
        }
        catch (global::Android.OS.OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new System.OperationCanceledException(cancellationToken);
        }

        return found;
    }, cancellationToken);

    /// <summary>From the first reading on: a contact added, renamed or removed on the phone is heard.</summary>
    private void Listen(ContentResolver resolver)
    {
        lock (_gate)
        {
            if (_observer is null)
            {
                var observer = new Observer(() =>
                {
                    if (IsAllowed)
                    {
                        Changed?.Invoke(this, EventArgs.Empty);
                    }
                });
                resolver.RegisterContentObserver(ContactsContract.AuthorityUri!, true, observer);
                _observer = observer;
            }
        }
    }

    private sealed class Observer(Action changed) : ContentObserver(null)
    {
        public override void OnChange(bool selfChange) => changed();
    }
}
