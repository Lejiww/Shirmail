// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Mail;

/// <summary>
/// How much of the network the mail may use, from what the device says of itself. A computer never says anything:
/// Shirmail listens to every server and checks at the interval of the settings.
/// <para>
/// A phone does. Out of sight, Shirmail keeps few connections and reads only the new mail (<see cref="IsSparing"/>).
/// With the screen off on mobile data, it also stops listening (<see cref="Listens"/>): servers write to a connection
/// left open every half minute or so, each time waking up a radio that then stays on for several seconds. The mail is
/// checked at intervals instead, with no connection left open in between, unless the user prefers instant mail
/// (<see cref="ListensOnMobileData"/>).
/// </para>
/// </summary>
public sealed class MailPace
{
    /// <summary>Between two checks, at the least, while nothing listens.</summary>
    public static readonly TimeSpan QuietInterval = TimeSpan.FromMinutes(15);

    private readonly Lock _gate = new();
    private bool _isInSight = true;
    private bool _isScreenOn = true;
    private bool _isOnMobileData;
    private bool _hasNetwork = true;
    private bool _listensOnMobileData;

    // Completed when Shirmail listens again; null while it does.
    private TaskCompletionSource? _listensAgain;

    /// <summary><see cref="IsSparing"/> or <see cref="Listens"/> changed; raised on the thread of whoever said so.</summary>
    public event EventHandler? Changed;

    /// <summary>Shirmail is what the user looks at.</summary>
    public bool IsInSight
    {
        get => Read(ref _isInSight);
        set => Set(ref _isInSight, value);
    }

    public bool IsScreenOn
    {
        get => Read(ref _isScreenOn);
        set => Set(ref _isScreenOn, value);
    }

    /// <summary>The network in use is the one of the phone operator.</summary>
    public bool IsOnMobileData
    {
        get => Read(ref _isOnMobileData);
        set => Set(ref _isOnMobileData, value);
    }

    /// <summary>The device is on a network. Without one, nothing out of sight tries to reach a server: it would only keep a phone awake.</summary>
    public bool HasNetwork
    {
        get => Read(ref _hasNetwork);
        set => Set(ref _hasNetwork, value);
    }

    /// <summary>The user prefers mail announced at once to a spared battery, even with the screen off on mobile data.</summary>
    public bool ListensOnMobileData
    {
        get => Read(ref _listensOnMobileData);
        set => Set(ref _listensOnMobileData, value);
    }

    /// <summary>A check out of sight is worth making. In sight, it always is: the user sees what comes of it.</summary>
    public bool CanCheck
    {
        get
        {
            lock (_gate)
            {
                return _isInSight || _hasNetwork;
            }
        }
    }

    /// <summary>Nobody looks: few connections are kept, and a check reads the new mail only.</summary>
    public bool IsSparing => !IsInSight;

    /// <summary>Servers are listened to, and connections kept from one check to the next.</summary>
    public bool Listens
    {
        get
        {
            lock (_gate)
            {
                return ListensNow;
            }
        }
    }

    private bool ListensNow => _isInSight || (_hasNetwork && (_isScreenOn || !_isOnMobileData || _listensOnMobileData));

    /// <summary>Time between two checks, <paramref name="chosen"/> being the interval of the settings.</summary>
    public TimeSpan CheckInterval(TimeSpan chosen) => Listens || chosen > QuietInterval ? chosen : QuietInterval;

    /// <summary>Completes once Shirmail may listen, at once when it already does.</summary>
    public Task WhenListeningAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return (_listensAgain?.Task ?? Task.CompletedTask).WaitAsync(cancellationToken);
        }
    }

    private bool Read(ref bool field)
    {
        lock (_gate)
        {
            return field;
        }
    }

    private void Set(ref bool field, bool value)
    {
        TaskCompletionSource? listensAgain = null;
        lock (_gate)
        {
            var before = (_isInSight, ListensNow);
            field = value;
            if (before == (_isInSight, ListensNow))
            {
                return;
            }

            if (!ListensNow)
            {
                _listensAgain ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else
            {
                (listensAgain, _listensAgain) = (_listensAgain, null);
            }
        }

        listensAgain?.TrySetResult();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
