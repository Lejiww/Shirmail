// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>
/// Makes sure every account has a calendar: its server calendars once found, otherwise a calendar on
/// this computer; and that there is always somewhere to put an event, even without any account.
/// </summary>
public sealed partial class CalendarSetup
{
    private readonly ICalendarStore _store;
    private readonly ILogger<CalendarSetup> _logger;

    public CalendarSetup(ICalendarStore store, ILogger<CalendarSetup> logger)
    {
        _store = store;
        _logger = logger;
    }

    /// <summary>
    /// Creates the calendars missing for <paramref name="accounts"/>; returns every calendar. A calendar of
    /// this computer without account has an empty name: the presentation layer names it in the user's language.
    /// </summary>
    public async Task<IReadOnlyList<CalendarInfo>> EnsureAsync(IReadOnlyList<Account> accounts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var calendars = (await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var created = 0;
        foreach (var account in accounts)
        {
            if (calendars.Any(c => c.AccountId == account.Id))
            {
                continue;
            }

            calendars.Add(await _store.SaveCalendarAsync(
                new CalendarInfo(default, account.Id, account.EmailAddress, CalendarSource.Local) { Color = account.ColorIndex ?? CalendarInfo.ColorSlot(calendars.Count) },
                cancellationToken).ConfigureAwait(false));
            created++;
        }

        if (calendars.Count == 0)
        {
            calendars.Add(await _store.SaveCalendarAsync(new CalendarInfo(default, null, string.Empty, CalendarSource.Local), cancellationToken).ConfigureAwait(false));
            created++;
        }

        if (created > 0)
        {
            LogCreated(created);
        }

        return calendars;
    }

    /// <summary>Shows or hides the events of a calendar.</summary>
    public Task<CalendarInfo> SetVisibleAsync(CalendarInfo calendar, bool visible, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        return _store.SaveCalendarAsync(calendar with { IsVisible = visible }, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendars created on this computer: {Count}")]
    private partial void LogCreated(int count);
}
