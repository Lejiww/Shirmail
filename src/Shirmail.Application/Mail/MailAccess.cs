// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Mail;

/// <summary>
/// Opens an authenticated IMAP session for an account (password or OAuth access token), runs an
/// operation and maps every expected failure to a <see cref="SyncReport"/>. An OAuth access token
/// rejected by the server is renewed once before giving up.
/// </summary>
public sealed partial class MailAccess : IAsyncDisposable, IDisposable
{
    /// <summary>
    /// Authenticated connections kept per account between operations: one more than the most
    /// simultaneous downloads ahead, so that the message the user opens finds one free.
    /// </summary>
    public const int MaxIdleSessions = Preferences.UserPreferences.MaxDownloadAheadParallelism + 1;

    /// <summary>
    /// An unused connection older than this is closed rather than reused. Longer than the interval between two
    /// checks of the mail, so that each check reuses the connections of the last one instead of opening new ones
    /// (TLS, certificate checks and sign-in for each: the main cost of a check on a phone), and shorter than the
    /// 30 minutes after which a server may sign out an idle client (RFC 3501). A kept connection still answers
    /// NOOP before it is used.
    /// </summary>
    public static readonly TimeSpan MaxIdleTime = TimeSpan.FromMinutes(25);

    /// <summary>A connection used this recently is trusted without asking the server first (NOOP).</summary>
    public static readonly TimeSpan TrustedIdleTime = TimeSpan.FromSeconds(15);

    /// <summary>Waiting for the server is never cut shorter than this by the end of a sign-in, whatever the lifetime of its token.</summary>
    public static readonly TimeSpan ShortestListening = TimeSpan.FromSeconds(30);

    private readonly IAccountRepository _accounts;
    private readonly AccountCredentials _credentials;
    private readonly IImapSessionFactory _sessions;
    private readonly ILogger<MailAccess> _logger;
    private readonly TimeProvider _time;
    private readonly MailPace _pace;

    // Pieces of work in progress that use several connections in a row (BeginWork).
    private int _working;

    // Opening a connection (TLS, certificate checks, sign-in) takes from one to several seconds: a
    // healthy connection goes back here after each operation and is reused once it answers NOOP. With OAuth, it is
    // worth what the access token it signed in with is worth: past its expiry, the server still answers NOOP but
    // refuses everything else. The token is kept with it, and a connection is only reused with that same token.
    private readonly ConcurrentDictionary<AccountId, ConcurrentStack<Idle>> _idle = new();

    /// <summary>An unused connection; <paramref name="AccessToken"/>: the one it signed in with, null for a password.</summary>
    private sealed record Idle(IImapSession Session, DateTimeOffset Returned, string? AccessToken)
    {
        public override string ToString() => "Idle(***)";
    }

    // Ends with the network the connections were made on.
    private CancellationTokenSource _network = new();

    // Once disposed, a connection handed back is closed instead of kept.
    private volatile bool _disposed;

    public MailAccess(IAccountRepository accounts, AccountCredentials credentials, IImapSessionFactory sessions, ILogger<MailAccess> logger, TimeProvider? time = null, MailPace? pace = null)
    {
        _accounts = accounts;
        _credentials = credentials;
        _sessions = sessions;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _pace = pace ?? new MailPace();

        // Never on the thread that says so, which may be the interface.
        _pace.Changed += (_, _) => _ = Task.Run(CloseUnneededAsync);
    }

    /// <summary>
    /// How many unused connections each account keeps. Out of sight, one serves every check. When nothing listens, a
    /// connection left open would be written to by its server for nothing: one is kept from a step of a piece of work
    /// to the next, none after it.
    /// </summary>
    private int Kept => !_pace.IsSparing ? MaxIdleSessions : _pace.Listens || Volatile.Read(ref _working) > 0 ? 1 : 0;

    /// <summary>
    /// Several operations follow each other (a check of the mail, a download): they share their connections even when
    /// none is to be kept. Disposing the result ends the work, and closes what is not needed any more.
    /// </summary>
    public IAsyncDisposable BeginWork()
    {
        Interlocked.Increment(ref _working);
        return new Work(this);
    }

    private sealed class Work(MailAccess access) : IAsyncDisposable
    {
        private int _ended;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0 && Interlocked.Decrement(ref access._working) == 0)
            {
                await access.CloseUnneededAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Closes the unused connections above <see cref="Kept"/>, the oldest first.</summary>
    private async Task CloseUnneededAsync()
    {
        var unneeded = new List<IImapSession>();
        foreach (var stack in _idle.Values)
        {
            // With the lock of ReturnAsync: none is handed back meanwhile.
            lock (stack)
            {
                var kept = new Stack<Idle>();
                var limit = Kept;
                while (stack.TryPop(out var idle))
                {
                    if (kept.Count < limit)
                    {
                        kept.Push(idle);
                    }
                    else
                    {
                        unneeded.Add(idle.Session);
                    }
                }

                foreach (var idle in kept)
                {
                    stack.Push(idle);
                }
            }
        }

        await Task.WhenAll(unneeded.Select(CloseAsync)).ConfigureAwait(false);
    }

    /// <summary>
    /// A connection kept for this account no longer answered: the network or the server let it go without a word, and
    /// perhaps the others with it. Raised on the thread of the operation that needed it.
    /// </summary>
    public event EventHandler<AccountId>? ConnectionLost;

    /// <summary>Closes the connections kept for later use; one that fails to close does not keep the others open.</summary>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        foreach (var stack in _idle.Values)
        {
            while (stack.TryPop(out var idle))
            {
                await CloseAsync(idle.Session).ConfigureAwait(false);
            }
        }
    }

    /// <summary>At exit: kept connections are dropped without waiting for the servers (their failures are logged).</summary>
    public void Dispose()
    {
        _disposed = true;
        foreach (var stack in _idle.Values)
        {
            while (stack.TryPop(out var idle))
            {
                _ = CloseAsync(idle.Session);
            }
        }
    }

    /// <summary>
    /// The device is on another network, or back on one: the kept connections belong to the former one and are dropped, and
    /// what is being read on it ends at once, as if the server could not be reached, instead of waiting for an answer that
    /// may never come.
    /// </summary>
    public void ChangeNetwork()
    {
        var former = Interlocked.Exchange(ref _network, new CancellationTokenSource());
        foreach (var stack in _idle.Values)
        {
            // With the lock of ReturnAsync: none is handed back meanwhile.
            lock (stack)
            {
                while (stack.TryPop(out var idle))
                {
                    _ = CloseAsync(idle.Session);
                }
            }
        }

        // Never on the thread of the caller, which may be the interface.
        _ = former.CancelAsync();
    }

    /// <summary>Closes a connection; a failure is logged (its type only) and never thrown.</summary>
    private async Task CloseAsync(IImapSession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogCloseFailed(ex.GetType().Name);
        }
    }

    /// <summary>A kept connection that still answers, or a new one.</summary>
    private async Task<IImapSession> TakeAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
    {
        if (_idle.TryGetValue(account.Id, out var stack))
        {
            while (stack.TryPop(out var idle))
            {
                if (idle.AccessToken != AccessTokenOf(credentials))
                {
                    // Its sign-in was renewed or replaced: it says nothing about the network, nor about the others.
                    await CloseAsync(idle.Session).ConfigureAwait(false);
                    continue;
                }

                var unused = _time.GetUtcNow() - idle.Returned;
                if (unused < TrustedIdleTime || (unused < MaxIdleTime && await AnswersAsync(idle.Session, cancellationToken).ConfigureAwait(false)))
                {
                    return idle.Session;
                }

                if (unused < MaxIdleTime)
                {
                    ConnectionLost?.Invoke(this, account.Id);
                }

                await CloseAsync(idle.Session).ConfigureAwait(false);
                if (unused >= TrustedIdleTime)
                {
                    // The others were kept as long or longer, over the same network: the network changed or the
                    // server let them go too. They are closed without waiting for each one to answer in turn.
                    while (stack.TryPop(out var older))
                    {
                        await CloseAsync(older.Session).ConfigureAwait(false);
                    }
                }
            }
        }

        return await _sessions.OpenAsync(account, credentials, cancellationToken).ConfigureAwait(false);
    }

    private static string? AccessTokenOf(MailCredentials credentials) =>
        credentials.Kind == CredentialKind.AccessToken ? credentials.Secret : null;

    /// <summary>Whether a kept connection still answers; one that fails to (broken socket, protocol error) does not.</summary>
    private static async Task<bool> AnswersAsync(IImapSession session, CancellationToken cancellationToken)
    {
        try
        {
            return await session.IsAliveAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task ReturnAsync(AccountId accountId, IImapSession session, MailCredentials credentials, CancellationTokenSource network, bool listens)
    {
        if (_disposed)
        {
            await CloseAsync(session).ConfigureAwait(false);
            return;
        }

        var stack = _idle.GetOrAdd(accountId, _ => new ConcurrentStack<Idle>());
        bool kept;
        lock (stack)
        {
            // The one that listens comes back for a moment only, to be taken again.
            kept = stack.Count < (listens && _pace.Listens ? MaxIdleSessions : Kept) && ReferenceEquals(network, Volatile.Read(ref _network));
            if (kept)
            {
                stack.Push(new Idle(session, _time.GetUtcNow(), AccessTokenOf(credentials)));
            }
        }

        if (!kept)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Forgets the connections of an account (removed, or its sign-in changed).</summary>
    public async Task ReleaseAsync(AccountId accountId)
    {
        if (_idle.TryRemove(accountId, out var stack))
        {
            while (stack.TryPop(out var idle))
            {
                await CloseAsync(idle.Session).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="operation"/> on a connection of the account. With <paramref name="endsWithNetwork"/> (reading
    /// only: what writes is never cut short), it ends when the network changes (<see cref="ChangeNetwork"/>).
    /// </summary>
    public Task<SyncReport> RunAsync(
        AccountId accountId,
        Func<Account, IImapSession, CancellationToken, Task<SyncReport>> operation,
        CancellationToken cancellationToken,
        bool endsWithNetwork = false)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return RunAsync(accountId, (account, session, _, ct) => operation(account, session, ct), endsWithNetwork, listens: false, cancellationToken);
    }

    /// <summary>
    /// Runs <paramref name="operation"/>, which waits for what the server announces and begins again as soon as it ends.
    /// It is given how long its connection stays signed in (null: no end): waiting longer, it would hear nothing.
    /// </summary>
    public Task<SyncReport> ListenAsync(
        AccountId accountId,
        Func<IImapSession, TimeSpan?, CancellationToken, Task<SyncReport>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return RunAsync(accountId, (_, session, credentials, ct) => operation(session, SignedInFor(credentials), ct), endsWithNetwork: true, listens: true, cancellationToken);
    }

    /// <summary>Until the access token is due to be renewed, which is shortly before it expires.</summary>
    private TimeSpan? SignedInFor(MailCredentials credentials)
    {
        if (credentials.ExpiresAt is not { } expiry)
        {
            return null;
        }

        var left = expiry - AccountCredentials.ExpiryMargin - _time.GetUtcNow();
        return left > ShortestListening ? left : ShortestListening;
    }

    private async Task<SyncReport> RunAsync(
        AccountId accountId,
        Func<Account, IImapSession, MailCredentials, CancellationToken, Task<SyncReport>> operation,
        bool endsWithNetwork,
        bool listens,
        CancellationToken cancellationToken)
    {
        var account = await _accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (account is null)
        {
            return new SyncReport(SyncStatus.AccountNotFound);
        }

        for (var attempt = 1; ; attempt++)
        {
            var resolved = await _credentials.GetAsync(account, cancellationToken).ConfigureAwait(false);
            if (resolved.Credentials is not { } credentials)
            {
                return new SyncReport(ToSyncStatus(resolved.Status), resolved.Status == CredentialStatus.ProviderUnreachable ? ProbeOutcome.Unreachable : null);
            }

            var network = Volatile.Read(ref _network);
            using var limited = endsWithNetwork ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, network.Token) : null;
            var token = limited?.Token ?? cancellationToken;
            try
            {
                var session = await TakeAsync(account, credentials, token).ConfigureAwait(false);
                var healthy = false;
                try
                {
                    var result = await operation(account, session, credentials, token).ConfigureAwait(false);
                    healthy = true;
                    return result;
                }
                finally
                {
                    // A connection that failed or was interrupted is never reused.
                    if (healthy && !cancellationToken.IsCancellationRequested)
                    {
                        await ReturnAsync(account.Id, session, credentials, network, listens).ConfigureAwait(false);
                    }
                    else
                    {
                        await session.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (MailServerException ex) when (ex.Outcome == ProbeOutcome.AuthenticationFailed && account.UsesOAuth && attempt == 1)
            {
                _credentials.Invalidate(account.Id);
                await ReleaseAsync(account.Id).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (endsWithNetwork && network.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return new SyncReport(SyncStatus.ServerError, ProbeOutcome.Unreachable);
            }
            catch (MailServerException ex)
            {
                LogServerError(account.Id, ex.Outcome, ex.InnerException?.GetType().Name);
                return new SyncReport(SyncStatus.ServerError, ex.Outcome);
            }
        }
    }

    internal static SyncStatus ToSyncStatus(CredentialStatus status) => status switch
    {
        CredentialStatus.MissingPassword => SyncStatus.MissingPassword,
        CredentialStatus.SecretVaultUnavailable => SyncStatus.SecretVaultUnavailable,
        CredentialStatus.ReauthorizationRequired => SyncStatus.ReauthorizationRequired,
        CredentialStatus.ProviderUnreachable => SyncStatus.ServerError,
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "A kept mail connection could not be closed: {ExceptionType}")]
    private partial void LogCloseFailed(string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mail operation for account {AccountId} failed: {Outcome} ({ExceptionType})")]
    private partial void LogServerError(AccountId accountId, ProbeOutcome outcome, string? exceptionType);
}
