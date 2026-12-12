// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A ready-made time in the "Send later" dialog (tomorrow morning, Monday morning…).</summary>
public sealed partial class SendTimeOption : ObservableObject
{
    public SendTimeOption(string key, DateTime localTime, string label, string timeText, string accessibleName)
    {
        Key = key;
        LocalTime = localTime;
        Label = label;
        TimeText = timeText;
        AccessibleName = accessibleName;
    }

    public string Key { get; }

    public DateTime LocalTime { get; }

    public string Label { get; }

    public string TimeText { get; }

    public string AccessibleName { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// "Send later" dialog: a few ready-made times or a date and time of one's own, a clear summary of when
/// the message leaves, and what happens if Shirmail is closed at that time. Answers the chosen time
/// (UTC) or null when cancelled.
/// </summary>
public sealed partial class ScheduleSendViewModel : ObservableObject, IOverlayQuestion
{
    /// <summary>Hours of the ready-made times: morning and afternoon.</summary>
    internal const int MorningHour = 8;
    internal const int AfternoonHour = 14;

    private readonly Localizer _localizer;
    private readonly DateTime _now;
    private readonly TaskCompletionSource<DateTimeOffset?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly string _texts;
    private readonly TimeZoneInfo _zone;

    /// <param name="texts">Prefix of the texts: "schedule" (Send later) or "snooze" (Snooze).</param>
    /// <param name="zone">Time zone of <paramref name="localNow"/> and of the times offered (this computer's one by default).</param>
    public ScheduleSendViewModel(Localizer localizer, DateTime localNow, DateTimeOffset? current = null, string texts = "schedule", TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        _localizer = localizer;
        _texts = texts;
        _now = localNow;
        _zone = zone ?? TimeZoneInfo.Local;
        foreach (var (key, time) in Presets(localNow))
        {
            var label = localizer[$"schedule.option.{key}"];
            var timeText = Format(time);
            Options.Add(new SendTimeOption(key, time, label, timeText, DisplayText.List(localizer, label, timeText)));
        }

        var start = current is { } chosen ? TimeZoneInfo.ConvertTime(chosen, _zone).DateTime : Options.FirstOrDefault(o => o.Key == "tomorrowMorning")?.LocalTime ?? localNow.AddHours(1);
        CustomDate = start.Date;
        CustomTime = start.TimeOfDay;
        var preset = current is null ? Options.FirstOrDefault(o => o.Key == "tomorrowMorning") : null;
        Select(preset);
    }

    public event EventHandler? Closed;

    public string TitleText => _localizer[$"{_texts}.title"];

    public string IntroText => _localizer[$"{_texts}.intro"];

    public string ConfirmText => _localizer[$"{_texts}.confirm"];

    public string ExplainWait => _localizer[$"{_texts}.explain.wait"];

    public string ExplainOpen => _localizer[$"{_texts}.explain.open"];

    public Task<DateTimeOffset?> Answer => _answer.Task;

    /// <summary>Snooze only: the choice to be reminded only if nobody replied is offered.</summary>
    public bool OffersUnlessReplied => _texts == "snooze";

    /// <summary>Snooze: no reminder when someone else wrote in the conversation meanwhile.</summary>
    [ObservableProperty]
    public partial bool UnlessReplied { get; set; }

    public ObservableCollection<SendTimeOption> Options { get; } = [];

    /// <summary>"Pick a date and time" is chosen instead of a ready-made time.</summary>
    [ObservableProperty]
    public partial bool IsCustom { get; set; }

    [ObservableProperty]
    public partial DateTime? CustomDate { get; set; }

    [ObservableProperty]
    public partial TimeSpan? CustomTime { get; set; }

    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    /// <summary>Earliest date the calendar offers.</summary>
    public DateTime FirstDate => _now.Date;

    /// <summary>The time chosen, in local time; null when the custom date or time is incomplete.</summary>
    public DateTime? ChosenTime =>
        IsCustom
            ? CustomDate is { } date && CustomTime is { } time ? date.Date + time : null
            : Options.FirstOrDefault(o => o.IsSelected)?.LocalTime;

    /// <summary>
    /// Ready-made times, from <paramref name="now"/> (local): in three hours (only while it stays today, after
    /// 06:00 and before 21:00), tomorrow morning and afternoon, Monday morning (unless it is tomorrow).
    /// </summary>
    internal static IReadOnlyList<(string Key, DateTime Time)> Presets(DateTime now)
    {
        var result = new List<(string, DateTime)>();
        var later = RoundUpToQuarter(now.AddHours(3));
        if (later.Date == now.Date && later.Hour is >= 6 and < 21)
        {
            result.Add(("laterToday", later));
        }

        var tomorrow = now.Date.AddDays(1);
        result.Add(("tomorrowMorning", tomorrow.AddHours(MorningHour)));
        result.Add(("tomorrowAfternoon", tomorrow.AddHours(AfternoonHour)));
        var daysToMonday = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
        var monday = now.Date.AddDays(daysToMonday == 0 ? 7 : daysToMonday);
        if (monday != tomorrow)
        {
            result.Add(("mondayMorning", monday.AddHours(MorningHour)));
        }

        return result;
    }

    private static DateTime RoundUpToQuarter(DateTime time)
    {
        var quarter = TimeSpan.FromMinutes(15).Ticks;
        var ticks = (time.Ticks + quarter - 1) / quarter * quarter;
        return new DateTime(ticks, time.Kind);
    }

    [RelayCommand]
    private void Select(SendTimeOption? option)
    {
        foreach (var item in Options)
        {
            item.IsSelected = ReferenceEquals(item, option);
        }

        IsCustom = option is null;
        Refresh();
    }

    [RelayCommand]
    private void ChooseCustom() => Select(null);

    [RelayCommand]
    private void Confirm()
    {
        Refresh();
        if (HasError || ChosenTime is not { } local)
        {
            return;
        }

        Close(new DateTimeOffset(local, _zone.GetUtcOffset(local)).ToUniversalTime());
    }

    [RelayCommand]
    private void Cancel() => Close(null);

    void IOverlayPage.RequestClose() => Close(null);

    bool IOverlayQuestion.IsAnswered => _answer.Task.IsCompleted;

    private void Close(DateTimeOffset? answer)
    {
        if (_answer.TrySetResult(answer))
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    private string Format(DateTime time) => Describe(time, _localizer);

    /// <summary>"Monday November 2 at 8:00 AM", in the language of the interface.</summary>
    public static string Describe(DateTime localTime, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var culture = localizer.Culture;
        return localizer.Format(
            "schedule.when",
            ("date", localTime.ToString("dddd " + culture.DateTimeFormat.MonthDayPattern, culture)),
            ("time", localTime.ToString("t", culture)));
    }

    private void Refresh()
    {
        var chosen = ChosenTime;
        ErrorText = chosen is null ? _localizer["schedule.error.incomplete"]
            : chosen.Value <= _now.AddMinutes(1) ? _localizer["schedule.error.past"]
            : string.Empty;
        SummaryText = chosen is { } time && ErrorText.Length == 0
            ? _localizer.Format($"{_texts}.summary", ("when", Format(time)))
            : string.Empty;
        OnPropertyChanged(nameof(HasError));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    partial void OnCustomDateChanged(DateTime? value) => Refresh();

    partial void OnCustomTimeChanged(TimeSpan? value) => Refresh();
}
