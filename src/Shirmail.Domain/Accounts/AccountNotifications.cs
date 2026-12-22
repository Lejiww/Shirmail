// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

/// <summary>
/// What a new-mail notification shows. The address of the account that received the mail is always shown; each
/// level adds to the one before it.
/// </summary>
public enum NotificationDetail
{
    /// <summary>The address of the account and how many messages arrived.</summary>
    Account,

    /// <summary>And who sent them.</summary>
    Sender,

    /// <summary>And their subjects.</summary>
    SenderAndSubject,

    /// <summary>And the beginning of the message.</summary>
    Everything,
}

/// <summary>What a calendar reminder shows. The address of the account the calendar belongs to is always shown.</summary>
public enum ReminderDetail
{
    /// <summary>When the event starts, without its title.</summary>
    When,

    /// <summary>And the event's title.</summary>
    Title,

    /// <summary>And where it takes place.</summary>
    TitleAndPlace,

    /// <summary>And the beginning of its description.</summary>
    Everything,
}

/// <summary>
/// The notification settings of one account, in place of those shared by all accounts. Whether its new mail is
/// notified at all is <see cref="Account.NotifyNewMail"/>. Durations are in seconds, 0 meaning until closed.
/// </summary>
public sealed record AccountNotifications
{
    public NotificationDetail NewMailDetail { get; init; } = NotificationDetail.Account;

    public int NewMailSeconds { get; init; } = 10;

    /// <summary>The reminders of the calendars of the account show a notification.</summary>
    public bool Reminders { get; init; } = true;

    public ReminderDetail ReminderDetail { get; init; } = ReminderDetail.When;

    public int ReminderSeconds { get; init; }

    /// <summary>The notifications asked for by the rules of the account are shown.</summary>
    public bool Rules { get; init; } = true;

    public int RuleSeconds { get; init; } = 10;
}
