// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// One of Shirmail's own notifications, in the corner of the screen: what it is about, a title and a text. Pressed,
/// it does what it is for (opens the message, the event) and goes; it goes by itself after its duration, which
/// starts again while the pointer rests on it, or stays until closed.
/// </summary>
public sealed partial class NotificationPopupViewModel : ObservableObject, IDisposable
{
    private readonly NotificationPopupsViewModel _owner;
    private readonly Action? _clicked;
    private CancellationTokenSource? _countdown;

    internal NotificationPopupViewModel(NotificationPopupsViewModel owner, NotificationKind kind, string title, string body, Action? clicked, TimeSpan duration, IReadOnlyList<NotificationAction>? actions = null)
    {
        Actions = [.. (actions ?? []).Select(a => new NotificationActionViewModel(a.Label, a.Icon, new RelayCommand(() =>
        {
            Close();
            a.Run();
        })))];
        _owner = owner;
        Kind = kind;
        Title = title;
        Body = body;
        _clicked = clicked;
        Duration = duration;
    }

    public NotificationKind Kind { get; }

    public string Title { get; }

    public string Body { get; }

    /// <summary>How long it stays on screen (<see cref="TimeSpan.Zero"/>: until it is closed).</summary>
    public TimeSpan Duration { get; }

    public bool Stays => Duration <= TimeSpan.Zero;

    /// <summary>What can be done with the subject of the notification without opening the window (possibly nothing).</summary>
    public IReadOnlyList<NotificationActionViewModel> Actions { get; }

    public bool HasActions => Actions.Count > 0;

    /// <summary>The kind of notification, above the title ("New mail", "Reminder", "Rule").</summary>
    public string Caption => _owner.Localizer[$"notify.kind.{Kind}"];

    public Icons.IconKind Icon => Kind switch
    {
        NotificationKind.Reminder => Icons.IconKind.Bell,
        NotificationKind.Rule => Icons.IconKind.Filter,
        _ => Icons.IconKind.Mail,
    };

    public string AccessibleName => DisplayText.List(_owner.Localizer, Caption, Title, Body.Replace('\n', ' '));

    /// <summary>Still on screen.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; private set; } = true;

    /// <summary>Pressed: does what the notification is for, then closes it.</summary>
    [RelayCommand]
    private void Open()
    {
        Close();
        _clicked?.Invoke();
    }

    [RelayCommand]
    private void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        IsOpen = false;
        _countdown?.Cancel();
        _countdown?.Dispose();
        _countdown = null;
        _owner.Remove(this);
    }

    /// <summary>Stops its countdown (it is closed, or the shell goes).</summary>
    public void Dispose() => Hold();

    /// <summary>The pointer rests on it: it does not go away meanwhile.</summary>
    public void Hold()
    {
        _countdown?.Cancel();
        _countdown?.Dispose();
        _countdown = null;
    }

    /// <summary>Starts (again) the time it stays on screen.</summary>
    public void Release()
    {
        if (!IsOpen || Stays)
        {
            return;
        }

        Hold();
        var countdown = _countdown = new CancellationTokenSource();
        UiTasks.Observe(CloseLaterAsync(countdown.Token));
    }

    private async Task CloseLaterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _owner.Delay(Duration, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                Close();
            }
        });
    }
}

/// <summary>Something a notification offers to do at once: its label, its icon and what it does.</summary>
public sealed record NotificationAction(string Label, Icons.IconKind Icon, Action Run);

/// <summary>A button of a notification; pressed, it closes the notification and acts.</summary>
public sealed record NotificationActionViewModel(string Label, Icons.IconKind Icon, System.Windows.Input.ICommand Command);

/// <summary>
/// Shirmail's own notifications shown at the moment, newest last. The window layer shows one small window for each,
/// stacked in the corner of the screen; at most <see cref="MaxShown"/> at a time, the oldest going first.
/// </summary>
public sealed class NotificationPopupsViewModel
{
    public NotificationPopupsViewModel(Localizer localizer, TimeProvider time)
    {
        Localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        Delay = Wait;
    }

    /// <summary>The most notifications on screen at once.</summary>
    public const int MaxShown = 4;

    internal Localizer Localizer { get; }

    private readonly TimeProvider _time;

    /// <summary>Waits for a notification's duration (replaced by tests, to decide when the time is up).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }

    private Task Wait(TimeSpan duration, CancellationToken cancellationToken) => Task.Delay(duration, _time, cancellationToken);

    public ObservableCollection<NotificationPopupViewModel> Items { get; } = [];

    /// <summary>A window layer shows the notifications (without one, the system's notifications are used).</summary>
    public bool HasHost { get; set; }

    public NotificationPopupViewModel Show(NotificationKind kind, string title, string body, Action? clicked, TimeSpan duration, IReadOnlyList<NotificationAction>? actions = null)
    {
        var popup = new NotificationPopupViewModel(this, kind, title ?? string.Empty, body ?? string.Empty, clicked, duration, actions);
        while (Items.Count >= MaxShown)
        {
            Items[0].CloseCommand.Execute(null);
        }

        Items.Add(popup);
        popup.Release();
        return popup;
    }

    internal void Remove(NotificationPopupViewModel popup) => Items.Remove(popup);
}
