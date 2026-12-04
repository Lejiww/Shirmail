// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public enum DiscoveryStatus
{
    /// <summary>Settings found and both servers accepted the credentials.</summary>
    Verified,

    /// <summary>Servers found, but the test did not fully succeed (password refused, untrusted certificate…).</summary>
    NeedsAttention,

    /// <summary>The account signs in with Google or Microsoft in the browser.</summary>
    UseOAuth,

    /// <summary>No source gave reachable servers; the user enters the settings.</summary>
    NotFound,

    /// <summary>The address or the password is missing or invalid; see the report.</summary>
    Invalid,
}

/// <summary>
/// Outcome of <see cref="DiscoverAccountSettings"/>. <see cref="Settings"/> holds the best
/// settings found (even when the test failed) to prefill the technical form.
/// </summary>
public sealed record AccountDiscoveryResult(
    DiscoveryStatus Status,
    DiscoverySource? Source = null,
    ManualAccountSettings? Settings = null,
    ConnectionTestReport? Report = null,
    OAuthProvider? Provider = null);

/// <summary>
/// Use case: from an email address and a password, find the IMAP and SMTP servers and test them.
/// Sources, in order, stopping at the first one whose servers answer: Google/Microsoft addresses
/// and domains (OAuth), the domain's own configuration file, its SRV records, Mozilla's provider
/// database (last of the external sources: only the domain, or its mail host's domain, is sent),
/// then the usual server names of the domain. The password only goes to servers that present a
/// valid certificate for their name (the probe's TLS rules), one candidate at a time in order of
/// preference, and no further once a server answered it (accepted or refused); servers named by the
/// DNS (SRV records) or guessed from the usual names must belong to the domain. Nothing is persisted.
/// </summary>
public sealed partial class DiscoverAccountSettings
{
    private readonly IMailSettingsLookup _lookup;
    private readonly IMailServerProbe _probe;
    private readonly ILogger<DiscoverAccountSettings> _logger;

    public DiscoverAccountSettings(IMailSettingsLookup lookup, IMailServerProbe probe, ILogger<DiscoverAccountSettings> logger)
    {
        _lookup = lookup;
        _probe = probe;
        _logger = logger;
    }

    public Task<AccountDiscoveryResult> ExecuteAsync(
        string emailAddress,
        string password,
        string displayName,
        IProgress<DiscoveryStep>? progress,
        CancellationToken cancellationToken) =>
        ExecuteAsync(emailAddress, password, displayName, googleAppPassword: false, progress, cancellationToken);

    /// <summary>
    /// Same search. With <paramref name="googleAppPassword"/>, a Google account (gmail.com, or a
    /// domain hosted by Google) signs in with a Google app password on Google's servers instead of
    /// OAuth: the password is tested at once, like any other account's. Microsoft accounts always
    /// use OAuth, because Outlook.com and Microsoft 365 no longer accept passwords.
    /// </summary>
    public async Task<AccountDiscoveryResult> ExecuteAsync(
        string emailAddress,
        string password,
        string displayName,
        bool googleAppPassword,
        IProgress<DiscoveryStep>? progress,
        CancellationToken cancellationToken)
    {
        var domain = MailDomains.DomainOf(emailAddress);
        if (domain is null)
        {
            return Invalid(AccountField.EmailAddress);
        }

        var address = emailAddress.Trim();
        progress = progress is null ? null : new ChangedStepsOnly(progress);
        var credentials = (address, password, displayName);
        if (MailDomains.ProviderOfDomain(domain) is { } consumer)
        {
            return await KnownProviderAsync(consumer, googleAppPassword, credentials, progress, cancellationToken).ConfigureAwait(false);
        }

        progress?.Report(DiscoveryStep.DomainSettings);
        var mailExchanger = await _lookup.MailExchangerAsync(domain, cancellationToken).ConfigureAwait(false);
        if (MailDomains.ProviderOfMailExchanger(mailExchanger) is { } hosting)
        {
            return await KnownProviderAsync(hosting, googleAppPassword, credentials, progress, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(password))
        {
            return Invalid(AccountField.Password);
        }

        AccountDiscoveryResult? fallback = null;

        var fromDomain = await _lookup.FromDomainAsync(domain, address, cancellationToken).ConfigureAwait(false);
        var result = await TryAsync(DiscoverySource.DomainConfig, fromDomain, domain, credentials, googleAppPassword, progress, cancellationToken).ConfigureAwait(false);
        if (Decides(result, ref fallback))
        {
            return Found(result!);
        }

        progress?.Report(DiscoveryStep.DomainSettings);
        var services = await _lookup.FromServiceRecordsAsync(domain, cancellationToken).ConfigureAwait(false);
        result = await TryAsync(DiscoverySource.ServiceRecords, services, domain, credentials, googleAppPassword, progress, cancellationToken).ConfigureAwait(false);
        if (Decides(result, ref fallback))
        {
            return Found(result!);
        }

        var databaseDomains = new[] { domain, MailDomains.RegisteredDomain(mailExchanger) }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var databaseDomain in databaseDomains)
        {
            progress?.Report(DiscoveryStep.ProviderDatabase);
            var fromDatabase = await _lookup.FromProviderDatabaseAsync(databaseDomain, address, cancellationToken).ConfigureAwait(false);
            result = await TryAsync(DiscoverySource.ProviderDatabase, fromDatabase, domain, credentials, googleAppPassword, progress, cancellationToken).ConfigureAwait(false);
            if (Decides(result, ref fallback))
            {
                return Found(result!);
            }
        }

        progress?.Report(DiscoveryStep.CommonNames);
        result = await TryAsync(DiscoverySource.CommonNames, MailDomains.CommonNames(domain), domain, credentials, googleAppPassword, progress, cancellationToken).ConfigureAwait(false);
        if (Decides(result, ref fallback))
        {
            return Found(result!);
        }

        LogNotFound();
        return fallback is null
            ? new AccountDiscoveryResult(DiscoveryStatus.NotFound)
            : fallback with { Status = DiscoveryStatus.NotFound };
    }

    private async Task<AccountDiscoveryResult?> TryAsync(
        DiscoverySource source,
        MailServerConfig? config,
        string? domain,
        (string Address, string Password, string DisplayName) account,
        bool googleAppPassword,
        IProgress<DiscoveryStep>? progress,
        CancellationToken cancellationToken)
    {
        if (config is not null && domain is not null && source is DiscoverySource.ServiceRecords or DiscoverySource.CommonNames)
        {
            // Names nobody vouches for (unsigned DNS, guesses): only the domain's own servers get the password.
            config = config with
            {
                Incoming = [.. config.Incoming.Where(e => MailDomains.IsWithin(e.Host, domain))],
                Outgoing = [.. config.Outgoing.Where(e => MailDomains.IsWithin(e.Host, domain))],
            };
        }

        if (config is not { Incoming.Count: > 0, Outgoing.Count: > 0 })
        {
            return null;
        }

        if (config.Incoming.Select(e => MailDomains.ProviderOfServer(e.Host)).FirstOrDefault(p => p is not null) is { } provider
            && !UsesAppPassword(provider, googleAppPassword))
        {
            return OAuth(provider) with { Source = source };
        }

        progress?.Report(DiscoveryStep.TestingServers);
        var userName = string.IsNullOrWhiteSpace(config.UserName) ? account.Address : config.UserName.Trim();
        var credentials = new MailCredentials(userName, account.Password);
        var incoming = PickAsync(config.Incoming, endpoint => _probe.ProbeImapAsync(endpoint, credentials, cancellationToken));
        var outgoing = PickAsync(config.Outgoing, endpoint => _probe.ProbeSmtpAsync(endpoint, credentials, cancellationToken));
        await Task.WhenAll(incoming, outgoing).ConfigureAwait(false);

        var (inEndpoint, inResult) = await incoming.ConfigureAwait(false);
        var (outEndpoint, outResult) = await outgoing.ConfigureAwait(false);
        var settings = new ManualAccountSettings(account.DisplayName.Trim(), account.Address, userName, inEndpoint, outEndpoint);
        var report = new ConnectionTestReport([], inResult, outResult);
        var status = !Answered(inResult) ? DiscoveryStatus.NotFound
            : report.Succeeded ? DiscoveryStatus.Verified
            : DiscoveryStatus.NeedsAttention;
        LogTried(source, inResult.Outcome, outResult.Outcome);
        return new AccountDiscoveryResult(status, source, settings, report);
    }

    /// <summary>
    /// Tests the candidates of one server one after the other, in order of preference, and stops at the
    /// first one that answered the sign-in (accepted or refused it): the password never goes to the
    /// others. Keeps the best answer, earlier candidates winning ties: a success, then a refused password
    /// (the server is right), then an untrusted certificate (the password was not sent), else the first
    /// candidate with its failure.
    /// </summary>
    private static async Task<(ServerEndpoint Endpoint, ProbeResult Result)> PickAsync(
        IReadOnlyList<ServerEndpoint> candidates,
        Func<ServerEndpoint, Task<ProbeResult>> probe)
    {
        var best = 0;
        ProbeResult? bestResult = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            var result = await probe(candidates[i]).ConfigureAwait(false);
            if (bestResult is null || Rank(result.Outcome) < Rank(bestResult.Outcome))
            {
                (best, bestResult) = (i, result);
            }

            if (result.Outcome is ProbeOutcome.Success or ProbeOutcome.AuthenticationFailed)
            {
                break;
            }
        }

        return (candidates[best], bestResult!);

        static int Rank(ProbeOutcome outcome) => outcome switch
        {
            ProbeOutcome.Success => 0,
            ProbeOutcome.AuthenticationFailed => 1,
            ProbeOutcome.CertificateRejected => 2,
            _ => 3,
        };
    }

    /// <summary>A server answered (even with a refusal): the source is right.</summary>
    private static bool Answered(ProbeResult result) =>
        result.Outcome is ProbeOutcome.Success or ProbeOutcome.AuthenticationFailed or ProbeOutcome.CertificateRejected;

    private static bool Decides(AccountDiscoveryResult? result, ref AccountDiscoveryResult? fallback)
    {
        if (result is null)
        {
            return false;
        }

        if (result.Status != DiscoveryStatus.NotFound)
        {
            return true;
        }

        fallback ??= result;
        return false;
    }

    private AccountDiscoveryResult Found(AccountDiscoveryResult result)
    {
        LogFound(result.Source, result.Status);
        return result;
    }

    private static bool UsesAppPassword(OAuthProvider provider, bool googleAppPassword) =>
        googleAppPassword && provider == OAuthProvider.Google;

    /// <summary>A Google or Microsoft account: OAuth, or Google's own servers tested with an app password.</summary>
    private async Task<AccountDiscoveryResult> KnownProviderAsync(
        OAuthProvider provider,
        bool googleAppPassword,
        (string Address, string Password, string DisplayName) account,
        IProgress<DiscoveryStep>? progress,
        CancellationToken cancellationToken)
    {
        if (!UsesAppPassword(provider, googleAppPassword))
        {
            return OAuth(provider);
        }

        if (string.IsNullOrEmpty(account.Password))
        {
            return Invalid(AccountField.Password);
        }

        var servers = new MailServerConfig([OAuthProviderServers.Incoming(provider)], [OAuthProviderServers.Outgoing(provider)]);
        var result = await TryAsync(DiscoverySource.KnownProvider, servers, null, account, googleAppPassword, progress, cancellationToken).ConfigureAwait(false);
        return Found(result!);
    }

    private AccountDiscoveryResult OAuth(OAuthProvider provider)
    {
        LogOAuth(provider);
        return new AccountDiscoveryResult(DiscoveryStatus.UseOAuth, DiscoverySource.KnownProvider, Provider: provider);
    }

    private static AccountDiscoveryResult Invalid(AccountField field) => new(
        DiscoveryStatus.Invalid,
        Report: ConnectionTestReport.Invalid([new AccountValidationError(ServerRole.Account, field)]));

    [LoggerMessage(Level = LogLevel.Information, Message = "Account discovery: {Source} tried, incoming={Incoming}, outgoing={Outgoing}")]
    private partial void LogTried(DiscoverySource source, ProbeOutcome incoming, ProbeOutcome outgoing);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account discovery finished: {Status} from {Source}")]
    private partial void LogFound(DiscoverySource? source, DiscoveryStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account discovery: {Provider} account, OAuth sign-in")]
    private partial void LogOAuth(OAuthProvider provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account discovery found no reachable server")]
    private partial void LogNotFound();

    /// <summary>Passes a step on only when it differs from the previous one: no flicker of the same text.</summary>
    private sealed class ChangedStepsOnly(IProgress<DiscoveryStep> inner) : IProgress<DiscoveryStep>
    {
        private DiscoveryStep? _last;

        public void Report(DiscoveryStep value)
        {
            if (_last != value)
            {
                _last = value;
                inner.Report(value);
            }
        }
    }
}