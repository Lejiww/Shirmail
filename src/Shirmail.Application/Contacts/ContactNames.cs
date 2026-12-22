// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Frozen;
using System.Text;
using Microsoft.Extensions.Logging;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Contacts;

/// <summary>An address saved in the contacts of the device, and the name it is saved under.</summary>
public sealed record DeviceContact(string Email, string Name);

/// <summary>The contacts of the device (a phone), which its user allows Shirmail to read or not.</summary>
public interface IDeviceContacts
{
    /// <summary>The contacts may be read now.</summary>
    bool IsAllowed { get; }

    /// <summary>Raised, on any thread, when a contact changes on the device, or when reading them is allowed or refused.</summary>
    event EventHandler? Changed;

    /// <summary>The addresses of every contact with their names; nothing while <see cref="IsAllowed"/> is false.</summary>
    Task<IReadOnlyList<DeviceContact>> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The names the user saved in the contacts of the device, by address, to show them in place of the names the senders
/// give themselves. Kept in memory only, never written, logged nor sent: a message leaves without them. They follow the
/// device (a contact renamed, the permission given or taken back) and are dropped as soon as they are not wanted.
/// </summary>
public sealed partial class ContactNames : IDisposable
{
    /// <summary>Addresses kept at most.</summary>
    public const int MaxContacts = 20_000;

    public const int MaxNameLength = 200;

    /// <summary>The device announces a change of its contacts many times in a row (a synchronization): they are read once it is over.</summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(1);

    private static readonly FrozenDictionary<string, string> None = FrozenDictionary<string, string>.Empty;

    private readonly IDeviceContacts _device;
    private readonly TimeProvider _time;
    private readonly ILogger<ContactNames> _logger;
    private readonly Lock _gate = new();
    private volatile FrozenDictionary<string, string> _names = None;
    private CancellationTokenSource? _reading;
    private Task _loaded = Task.CompletedTask;
    private bool _wanted;
    private bool _disposed;

    public ContactNames(IDeviceContacts device, ILogger<ContactNames> logger, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        _device = device;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _device.Changed += OnDeviceChanged;
    }

    /// <summary>Raised, on any thread, when a name shown may be another one.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// The user wants these names (a preference). Turned off, they are forgotten at once and the contacts are not read
    /// any more; turned on, they are read at once if the device allows it.
    /// </summary>
    public bool IsWanted
    {
        get => _wanted;
        set
        {
            if (_wanted != value)
            {
                _wanted = value;
                Reload(TimeSpan.Zero);
            }
        }
    }

    /// <summary>Wanted by the user and allowed by the device.</summary>
    public bool IsActive => _wanted && _device.IsAllowed;

    /// <summary>The contacts read, by address.</summary>
    public IReadOnlyDictionary<string, string> All => _names;

    /// <summary>Completes when the contacts being read, if any, are there (a notification prepared as Shirmail starts).</summary>
    public Task WhenLoadedAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return _loaded.WaitAsync(cancellationToken);
        }
    }

    /// <summary>The name <paramref name="address"/> is saved under, or null.</summary>
    public string? NameOf(string? address) =>
        address is not null && _names.TryGetValue(address.Trim(), out var name) ? name : null;

    public void Dispose()
    {
        _device.Changed -= OnDeviceChanged;
        lock (_gate)
        {
            _disposed = true;
            _reading?.Cancel();
            _reading = null;
        }
    }

    // Allowed or refused: at once. Still allowed: a contact changed, others may follow.
    private void OnDeviceChanged(object? sender, EventArgs e) =>
        Reload(IsActive && _names.Count > 0 ? SettleDelay : TimeSpan.Zero);

    private void Reload(TimeSpan delay)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // The latest reason to read wins: what an earlier reading finds is no longer true.
            _reading?.Cancel();
            _reading = null;
            if (IsActive)
            {
                var reading = new CancellationTokenSource();
                _reading = reading;
                _loaded = Task.Run(() => LoadAsync(delay, reading));
                return;
            }

            _loaded = Task.CompletedTask;
            if (_names.Count == 0)
            {
                return;
            }

            _names = None;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadAsync(TimeSpan delay, CancellationTokenSource reading)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, _time, reading.Token).ConfigureAwait(false);
            }

            var names = ByAddress(await _device.ReadAsync(reading.Token).ConfigureAwait(false));
            lock (_gate)
            {
                if (!ReferenceEquals(_reading, reading) || !IsActive || Same(names, _names))
                {
                    return;
                }

                _names = names;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            // Read again since, or no longer wanted.
        }
#pragma warning disable CA1031 // Names are a convenience: without them, the lists show what the senders call themselves.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogReadingFailed(ex.GetType().FullName);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_reading, reading))
                {
                    _reading = null;
                }
            }

            reading.Dispose();
        }
    }

    /// <summary>One name per address, compared without case: the first contact that has one.</summary>
    internal static FrozenDictionary<string, string> ByAddress(IReadOnlyList<DeviceContact> contacts)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var contact in contacts)
        {
            var email = (contact.Email ?? string.Empty).Trim();
            var name = Clean(contact.Name);
            if (names.Count < MaxContacts && email.Contains('@', StringComparison.Ordinal) && name.Length > 0
                && !name.Equals(email, StringComparison.OrdinalIgnoreCase))
            {
                names.TryAdd(email, name);
            }
        }

        return names.Count == 0 ? None : names.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A name on one line, without invisible control characters, of a reasonable length.</summary>
    private static string Clean(string? name)
    {
        var text = new StringBuilder();
        foreach (var rune in (name ?? string.Empty).EnumerateRunes())
        {
            if (text.Length >= MaxNameLength)
            {
                break;
            }

            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                if (text.Length > 0 && text[^1] != ' ')
                {
                    text.Append(' ');
                }
            }
            else
            {
                text.Append(rune.ToString());
            }
        }

        return text.ToString().TrimEnd();
    }

    private static bool Same(FrozenDictionary<string, string> a, FrozenDictionary<string, string> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var name) && name == pair.Value);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The contacts of the device could not be read: {Error}.")]
    private partial void LogReadingFailed(string? error);
}

public static class ContactNamesExtensions
{
    /// <summary>What to show for <paramref name="address"/>: the name saved in the contacts, else the one it came with, else the address.</summary>
    public static string LabelOf(this ContactNames? names, MailboxAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return names?.NameOf(address.Address) ?? address.Label;
    }
}
