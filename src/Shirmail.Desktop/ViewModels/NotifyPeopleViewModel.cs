// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>What to do with the people of an event that just changed.</summary>
public enum NotifyChoice
{
    /// <summary>Tell them now, with the usual short message (a new meeting's invitation).</summary>
    Send,

    /// <summary>Open the message editor, everything filled in (for a change: a reply to the original mail), to write first.</summary>
    Write,

    /// <summary>Tell nobody.</summary>
    DontSend,
}

/// <summary>
/// Asked after every change of an event with other people. A new meeting: send its invitation, write a
/// message first, or not. A change: notify the participants (the message editor opens on a reply to the original
/// mail, the updated event attached) or not. Closing the dialog tells nobody.
/// </summary>
public sealed partial class NotifyPeopleViewModel : ObservableObject, IOverlayQuestion
{
    private readonly TaskCompletionSource<NotifyChoice> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public NotifyPeopleViewModel(Localizer localizer, string title, string message, bool canSendDirectly)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        Title = title;
        Message = message;
        CanSendDirectly = canSendDirectly;
        SendLabel = localizer["calendar.send.send"];
        WriteLabel = localizer[canSendDirectly ? "calendar.send.write" : "calendar.send.notify"];
        DontSendLabel = localizer[canSendDirectly ? "calendar.send.dontSend" : "calendar.send.dontNotify"];
    }

    public event EventHandler? Closed;

    public string Title { get; }

    public string Message { get; }

    /// <summary>A new meeting's invitation can leave at once; a change is written in the message editor.</summary>
    public bool CanSendDirectly { get; }

    public string SendLabel { get; }

    public string WriteLabel { get; }

    public string DontSendLabel { get; }

    public Task<NotifyChoice> Answer => _answer.Task;

    [RelayCommand]
    private void Send() => Complete(NotifyChoice.Send);

    [RelayCommand]
    private void Write() => Complete(NotifyChoice.Write);

    [RelayCommand]
    private void DontSend() => Complete(NotifyChoice.DontSend);

    internal void Complete(NotifyChoice choice)
    {
        if (_answer.TrySetResult(choice))
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    void IOverlayPage.RequestClose() => Complete(NotifyChoice.DontSend);

    bool IOverlayQuestion.IsAnswered => _answer.Task.IsCompleted;
}
