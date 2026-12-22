// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Preferences;

/// <summary>
/// The account a notification is about, when the account has notification settings of its own. A system that lets
/// its user set each source of notifications apart (a phone: sound, vibration, banner) shows it as one, under
/// <paramref name="Name"/>.
/// </summary>
public sealed record NotificationSource(AccountId Account, string Name)
{
    /// <summary>The source of the notifications of <paramref name="account"/>; null when it shares the settings of all accounts.</summary>
    public static NotificationSource? Of(Account? account) =>
        account is { Notifications: not null } ? new NotificationSource(account.Id, account.NotificationName) : null;
}

/// <summary>
/// Port to the operating system notification area. Best effort: failures are swallowed by the
/// implementation (a notification must never break mail handling). Callers decide what text is
/// shown; by default no sender or subject is exposed (lock screens, screen sharing).
/// </summary>
public interface IDesktopNotifier
{
    /// <summary>Shows a notification; <paramref name="clicked"/> runs (on the UI thread) when the user presses it, where the system tells.</summary>
    void Show(string title, string body, Action? clicked = null);

    /// <summary>
    /// Shows a notification that opens something of Shirmail, named by <paramref name="route"/> (a text the caller
    /// writes and reads back). A system that may have to start the application again to open it (a phone) keeps the
    /// route with the notification; elsewhere <paramref name="clicked"/> runs, as for any notification.
    /// </summary>
    void Show(string title, string body, string route, Action? clicked) => Show(title, body, clicked);

    /// <summary>
    /// Shows a notification of <paramref name="source"/> (null: of what shares the settings of all accounts), with
    /// the <paramref name="route"/> it opens if any. A system without separate sources shows it like the others.
    /// </summary>
    void Show(string title, string body, NotificationSource? source, string? route, Action? clicked)
    {
        if (route is null)
        {
            Show(title, body, clicked);
        }
        else
        {
            Show(title, body, route, clicked);
        }
    }

    /// <summary>The system has a page of its own for what Shirmail leaves to it (sound, do not disturb, lock screen).</summary>
    bool HasSystemSettings => false;

    /// <summary>
    /// Opens that page, on <paramref name="source"/> where the system tells sources apart; false when it could not
    /// be opened.
    /// </summary>
    bool OpenSystemSettings(NotificationSource? source) => false;

    /// <summary>The accounts that are sources of their own from now on: the system forgets the others, where it keeps them.</summary>
    void KeepSources(IReadOnlyCollection<AccountId> accounts)
    {
    }
}
