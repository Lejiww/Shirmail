// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>A calendar found on a server.</summary>
public sealed record RemoteCalendar(Uri Url, string Name, bool IsReadOnly)
{
    /// <summary>Changes whenever an event of the calendar changes (CalendarServer getctag or sync token).</summary>
    public string? Tag { get; init; }

    /// <summary>Colour chosen on the server (#RRGGBB), or null.</summary>
    public string? Color { get; init; }
}

/// <summary>An iCalendar object of a server calendar: where it is, its version, and its text when asked for.</summary>
public sealed record RemoteObject(Uri Href, string ETag, string? Data = null);

/// <summary>Why a calendar server could not be used; the presentation layer says it in the user's language.</summary>
public enum CalendarServerProblem
{
    /// <summary>The server refused the login (wrong password, app password needed).</summary>
    Unauthorized,

    /// <summary>The server could not be reached (offline, DNS, TLS, timeout).</summary>
    Unreachable,

    /// <summary>The object changed on the server since it was read (ETag): the server's version wins.</summary>
    Conflict,

    /// <summary>The object or calendar does not exist (any more).</summary>
    NotFound,

    /// <summary>The server answered something Shirmail does not understand.</summary>
    Protocol,
}

/// <summary>A failure of a calendar server, as a translatable code; never carries a secret.</summary>
public sealed class CalendarServerException : Exception
{
    public CalendarServerException(CalendarServerProblem problem, string? detail = null, Exception? inner = null)
        : base($"Calendar server: {problem}{(detail is null ? string.Empty : $" ({detail})")}", inner)
    {
        Problem = problem;
    }

    public CalendarServerException()
        : this(CalendarServerProblem.Protocol)
    {
    }

    public CalendarServerException(string message)
        : base(message)
    {
        Problem = CalendarServerProblem.Protocol;
    }

    public CalendarServerException(string message, Exception innerException)
        : base(message, innerException)
    {
        Problem = CalendarServerProblem.Protocol;
    }

    public CalendarServerProblem Problem { get; }
}

/// <summary>A calendar server protocol (CalDAV, or a provider's own calendar service).</summary>
public interface ICalendarServer
{
    /// <summary>
    /// Finds the calendars of an account (RFC 6764 for CalDAV): the URL of its calendar home, or null when the
    /// provider has no calendar server. Throws <see cref="CalendarServerException"/> for a refused login, and when
    /// nobody answered.
    /// </summary>
    Task<Uri?> DiscoverAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken);

    Task<IReadOnlyList<RemoteCalendar>> ListCalendarsAsync(Uri home, MailCredentials credentials, CancellationToken cancellationToken);

    /// <summary>Every event object of a calendar, with its ETag, without its text.</summary>
    Task<IReadOnlyList<RemoteObject>> ListObjectsAsync(Uri calendar, MailCredentials credentials, CancellationToken cancellationToken);

    /// <summary>The text of some objects of a calendar.</summary>
    Task<IReadOnlyList<RemoteObject>> GetObjectsAsync(Uri calendar, IReadOnlyList<Uri> hrefs, MailCredentials credentials, CancellationToken cancellationToken);

    /// <summary>
    /// Writes an object: replaces the version <paramref name="etag"/> (null: creates it, never overwriting one
    /// that appeared meanwhile). Returns its new ETag (null when the server did not give it) and, when the server
    /// chose them itself (Microsoft Graph), the object's address and UID.
    /// Throws a <see cref="CalendarServerProblem.Conflict"/> when the object changed on the server.
    /// </summary>
    Task<RemoteWrite> PutAsync(Uri href, string data, string? etag, MailCredentials credentials, CancellationToken cancellationToken);

    /// <summary>Deletes an object (version <paramref name="etag"/> when known); an object already gone is not an error.</summary>
    Task DeleteAsync(Uri href, string? etag, MailCredentials credentials, CancellationToken cancellationToken);
}

/// <summary>A change made on this computer to an event of a server calendar, waiting for the server.</summary>
public sealed record PendingCalendarChange(long Id, CalendarId Calendar, string Uid, bool Deleted, string? Href, string? ETag);

/// <summary>What the search for an account's calendar server found.</summary>
public enum CalendarServerState
{
    /// <summary>Calendars found on the server: they are kept in step.</summary>
    Found,

    /// <summary>The provider has no calendar server: the account's calendar stays on this computer.</summary>
    NotFound,
}

public sealed record CalendarAccountState(AccountId Account, CalendarServerState State, Uri? Home, DateTimeOffset CheckedAt);

/// <summary>What the synchronization needs from the local store, besides <see cref="ICalendarStore"/>.</summary>
public interface ICalendarSyncStore
{
    Task<CalendarAccountState?> GetAccountStateAsync(AccountId account, CancellationToken cancellationToken);

    Task SetAccountStateAsync(CalendarAccountState state, CancellationToken cancellationToken);

    /// <summary>Changes made here, oldest first, not accepted by the server yet.</summary>
    Task<IReadOnlyList<PendingCalendarChange>> PendingChangesAsync(CalendarId calendar, CancellationToken cancellationToken);

    /// <summary>Forgets a change once the server has it (or it lost a conflict).</summary>
    Task RemoveChangeAsync(long id, CancellationToken cancellationToken);

    /// <summary>Puts every event of a calendar in the queue (a calendar of this computer now kept on a server).</summary>
    Task QueueAllAsync(CalendarId calendar, CancellationToken cancellationToken);

    /// <summary>Server object of each event series: href → ETag.</summary>
    Task<IReadOnlyDictionary<string, string>> ObjectTagsAsync(CalendarId calendar, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the events of a server object by <paramref name="events"/> (read from the server). It is not a
    /// change made here: nothing is queued.
    /// </summary>
    Task ReplaceObjectAsync(CalendarId calendar, string href, string etag, IReadOnlyList<CalendarEvent> events, CancellationToken cancellationToken);

    /// <summary>Removes the events of an object gone from the server (nothing is queued).</summary>
    Task DeleteObjectAsync(CalendarId calendar, string href, CancellationToken cancellationToken);

    /// <summary>Where the series <paramref name="uid"/> is on the server (href and ETag), or null when it never was.</summary>
    Task<(string Href, string? ETag)?> ObjectOfAsync(CalendarId calendar, string uid, CancellationToken cancellationToken);

    /// <summary>Where the events of <paramref name="uid"/> now are on the server, after they were written.</summary>
    Task SetObjectAsync(CalendarId calendar, string uid, string href, string? etag, CancellationToken cancellationToken);

    /// <summary>
    /// The server gave the events of <paramref name="uid"/> another UID (Microsoft Graph chooses it when an event is
    /// created): they, and the changes still waiting for them, take it. Nothing is queued.
    /// </summary>
    Task RenameUidAsync(CalendarId calendar, string uid, string newUid, CancellationToken cancellationToken);
}

/// <summary>An object written to a calendar server: its new ETag, and its address and UID when the server chose them.</summary>
public sealed record RemoteWrite(string? ETag, Uri? Href = null, string? Uid = null);
