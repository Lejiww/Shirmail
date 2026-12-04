// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Compose;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Texts shared by the mail and the calendar: when a meeting is, and the lines above a quoted message.</summary>
public static class MeetingTexts
{
    /// <summary>
    /// When a meeting is, in the calendar's time zone: its date for a whole-day event, else its date, start, end and
    /// the name of the zone. The same words in an invitation card and in the mail sent about an event.
    /// </summary>
    public static string When(DateTimeOffset start, DateTimeOffset end, bool isAllDay, TimeZoneInfo zone, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(localizer);
        if (isAllDay)
        {
            // Whole days are kept as UTC dates.
            return DateOnly.FromDateTime(start.UtcDateTime).ToString("D", localizer.Culture);
        }

        var (from, to) = (TimeZoneInfo.ConvertTime(start, zone), TimeZoneInfo.ConvertTime(end, zone));
        return localizer.Format(
            "calendar.mail.when",
            ("date", from.ToString("D", localizer.Culture)),
            ("start", from.ToString("t", localizer.Culture)),
            ("end", to.ToString("t", localizer.Culture)),
            ("zone", zone.IsDaylightSavingTime(from) ? zone.DaylightName : zone.StandardName));
    }

    /// <summary>The lines above a quoted message in a reply or a forward, as the mail list writes them.</summary>
    public static QuoteTexts Quote(MessageSummary original, string subject, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(localizer);
        var date = DisplayFormat.FullDate(original.Date, localizer);
        var sender = original.From is { } from ? ComposeRules.FormatRecipients([from]) : localizer["message.sender.unknown"];
        return new QuoteTexts(
            localizer.Format("compose.quote.reply", ("date", date), ("sender", sender)),
            localizer.Format("compose.quote.forward", ("sender", sender), ("date", date), ("subject", subject), ("recipients", ComposeRules.FormatRecipients(original.To))));
    }
}
