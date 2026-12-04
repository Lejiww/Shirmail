// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Calendar;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The card of a message that carries a calendar object, above its body: an invitation to
/// answer (Accept / Maybe / Decline, the organizer told or not), an answer received (applied to the meeting at
/// once), or a cancellation (the meeting removed on request).
/// </summary>
public sealed partial class InvitationCardViewModel : ObservableObject
{
    private readonly ItipMessage _message;
    private string? _sender;
    private readonly Account _account;
    private readonly MeetingInvitations _meetings;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;

    private InvitationCardViewModel(ItipMessage message, Account account, MeetingInvitations meetings, IShellFeedback feedback, Localizer localizer, TimeZoneInfo zone)
    {
        _message = message;
        _account = account;
        _meetings = meetings;
        _feedback = feedback;
        _localizer = localizer;
        var main = message.Main!;
        Title = string.IsNullOrWhiteSpace(main.Title) ? localizer["calendar.noTitle"] : main.Title;
        Location = main.Location;
        WhenText = MeetingTexts.When(main.Start, main.End, main.IsAllDay, zone, localizer);
        var organizer = main.Organizer;
        IsMine = organizer is not null && organizer.Is(account.EmailAddress);
        OrganizerText = organizer is null || IsMine ? string.Empty
            : localizer.Format("reading.invite.organizer", ("name", string.IsNullOrWhiteSpace(organizer.Name) ? organizer.Email : organizer.Name));
        SendReply = organizer is not null && !IsMine && (main.Attendees.FirstOrDefault(a => a.Is(account.EmailAddress))?.ResponseRequested ?? true);
        Kind = message.Method;
    }

    public ItipMethod Kind { get; }

    public bool IsInvitation => Kind is ItipMethod.Request or ItipMethod.Publish;

    public bool IsReply => Kind == ItipMethod.Reply;

    public bool IsCancellation => Kind == ItipMethod.Cancel;

    /// <summary>The user organizes this meeting (a copy of an invitation the user sent): nothing to answer.</summary>
    public bool IsMine { get; }

    public bool CanAnswer => IsInvitation && !IsMine;

    public string Heading => IsCancellation ? _localizer["reading.invite.cancelled"] : IsReply ? ReplyText : _localizer["reading.invite.title"];

    public string Title { get; }

    public string WhenText { get; }

    public string Location { get; }

    public bool HasLocation => !string.IsNullOrWhiteSpace(Location);

    public string OrganizerText { get; }

    public bool HasOrganizer => OrganizerText.Length > 0;

    /// <summary>Send the answer to the organizer (on by default when the organizer asked for one).</summary>
    [ObservableProperty]
    public partial bool SendReply { get; set; }

    /// <summary>What the user answered, or what was done ("Removed from your calendar.").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string StatusText { get; set; } = string.Empty;

    public bool HasStatus => StatusText.Length > 0;

    [ObservableProperty]
    public partial ParticipationStatus? Answer { get; set; }

    public bool IsAccepted => Answer == ParticipationStatus.Accepted;

    public bool IsTentative => Answer == ParticipationStatus.Tentative;

    public bool IsDeclined => Answer == ParticipationStatus.Declined;

    /// <summary>The meeting cancelled is still in the calendar: it can be removed.</summary>
    [ObservableProperty]
    public partial bool CanRemove { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    private string ReplyText { get; set; } = string.Empty;

    /// <summary>
    /// The card of a message, or null when it carries no calendar object Shirmail understands. What receiving it
    /// calls for (an answer applied to the meeting) is done by <see cref="MeetingInvitations.ReceiveAsync"/>; the card
    /// of an answer only shows it.
    /// </summary>
    /// <param name="senderAddress">Address the mail came from: an answer or a cancellation is applied only when it comes from whom it speaks for.</param>
    public static async Task<InvitationCardViewModel?> CreateAsync(string? calendar, Account account, MeetingInvitations meetings, IShellFeedback feedback, Localizer localizer, TimeZoneInfo zone, string? senderAddress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(account);
        if (await meetings.ReceiveAsync(calendar, account.Id, senderAddress, cancellationToken) is not { } received)
        {
            return null;
        }

        var message = received.Message;
        var card = new InvitationCardViewModel(message, account, meetings, feedback, localizer, zone) { _sender = senderAddress };
        switch (message.Method)
        {
            case ItipMethod.Reply:
                var who = message.Main!.Attendees.FirstOrDefault();
                card.ReplyText = localizer.Format($"reading.invite.reply.{who?.Status ?? ParticipationStatus.NeedsAction}",
                    ("name", who is null ? string.Empty : string.IsNullOrWhiteSpace(who.Name) ? who.Email : who.Name));
                card.StatusText = received.ReplyRecorded ? localizer["reading.invite.reply.recorded"] : string.Empty;
                break;
            case ItipMethod.Cancel:
                card.CanRemove = received.CanRemove;
                break;
            default:
                card.Answer = received.Answer;
                card.StatusText = card.Answer is { } answer && !card.IsMine ? localizer[$"reading.invite.answered.{answer}"] : string.Empty;
                break;
        }

        return card;
    }

    partial void OnAnswerChanged(ParticipationStatus? value)
    {
        OnPropertyChanged(nameof(IsAccepted));
        OnPropertyChanged(nameof(IsTentative));
        OnPropertyChanged(nameof(IsDeclined));
    }

    [RelayCommand]
    private Task AcceptAsync() => AnswerAsync(ParticipationStatus.Accepted);

    [RelayCommand]
    private Task TentativeAsync() => AnswerAsync(ParticipationStatus.Tentative);

    [RelayCommand]
    private Task DeclineAsync() => AnswerAsync(ParticipationStatus.Declined);

    private async Task AnswerAsync(ParticipationStatus answer)
    {
        if (!CanAnswer || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var name = string.IsNullOrWhiteSpace(_account.DisplayName) ? _account.EmailAddress : _account.DisplayName;
            var text = new InvitationText(
                _localizer.Format($"calendar.mail.reply.subject.{answer}", ("title", Title)),
                _localizer.Format($"calendar.mail.reply.body.{answer}", ("name", name)));
            var result = await _meetings.AnswerAsync(_message, _account.Id, answer, text, SendReply, CancellationToken.None);
            Answer = answer;
            StatusText = _localizer[$"reading.invite.answered.{answer}"];
            if (SendReply && result.Reply is { Accepted: false })
            {
                _feedback.Notify(_localizer["reading.invite.replyFailed"]);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (!CanRemove || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _meetings.ApplyCancelAsync(_message, _account.Id, _sender, CancellationToken.None);
            CanRemove = false;
            StatusText = _localizer["reading.invite.removed"];
        }
        finally
        {
            IsBusy = false;
        }
    }
}
