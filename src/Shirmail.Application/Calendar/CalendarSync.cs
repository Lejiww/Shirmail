// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>What a synchronization of an account's calendars did.</summary>
public sealed record CalendarSyncReport(AccountId Account, CalendarServerState? State, int Downloaded, int Uploaded, int Conflicts, CalendarServerProblem? Problem = null)
{
    public bool Changed => Downloaded + Uploaded + Conflicts > 0;
}

/// <summary>
/// Keeps the calendars of an account in step with its calendar server. Changes made here are
/// sent first (each one replaces the version read, never a newer one: the server's version wins a conflict),
/// then what changed on the server is downloaded. An account whose provider has no calendar server keeps its
/// calendar on this computer, and the search is done again once a week. A refused login is not sent again and
/// again: the wait doubles after each refusal, up to a day, and ends as soon as the user gives another login.
/// </summary>
public sealed partial class CalendarSync
{
    /// <summary>How long "no calendar server" is trusted before searching again.</summary>
    public static readonly TimeSpan RediscoverAfter = TimeSpan.FromDays(7);

    /// <summary>The wait after a refused login, or a search nobody answered; it doubles each time.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan LongestWait = TimeSpan.FromDays(1);

    /// <summary>Objects downloaded per request.</summary>
    public const int BatchSize = 50;

    private readonly ICalendarStore _store;
    private readonly ICalendarSyncStore _sync;
    private readonly ICalendarServer _server;
    private readonly ICalendarCodec _codec;
    private readonly AccountCredentials _credentials;
    private readonly ManageEvents _events;
    private readonly TimeProvider _time;
    private readonly ILogger<CalendarSync> _logger;
    private readonly ConcurrentDictionary<AccountId, SemaphoreSlim> _gates = new();
    private readonly ConcurrentDictionary<AccountId, Wait> _waits = new();

    private sealed record Wait(CalendarServerProblem Problem, string Login, TimeSpan Length, DateTimeOffset Until);

    public CalendarSync(ICalendarStore store, ICalendarSyncStore sync, ICalendarServer server, ICalendarCodec codec, AccountCredentials credentials, ManageEvents events, TimeProvider time, ILogger<CalendarSync> logger)
    {
        _store = store;
        _sync = sync;
        _server = server;
        _codec = codec;
        _credentials = credentials;
        _events = events;
        _time = time;
        _logger = logger;
    }

    /// <summary>Synchronizes one account; one pass at a time per account. Never throws for a server problem: it is reported.</summary>
    public async Task<CalendarSyncReport> SyncAsync(Account account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        var gate = _gates.GetOrAdd(account.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_waits.TryGetValue(account.Id, out var wait) && _time.GetUtcNow() < wait.Until
                && wait.Login == await _credentials.FingerprintAsync(account, cancellationToken).ConfigureAwait(false))
            {
                return new CalendarSyncReport(account.Id, null, 0, 0, 0, wait.Problem);
            }

            var credentials = await _credentials.GetCalendarAsync(account, cancellationToken).ConfigureAwait(false);
            if (credentials.Credentials is not { } login)
            {
                // Not "refused" when the provider, or the vault of this computer, is only out of reach.
                return await FailedAsync(account, credentials.Status is CredentialStatus.ProviderUnreachable or CredentialStatus.SecretVaultUnavailable
                    ? CalendarServerProblem.Unreachable
                    : CalendarServerProblem.Unauthorized, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var report = await PassAsync(account, login, cancellationToken).ConfigureAwait(false);
                _waits.TryRemove(account.Id, out _);
                return report;
            }
            catch (CalendarServerException ex)
            {
                if (ex.Problem == CalendarServerProblem.Unauthorized)
                {
                    _credentials.Invalidate(account.Id);
                }

                return await FailedAsync(account, ex.Problem, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Reports a failed pass. A server known to have the calendars and out of reach for now is simply asked at the next
    /// one; a refused login, or a search nobody answered, is put off, twice as long as the last time for the same login.
    /// </summary>
    private async Task<CalendarSyncReport> FailedAsync(Account account, CalendarServerProblem problem, CancellationToken cancellationToken)
    {
        if (problem != CalendarServerProblem.Unauthorized
            && await _sync.GetAccountStateAsync(account.Id, cancellationToken).ConfigureAwait(false) is { State: CalendarServerState.Found })
        {
            LogFailed(account.Id, problem);
        }
        else
        {
            var login = await _credentials.FingerprintAsync(account, cancellationToken).ConfigureAwait(false);
            var length = _waits.TryGetValue(account.Id, out var last) && last.Login == login
                ? TimeSpan.FromTicks(Math.Min(last.Length.Ticks * 2, LongestWait.Ticks))
                : FirstWait;
            _waits[account.Id] = new Wait(problem, login, length, _time.GetUtcNow() + length);
            LogPutOff(account.Id, problem, length.TotalMinutes.ToString("0", CultureInfo.InvariantCulture));
        }

        return new CalendarSyncReport(account.Id, null, 0, 0, 0, problem);
    }

    /// <summary>
    /// Searches the account's calendar server. A search nobody answered says nothing: it fails, to be done again later.
    /// It counts as "none" only when the last search had found none, or once the waits between the attempts have reached a day.
    /// </summary>
    private async Task<CalendarAccountState> SearchAsync(Account account, CalendarAccountState? known, MailCredentials login, CancellationToken cancellationToken)
    {
        Uri? home;
        try
        {
            home = await _server.DiscoverAsync(account, login, cancellationToken).ConfigureAwait(false);
        }
        catch (CalendarServerException ex) when (ex.Problem != CalendarServerProblem.Unauthorized
            && (known?.State == CalendarServerState.NotFound || (_waits.TryGetValue(account.Id, out var wait) && wait.Length >= LongestWait)))
        {
            home = null;
        }

        var state = new CalendarAccountState(account.Id, home is null ? CalendarServerState.NotFound : CalendarServerState.Found, home, _time.GetUtcNow());
        await _sync.SetAccountStateAsync(state, cancellationToken).ConfigureAwait(false);
        LogDiscovered(account.Id, state.State, home?.Host);
        return state;
    }

    private async Task<CalendarSyncReport> PassAsync(Account account, MailCredentials login, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var state = await _sync.GetAccountStateAsync(account.Id, cancellationToken).ConfigureAwait(false);
        if (state is null || (state.State == CalendarServerState.NotFound && now - state.CheckedAt > RediscoverAfter) || (state.State == CalendarServerState.Found && state.Home is null))
        {
            state = await SearchAsync(account, state, login, cancellationToken).ConfigureAwait(false);
        }

        if (state.State == CalendarServerState.NotFound || state.Home is not { } homeUrl)
        {
            return new CalendarSyncReport(account.Id, state.State, 0, 0, 0);
        }

        var remote = await _server.ListCalendarsAsync(homeUrl, login, cancellationToken).ConfigureAwait(false);
        var calendars = await BindCalendarsAsync(account, remote, cancellationToken).ConfigureAwait(false);
        int downloaded = 0, uploaded = 0, conflicts = 0;
        foreach (var (calendar, server) in calendars)
        {
            var (down, up, lost) = await SyncCalendarAsync(calendar, server, login, cancellationToken).ConfigureAwait(false);
            downloaded += down;
            uploaded += up;
            conflicts += lost;
        }

        var report = new CalendarSyncReport(account.Id, state.State, downloaded, uploaded, conflicts);
        if (report.Changed)
        {
            _events.NotifyChanged();
        }

        LogSynchronized(account.Id, calendars.Count, downloaded, uploaded, conflicts);
        return report;
    }

    /// <summary>
    /// The local copy of each server calendar, created when missing. The calendar of this computer kept for the
    /// account until now becomes the copy of its first writable server calendar: its events are sent there.
    /// A calendar gone from the server goes from here too, unless changes made here still wait for it.
    /// </summary>
    private async Task<List<(CalendarInfo Local, RemoteCalendar Server)>> BindCalendarsAsync(Account account, IReadOnlyList<RemoteCalendar> remote, CancellationToken cancellationToken)
    {
        var all = await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false);
        var mine = all.Where(c => c.AccountId == account.Id).ToList();
        var result = new List<(CalendarInfo, RemoteCalendar)>();
        var unbound = mine.FirstOrDefault(c => !c.IsRemote);
        foreach (var server in remote)
        {
            var local = mine.FirstOrDefault(c => c.RemoteUrl is { } url && Same(url, server.Url));
            if (local is null && unbound is not null && !server.IsReadOnly)
            {
                local = await _store.SaveCalendarAsync(unbound with { Name = server.Name, Source = SourceOf(server.Url), RemoteUrl = server.Url, RemoteTag = null }, cancellationToken).ConfigureAwait(false);
                await _sync.QueueAllAsync(local.Id, cancellationToken).ConfigureAwait(false);
                unbound = null;
                LogBound(account.Id);
            }
            else if (local is null)
            {
                local = await _store.SaveCalendarAsync(
                    new CalendarInfo(default, account.Id, server.Name, SourceOf(server.Url)) { RemoteUrl = server.Url, IsReadOnly = server.IsReadOnly, Color = CalendarInfo.ColorSlot(all.Count + result.Count) },
                    cancellationToken).ConfigureAwait(false);
            }
            else if (local.Name != server.Name || local.IsReadOnly != server.IsReadOnly)
            {
                local = await _store.SaveCalendarAsync(local with { Name = server.Name, IsReadOnly = server.IsReadOnly }, cancellationToken).ConfigureAwait(false);
            }

            result.Add((local, server));
        }

        foreach (var gone in mine.Where(c => c.RemoteUrl is { } url && !remote.Any(r => Same(r.Url, url))))
        {
            if ((await _sync.PendingChangesAsync(gone.Id, cancellationToken).ConfigureAwait(false)).Count == 0)
            {
                await _store.DeleteCalendarAsync(gone.Id, cancellationToken).ConfigureAwait(false);
            }
        }

        return result;
    }

    private async Task<(int Downloaded, int Uploaded, int Conflicts)> SyncCalendarAsync(CalendarInfo calendar, RemoteCalendar server, Accounts.MailCredentials login, CancellationToken cancellationToken)
    {
        int uploaded = 0, conflicts = 0;
        foreach (var change in await _sync.PendingChangesAsync(calendar.Id, cancellationToken).ConfigureAwait(false))
        {
            if (calendar.IsReadOnly || server.IsReadOnly)
            {
                await _sync.RemoveChangeAsync(change.Id, cancellationToken).ConfigureAwait(false);
                conflicts++;
                continue;
            }

            var family = await _store.ListByUidAsync(calendar.Id, change.Uid, cancellationToken).ConfigureAwait(false);
            try
            {
                if (change.Deleted || family.Count == 0)
                {
                    if (change.Href is { } gone)
                    {
                        await _server.DeleteAsync(new Uri(gone), change.ETag, login, cancellationToken).ConfigureAwait(false);
                        uploaded++;
                    }
                }
                else
                {
                    var known = await _sync.ObjectOfAsync(calendar.Id, change.Uid, cancellationToken).ConfigureAwait(false);
                    var href = known is { } found ? new Uri(found.Href) : new Uri(server.Url, ObjectName(change.Uid));
                    var written = await _server.PutAsync(href, _codec.Write(ItipMethod.Store, family), known?.ETag, login, cancellationToken).ConfigureAwait(false);
                    var uid = change.Uid;
                    if (written.Uid is { Length: > 0 } serverUid && !string.Equals(serverUid, uid, StringComparison.Ordinal))
                    {
                        // Created on Microsoft Graph: the event takes the server's UID, or it would come back as another one.
                        await _sync.RenameUidAsync(calendar.Id, uid, serverUid, cancellationToken).ConfigureAwait(false);
                        uid = serverUid;
                        _events.NotifyChanged();
                    }

                    await _sync.SetObjectAsync(calendar.Id, uid, (written.Href ?? href).AbsoluteUri, written.ETag ?? string.Empty, cancellationToken).ConfigureAwait(false);
                    uploaded++;
                }
            }
            catch (CalendarServerException ex) when (ex.Problem is CalendarServerProblem.Conflict or CalendarServerProblem.NotFound)
            {
                // Changed or removed on the server meanwhile: the server's version wins, downloaded below.
                conflicts++;
                LogConflict(calendar.Id.Value);
                if (await _sync.ObjectOfAsync(calendar.Id, change.Uid, cancellationToken).ConfigureAwait(false) is { } stale)
                {
                    await _sync.SetObjectAsync(calendar.Id, change.Uid, stale.Href, string.Empty, cancellationToken).ConfigureAwait(false);
                }
            }

            await _sync.RemoveChangeAsync(change.Id, cancellationToken).ConfigureAwait(false);
        }

        if (server.Tag is not null && server.Tag == calendar.RemoteTag && uploaded == 0 && conflicts == 0)
        {
            return (0, 0, 0);
        }

        var objects = await _server.ListObjectsAsync(server.Url, login, cancellationToken).ConfigureAwait(false);
        var local = await _sync.ObjectTagsAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        var changed = objects.Where(o => !local.TryGetValue(o.Href.AbsoluteUri, out var tag) || tag != o.ETag).ToList();
        var downloaded = 0;
        foreach (var batch in changed.Chunk(BatchSize))
        {
            foreach (var item in await _server.GetObjectsAsync(server.Url, [.. batch.Select(o => o.Href)], login, cancellationToken).ConfigureAwait(false))
            {
                if (item.Data is { } data && _codec.Read(data, calendar.Id) is { } parsed)
                {
                    await _sync.ReplaceObjectAsync(calendar.Id, item.Href.AbsoluteUri, item.ETag, parsed.Events, cancellationToken).ConfigureAwait(false);
                    downloaded++;
                }
            }
        }

        var present = objects.Select(o => o.Href.AbsoluteUri).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in local.Keys.Where(h => !present.Contains(h)))
        {
            await _sync.DeleteObjectAsync(calendar.Id, gone, cancellationToken).ConfigureAwait(false);
            downloaded++;
        }

        // After writing, the tag read before is out of date: the next pass compares the ETags again.
        await _store.SaveCalendarAsync(calendar with { RemoteTag = uploaded + conflicts == 0 ? server.Tag : null }, cancellationToken).ConfigureAwait(false);
        return (downloaded, uploaded, conflicts);
    }

    /// <summary>Name of a new object on the server: its UID, made safe for a URL.</summary>
    internal static string ObjectName(string uid)
    {
        var safe = new string([.. uid.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]);
        return $"{(safe.Length > 120 ? safe[..120] : safe)}.ics";
    }

    /// <summary>Who holds a server calendar: Microsoft (Graph, which sends invitations itself), Google, or another CalDAV server.</summary>
    internal static CalendarSource SourceOf(Uri url) => url.Host.ToLowerInvariant() switch
    {
        "graph.microsoft.com" => CalendarSource.Microsoft,
        "apidata.googleusercontent.com" => CalendarSource.Google,
        _ => CalendarSource.CalDav,
    };

    private static bool Same(Uri a, Uri b) => string.Equals(a.AbsoluteUri.TrimEnd('/'), b.AbsoluteUri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar server of account {AccountId}: {State} ({Host})")]
    private partial void LogDiscovered(AccountId accountId, CalendarServerState state, string? host);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar of this computer of account {AccountId} now kept on its server")]
    private partial void LogBound(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendars of account {AccountId} synchronized: {Calendars} calendars, {Downloaded} downloaded, {Uploaded} sent, {Conflicts} conflicts")]
    private partial void LogSynchronized(AccountId accountId, int calendars, int downloaded, int uploaded, int conflicts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar change refused by the server (changed there meanwhile) in calendar {CalendarId}: the server's version is kept")]
    private partial void LogConflict(long calendarId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar synchronization of account {AccountId} failed: {Problem}; next attempt in {Minutes} min, or with another login")]
    private partial void LogPutOff(AccountId accountId, CalendarServerProblem problem, string minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar synchronization of account {AccountId} failed: {Problem}")]
    private partial void LogFailed(AccountId accountId, CalendarServerProblem problem);
}
