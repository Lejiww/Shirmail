// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The text of a reminder notification: the address of the account the calendar belongs to is its title (the word
/// "Reminder" for a calendar of this computer only), and the level of detail chosen in the settings says what its
/// body shows (the same text for the examples of the settings).
/// </summary>
public static class ReminderNotification
{
    /// <summary>How much of the beginning of the description is shown.</summary>
    public const int DescriptionLength = 120;

    /// <param name="account">The account's name in notifications, or null for a calendar of this computer only.</param>
    /// <param name="title">The event's title (already "(No title)" when it has none).</param>
    /// <param name="when">When it starts, as the reminders say it ("Today at 10:00 AM").</param>
    public static (string Title, string Body) Compose(string? account, string title, string when, string? location, string? description, ReminderDetail detail, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var heading = string.IsNullOrWhiteSpace(account) ? localizer["calendar.reminder.title"] : account;
        if (detail == ReminderDetail.When)
        {
            return (heading, localizer.Format("notify.reminder.event", ("when", when)));
        }

        var lines = new List<string> { title };
        lines.Add(detail >= ReminderDetail.TitleAndPlace && !string.IsNullOrWhiteSpace(location)
            ? localizer.Format("calendar.reminder.withLocation", ("when", when), ("location", location.Trim()))
            : when);
        var about = string.Join(' ', (description ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (detail == ReminderDetail.Everything && about.Length > 0)
        {
            lines.Add(DisplayText.Shorten(localizer, about, DescriptionLength));
        }

        return (heading, string.Join('\n', lines));
    }
}

/// <summary>A level of detail of the reminders, in the settings: its name, what it shows, and an example notification.</summary>
public sealed partial class ReminderDetailOption : ObservableObject, IDisposable
{
    private readonly Localizer _localizer;

    public ReminderDetailOption(ReminderDetail value, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        Value = value;
        _localizer = localizer;
        _localizer.PropertyChanged += OnLocalizerChanged;
    }

    public ReminderDetail Value { get; }

    public string Label => _localizer[$"settings.reminders.detail.{Value}"];

    public string Description => _localizer[$"settings.reminders.detail.{Value}.text"];

    public string PreviewTitle => Example.Title;

    public string PreviewBody => Example.Body;

    public string AccessibleName => DisplayText.List(_localizer, Label, Description, _localizer.Format("settings.notifications.example", ("title", PreviewTitle), ("body", PreviewBody.Replace('\n', ' '))));

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    internal (string Title, string Body) Example => ReminderNotification.Compose(
        _localizer["settings.notifications.example.address"],
        _localizer["settings.reminders.example.title"],
        _localizer.Format("calendar.reminder.today", ("time", new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Unspecified).ToString("t", _localizer.Culture))),
        _localizer["settings.reminders.example.location"],
        _localizer["settings.reminders.example.description"],
        Value,
        _localizer);

    public void Dispose()
    {
        _localizer.PropertyChanged -= OnLocalizerChanged;
        GC.SuppressFinalize(this);
    }

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(PreviewTitle));
        OnPropertyChanged(nameof(PreviewBody));
        OnPropertyChanged(nameof(AccessibleName));
    }
}
