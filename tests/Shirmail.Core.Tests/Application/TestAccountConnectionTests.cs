// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

public sealed class TestAccountConnectionTests
{
    private static readonly ManualAccountSettings Settings = new(
        "Ada",
        "ada@example.org",
        "ada",
        new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
        new ServerEndpoint("smtp.example.org", 587, TransportSecurity.StartTls));

    [Fact]
    public async Task Both_servers_are_probed_with_the_same_credentials()
    {
        var probe = new FakeProbe(ProbeOutcome.Success, ProbeOutcome.Success);
        var report = await new TestAccountConnection(probe, NullLogger<TestAccountConnection>.Instance)
            .ExecuteAsync(Settings, "s3cret", TestContext.Current.CancellationToken);

        Assert.True(report.Succeeded);
        Assert.Equal(Settings.Incoming, probe.ImapEndpoint);
        Assert.Equal(Settings.Outgoing, probe.SmtpEndpoint);
        Assert.Equal("ada", probe.Credentials!.UserName);
        Assert.Equal("s3cret", probe.Credentials.Secret);
    }

    [Fact]
    public async Task Failure_of_one_server_is_reported_without_hiding_the_other()
    {
        var probe = new FakeProbe(ProbeOutcome.Success, ProbeOutcome.AuthenticationFailed);
        var report = await new TestAccountConnection(probe, NullLogger<TestAccountConnection>.Instance)
            .ExecuteAsync(Settings, "pw", TestContext.Current.CancellationToken);

        Assert.False(report.Succeeded);
        Assert.Equal(ProbeOutcome.Success, report.Incoming!.Outcome);
        Assert.Equal(ProbeOutcome.AuthenticationFailed, report.Outgoing!.Outcome);
    }

    [Fact]
    public async Task Invalid_settings_never_reach_the_network()
    {
        var probe = new FakeProbe(ProbeOutcome.Success, ProbeOutcome.Success);
        var report = await new TestAccountConnection(probe, NullLogger<TestAccountConnection>.Instance)
            .ExecuteAsync(Settings with { EmailAddress = "nope" }, string.Empty, TestContext.Current.CancellationToken);

        Assert.False(report.IsValid);
        Assert.Contains(new AccountValidationError(ServerRole.Account, AccountField.Password), report.ValidationErrors);
        Assert.Contains(new AccountValidationError(ServerRole.Account, AccountField.EmailAddress), report.ValidationErrors);
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task Cancellation_propagates()
    {
        using var cts = new CancellationTokenSource();
        var probe = new FakeProbe(ProbeOutcome.Success, ProbeOutcome.Success) { Delay = TimeSpan.FromSeconds(30) };
        var task = new TestAccountConnection(probe, NullLogger<TestAccountConnection>.Instance).ExecuteAsync(Settings, "pw", cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public void Credentials_never_print_the_password()
    {
        var credentials = new MailCredentials("ada", "s3cret");
        Assert.DoesNotContain("s3cret", credentials.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("ada", credentials.ToString(), StringComparison.Ordinal);
    }

    private sealed class FakeProbe(ProbeOutcome imap, ProbeOutcome smtp) : IMailServerProbe
    {
        private int _calls;

        public TimeSpan Delay { get; init; }

        public int Calls => _calls;

        public ServerEndpoint? ImapEndpoint { get; private set; }

        public ServerEndpoint? SmtpEndpoint { get; private set; }

        public MailCredentials? Credentials { get; private set; }

        public async Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            ImapEndpoint = endpoint;
            Credentials = credentials;
            await Task.Delay(Delay, cancellationToken);
            return imap;
        }

        public async Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            SmtpEndpoint = endpoint;
            await Task.Delay(Delay, cancellationToken);
            return smtp;
        }
    }
}
