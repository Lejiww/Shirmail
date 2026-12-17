// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Someone of an event, in its window: name, address and answer.</summary>
public sealed record EventPersonViewModel(string Label, string Address, string StatusText, string AvatarBrushKey, bool IsOrganizer)
{
    public bool HasAddress => Address.Length > 0;

    public string Initial => DisplayFormat.Initial(Label, System.Globalization.CultureInfo.InvariantCulture);

    public string AvatarForegroundKey => $"{AvatarBrushKey}.Foreground";
}

/// <summary>
/// An event opened in its own window (from a reminder): when, where, whose calendar, who comes, its notes, and the
/// mail that brought it (the invitation found on this computer), shown as in the reading pane, ready to answer.
/// </summary>
public sealed partial class EventWindowViewModel : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _loading = new();
    private readonly Func<Task>? _openInCalendar;
    private readonly Func<string, Task>? _openLink;

    public EventWindowViewModel(EventOccurrence occurrence, string calendarText, string colorKey, Localizer localizer, TimeZoneInfo zone, Func<Task>? openInCalendar = null,
        Func<string, Task>? openLink = null)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(zone);
        Occurrence = occurrence;
        _openInCalendar = openInCalendar;
        _openLink = openLink;
        var item = occurrence.Event;
        Title = string.IsNullOrWhiteSpace(item.Title) ? localizer["calendar.noTitle"] : item.Title;
        WhenText = When(occurrence, localizer, zone);
        Location = item.Location.Trim();
        Description = item.Description.Trim();
        CalendarText = calendarText;
        ColorKey = colorKey;
        IsRecurring = occurrence.IsPartOfSeries;
        var organizer = item.Organizer;
        People = [.. (organizer is null ? [] : new[] { organizer })
            .Concat(item.Attendees.Where(a => organizer is null || !a.Is(organizer.Email)))
            .Select(a => new EventPersonViewModel(
                string.IsNullOrWhiteSpace(a.Name) ? a.Email : a.Name,
                string.IsNullOrWhiteSpace(a.Name) ? string.Empty : a.Email,
                organizer is not null && a.Is(organizer.Email) ? localizer["event.window.organizer"] : localizer[$"event.attendee.status.{a.Status}"],
                DisplayFormat.AvatarBrushKey(a.Email),
                organizer is not null && a.Is(organizer.Email)))];
        NoMailText = localizer["event.window.noMail"];
    }

    public event EventHandler? CloseRequested;

    /// <summary>Asks the view to bring the window to the front (the same event was opened again).</summary>
    public event EventHandler? ActivateRequested;

    public EventOccurrence Occurrence { get; }

    public string Title { get; }

    public string WhenText { get; }

    public string Location { get; }

    public bool HasLocation => Location.Length > 0;

    public string Description { get; }

    public bool HasDescription => Description.Length > 0;

    /// <summary>"ada@example.org · Work": whose calendar it is in.</summary>
    public string CalendarText { get; }

    public bool HasCalendar => CalendarText.Length > 0;

    public string ColorKey { get; }

    public bool IsRecurring { get; }

    public IReadOnlyList<EventPersonViewModel> People { get; }

    public bool HasPeople => People.Count > 0;

    /// <summary>The mail that brought the event, once found (null: none on this computer).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMail), nameof(ShowsNoMail))]
    public partial MessageItemViewModel? Message { get; private set; }

    public ReadingViewModel? Reading { get; private set; }

    /// <summary>Answers the mail (reply all), set with it.</summary>
    private MailboxViewModel? _mailbox;

    public bool HasMail => Message is not null;

    /// <summary>The search for the mail is over and found nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNoMail))]
    public partial bool IsMailSearched { get; private set; }

    public bool ShowsNoMail => IsMailSearched && Message is null;

    public string NoMailText { get; }

    public bool CanOpenInCalendar => _openInCalendar is not null;

    /// <summary>Shows the mail found (read from this computer, downloaded when needed).</summary>
    internal async Task ShowMailAsync(MailboxViewModel? mailbox, MessageItemViewModel? message, ReadingViewModel? reading)
    {
        _mailbox = mailbox;
        Reading = reading;
        OnPropertyChanged(nameof(Reading));
        Message = message;
        IsMailSearched = true;
        if (message is not null && reading is not null)
        {
            await reading.ShowAsync(message, _loading.Token);
        }
    }

    internal void RequestActivate() => ActivateRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private Task ReplyAllAsync() =>
        _mailbox is not null && Message is not null && Reading is not null ? _mailbox.StartReplyAsync(Message, Reading, replyAll: true) : Task.CompletedTask;

    /// <summary>A link of the place or the notes was clicked: it opens once its address is seen and agreed.</summary>
    [RelayCommand]
    private Task OpenLinkAsync(string? address) =>
        _openLink is not null && !string.IsNullOrWhiteSpace(address) ? _openLink(address) : Task.CompletedTask;

    [RelayCommand]
    private async Task OpenInCalendarAsync()
    {
        if (_openInCalendar is not null)
        {
            await _openInCalendar();
            Close();
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>"Wednesday, October 28, 2026 · 4:00 PM – 5:00 PM", or the day(s) of an all-day event.</summary>
    private static string When(EventOccurrence occurrence, Localizer localizer, TimeZoneInfo zone)
    {
        var culture = localizer.Culture;
        if (occurrence.Event.IsAllDay)
        {
            var first = DateOnly.FromDateTime(occurrence.Start.UtcDateTime);
            var last = DateOnly.FromDateTime(occurrence.End.UtcDateTime).AddDays(-1);
            return last <= first
                ? localizer.Format("event.window.allDay", ("date", first.ToString("D", culture)))
                : localizer.Format("calendar.time.range", ("start", first.ToString("D", culture)), ("end", last.ToString("D", culture)));
        }

        var start = TimeZoneInfo.ConvertTime(occurrence.Start, zone);
        var end = TimeZoneInfo.ConvertTime(occurrence.End, zone);
        var times = localizer.Format("calendar.time.range", ("start", start.ToString("t", culture)), ("end", end.ToString("t", culture)));
        return start.Date == end.Date
            ? localizer.Format("event.window.when", ("date", start.ToString("D", culture)), ("times", times))
            : localizer.Format("calendar.time.range", ("start", start.ToString("g", culture)), ("end", end.ToString("g", culture)));
    }

    public void Dispose()
    {
        _loading.Cancel();
        _loading.Dispose();
        Reading?.Dispose();
    }
}
