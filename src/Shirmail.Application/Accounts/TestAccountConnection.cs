// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>
/// Use case: validate manual settings, then check the incoming (IMAP) and outgoing (SMTP)
/// servers in parallel. Nothing is persisted.
/// </summary>
public sealed partial class TestAccountConnection
{
    private readonly IMailServerProbe _probe;
    private readonly ILogger<TestAccountConnection> _logger;

    public TestAccountConnection(IMailServerProbe probe, ILogger<TestAccountConnection> logger)
    {
        _probe = probe;
        _logger = logger;
    }

    public async Task<ConnectionTestReport> ExecuteAsync(
        ManualAccountSettings settings,
        string password,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var errors = settings.Validate().ToList();
        if (string.IsNullOrEmpty(password))
        {
            errors.Add(new AccountValidationError(ServerRole.Account, AccountField.Password));
        }

        if (errors.Count > 0)
        {
            return ConnectionTestReport.Invalid(errors);
        }

        return await ProbeAsync(settings, new MailCredentials(settings.UserName, password), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks both servers of an OAuth account with an access token.</summary>
    public async Task<ConnectionTestReport> ExecuteAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(credentials);
        return await ProbeAsync(account.ToSettings(), credentials, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ConnectionTestReport> ProbeAsync(ManualAccountSettings settings, MailCredentials credentials, CancellationToken cancellationToken)
    {
        var incoming = _probe.ProbeImapAsync(settings.Incoming, credentials, cancellationToken);
        var outgoing = _probe.ProbeSmtpAsync(settings.Outgoing, credentials, cancellationToken);
        await Task.WhenAll(incoming, outgoing).ConfigureAwait(false);

        var report = new ConnectionTestReport([], await incoming.ConfigureAwait(false), await outgoing.ConfigureAwait(false));
        LogResult(report.Incoming!.Outcome, report.Outgoing!.Outcome);
        return report;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account connection test finished: incoming={Incoming}, outgoing={Outgoing}")]
    private partial void LogResult(ProbeOutcome incoming, ProbeOutcome outgoing);
}
