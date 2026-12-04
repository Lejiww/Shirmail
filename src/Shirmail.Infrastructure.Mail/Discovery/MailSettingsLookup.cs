// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net.Sockets;
using DnsClient;
using DnsClient.Protocol;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Mail.Discovery;

/// <summary>
/// <see cref="IMailSettingsLookup"/> over HTTPS (autoconfig files) and DNS (SRV, MX).
/// Every request has its own short timeout so an unresponsive domain cannot stall the dialog.
/// </summary>
public sealed partial class MailSettingsLookup : IMailSettingsLookup
{
    /// <summary>Mozilla's provider database (ISPDB), the one Thunderbird uses.</summary>
    public const string ProviderDatabaseUrl = "https://autoconfig.thunderbird.net/v1.1/";

    private readonly HttpClient _http;
    private readonly ILookupClient _dns;
    private readonly ILogger<MailSettingsLookup> _logger;
    private readonly TimeSpan _requestTimeout;

    public MailSettingsLookup(HttpClient http, ILookupClient dns, ILogger<MailSettingsLookup> logger, TimeSpan? requestTimeout = null)
    {
        _http = http;
        _dns = dns;
        _logger = logger;
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(8);
    }

    /// <summary>The resolver used in production: system name servers, short timeout, cached answers.</summary>
    public static ILookupClient CreateResolver() => new LookupClient(new LookupClientOptions
    {
        Timeout = TimeSpan.FromSeconds(3),
        Retries = 1,
        UseCache = true,
        ThrowDnsErrors = false,
    });

    public async Task<MailServerConfig?> FromDomainAsync(string domain, string emailAddress, CancellationToken cancellationToken)
    {
        // HTTPS only: a configuration fetched in clear text could send the password to anyone.
        return await FetchAsync(new Uri($"https://autoconfig.{domain}/mail/config-v1.1.xml"), "domain", emailAddress, cancellationToken).ConfigureAwait(false)
            ?? await FetchAsync(new Uri($"https://{domain}/.well-known/autoconfig/mail/config-v1.1.xml"), "well-known", emailAddress, cancellationToken).ConfigureAwait(false);
    }

    public Task<MailServerConfig?> FromProviderDatabaseAsync(string domain, string emailAddress, CancellationToken cancellationToken) =>
        FetchAsync(new Uri(ProviderDatabaseUrl + Uri.EscapeDataString(domain)), "ispdb", emailAddress, cancellationToken);

    public async Task<MailServerConfig?> FromServiceRecordsAsync(string domain, CancellationToken cancellationToken)
    {
        var imaps = ServiceAsync($"_imaps._tcp.{domain}", TransportSecurity.SslOnConnect, domain, cancellationToken);
        var imap = ServiceAsync($"_imap._tcp.{domain}", TransportSecurity.StartTls, domain, cancellationToken);
        var submissions = ServiceAsync($"_submissions._tcp.{domain}", TransportSecurity.SslOnConnect, domain, cancellationToken);
        var submission = ServiceAsync($"_submission._tcp.{domain}", TransportSecurity.StartTls, domain, cancellationToken);
        await Task.WhenAll(imaps, imap, submissions, submission).ConfigureAwait(false);

        var incoming = (await imaps.ConfigureAwait(false)).Concat(await imap.ConfigureAwait(false)).ToList();
        var outgoing = (await submissions.ConfigureAwait(false)).Concat(await submission.ConfigureAwait(false)).ToList();
        return incoming.Count > 0 && outgoing.Count > 0 ? new MailServerConfig(incoming, outgoing) : null;
    }

    public async Task<string?> MailExchangerAsync(string domain, CancellationToken cancellationToken)
    {
        var answers = await QueryAsync(domain, QueryType.MX, cancellationToken).ConfigureAwait(false);
        return answers.MxRecords()
            .OrderBy(r => r.Preference)
            .Select(r => r.Exchange.Value.TrimEnd('.'))
            .FirstOrDefault(host => host.Length > 0);
    }

    private async Task<IReadOnlyList<ServerEndpoint>> ServiceAsync(string name, TransportSecurity security, string domain, CancellationToken cancellationToken)
    {
        var answers = await QueryAsync(name, QueryType.SRV, cancellationToken).ConfigureAwait(false);
        return answers.SrvRecords()
            .OrderBy(r => r.Priority).ThenByDescending(r => r.Weight)
            .Select(r => (Host: r.Target.Value.TrimEnd('.'), r.Port))
            // "." means the service is not offered. A target outside the domain is ignored: DNS is not
            // authenticated, and a forged record must not send the password to a foreign server.
            .Where(r => r.Host.Length > 0 && r.Port > 0 && MailDomains.IsWithin(r.Host, domain))
            .Select(r => new ServerEndpoint(r.Host, r.Port, security))
            .ToList();
    }

    private async Task<IReadOnlyList<DnsResourceRecord>> QueryAsync(string name, QueryType type, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _dns.QueryAsync(name, type, QueryClass.IN, cancellationToken).ConfigureAwait(false);
            return response.HasError ? [] : response.Answers;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is DnsResponseException or SocketException or OperationCanceledException or TimeoutException or ArgumentException)
        {
            LogDnsFailed(type, ex.GetType().Name);
            return [];
        }
    }

    private async Task<MailServerConfig?> FetchAsync(Uri uri, string source, string emailAddress, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            {
                LogFetchMissed(source, (int)response.StatusCode);
                return null;
            }

            if (response.Content.Headers.ContentLength > AutoconfigParser.MaxCharacters)
            {
                return null;
            }

            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream);
            var text = await ReadLimitedAsync(reader, timeout.Token).ConfigureAwait(false);
            var config = text is null ? null : AutoconfigParser.Parse(new StringReader(text), emailAddress);
            LogFetched(source, config is not null);
            return config;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            LogFetchFailed(source, ex.GetType().Name);
            return null;
        }
    }

    private static async Task<string?> ReadLimitedAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var buffer = new char[AutoconfigParser.MaxCharacters + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await reader.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        return total > AutoconfigParser.MaxCharacters ? null : new string(buffer, 0, total);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Autoconfig ({Source}) not available: HTTP {Status}")]
    private partial void LogFetchMissed(string source, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Autoconfig ({Source}) unreachable: {Error}")]
    private partial void LogFetchFailed(string source, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Autoconfig ({Source}) fetched, usable={Usable}")]
    private partial void LogFetched(string source, bool usable);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DNS {Type} lookup failed: {Error}")]
    private partial void LogDnsFailed(QueryType type, string error);
}
