// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

/// <summary>The connection of an existing account: tested first, saved only after both servers accepted it.</summary>
public sealed class EditAccountConnectionTests
{
    private const string Pin = "AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12";

    private static readonly Account Saved = Account.Create(
        new ManualAccountSettings(
            "Ada",
            "ada@example.org",
            "ada",
            new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect, Pin),
            new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
        DateTimeOffset.UtcNow);

    private static (EditAccountConnection Edit, MemoryAccounts Accounts, MemoryVault Vault, RecordingProbe Probe) Create(ProbeOutcome outcome, Account? account = null, string? storedPassword = "stored")
    {
        var accounts = new MemoryAccounts();
        accounts.Items.Add(account ?? Saved);
        var vault = new MemoryVault();
        if (storedPassword is not null)
        {
            vault.Items[new SecretKey((account ?? Saved).Id, SecretPurpose.Password)] = storedPassword;
        }

        var probe = new RecordingProbe(outcome);
        var test = new TestAccountConnection(probe, NullLogger<TestAccountConnection>.Instance);
        return (new EditAccountConnection(accounts, vault, TestCredentials.For(vault), test, NullLogger<EditAccountConnection>.Instance), accounts, vault, probe);
    }

    [Fact]
    public async Task A_test_uses_the_stored_password_unless_a_new_one_is_given()
    {
        var ct = TestContext.Current.CancellationToken;
        var (edit, _, _, probe) = Create(ProbeOutcome.Success);

        Assert.Equal(ConnectionCheckStatus.Succeeded, (await edit.TestAsync(Saved.Id, ct)).Status);
        Assert.Equal("stored", probe.Passwords.Last());

        Assert.True((await edit.TestAsync(Saved.Id, ct, password: "typed")).Succeeded);
        Assert.Equal("typed", probe.Passwords.Last());
    }

    [Fact]
    public async Task Without_a_stored_password_the_test_asks_for_one()
    {
        var (edit, _, _, probe) = Create(ProbeOutcome.Success, storedPassword: null);
        var check = await edit.TestAsync(Saved.Id, TestContext.Current.CancellationToken);
        Assert.Equal(ConnectionCheckStatus.MissingPassword, check.Status);
        Assert.Empty(probe.Passwords);
    }

    [Fact]
    public async Task Servers_refused_by_the_test_are_not_saved()
    {
        var (edit, accounts, vault, _) = Create(ProbeOutcome.AuthenticationFailed);
        var check = await edit.SaveAsync(
            Saved.Id,
            "ada2",
            new ServerEndpoint("mail.example.net", 993, TransportSecurity.SslOnConnect),
            new ServerEndpoint("mail.example.net", 587, TransportSecurity.StartTls),
            "new-password",
            TestContext.Current.CancellationToken);

        Assert.Equal(ConnectionCheckStatus.Failed, check.Status);
        Assert.Equal(ProbeOutcome.AuthenticationFailed, check.Report!.Incoming!.Outcome);
        Assert.Equal(Saved, accounts.Items.Single());
        Assert.Equal("stored", vault.Items[new SecretKey(Saved.Id, SecretPurpose.Password)]);
    }

    [Fact]
    public async Task Invalid_servers_are_reported_without_any_connection()
    {
        var (edit, accounts, _, probe) = Create(ProbeOutcome.Success);
        var check = await edit.SaveAsync(
            Saved.Id,
            "ada",
            new ServerEndpoint("not a host", 0, TransportSecurity.SslOnConnect),
            Saved.Outgoing,
            null,
            TestContext.Current.CancellationToken);

        Assert.Equal(ConnectionCheckStatus.Invalid, check.Status);
        Assert.Contains(check.Report!.ValidationErrors, e => e.Role == ServerRole.Incoming && e.Field == AccountField.Host);
        Assert.Empty(probe.Passwords);
        Assert.Equal(Saved, accounts.Items.Single());
    }

    [Fact]
    public async Task A_new_password_is_put_back_when_the_servers_cannot_be_saved()
    {
        var ct = TestContext.Current.CancellationToken;
        var (edit, accounts, vault, _) = Create(ProbeOutcome.Success);
        accounts.FailOnUpdate = true;

        await Assert.ThrowsAsync<IOException>(() => edit.SaveAsync(
            Saved.Id,
            "ada2",
            new ServerEndpoint("imap.example.net", 993, TransportSecurity.SslOnConnect),
            Saved.Outgoing,
            "new-password",
            ct));

        Assert.Equal("stored", vault.Items[new SecretKey(Saved.Id, SecretPurpose.Password)]);
        Assert.Equal("ada", accounts.Items.Single().UserName);
    }

    [Fact]
    public async Task Tested_servers_and_password_are_saved_and_a_trusted_certificate_stays_while_the_server_is_the_same()
    {
        var ct = TestContext.Current.CancellationToken;
        var (edit, accounts, vault, _) = Create(ProbeOutcome.Success);

        var check = await edit.SaveAsync(
            Saved.Id,
            "ada2",
            new ServerEndpoint("IMAP.example.org", 993, TransportSecurity.SslOnConnect),
            new ServerEndpoint("smtp.example.net", 587, TransportSecurity.StartTls),
            "new-password",
            ct);

        Assert.True(check.Succeeded);
        var stored = accounts.Items.Single();
        Assert.Equal("ada2", stored.UserName);
        Assert.Equal(Pin, stored.Incoming.PinnedCertificateSha256);
        Assert.Equal(new ServerEndpoint("smtp.example.net", 587, TransportSecurity.StartTls), stored.Outgoing);
        Assert.Equal("new-password", vault.Items[new SecretKey(Saved.Id, SecretPurpose.Password)]);

        // Another incoming server: the certificate trusted for the old one is dropped.
        await edit.SaveAsync(Saved.Id, "ada2", new ServerEndpoint("imap.example.net", 993, TransportSecurity.SslOnConnect), stored.Outgoing, null, ct);
        Assert.Null(accounts.Items.Single().Incoming.PinnedCertificateSha256);
        Assert.Equal("new-password", vault.Items[new SecretKey(Saved.Id, SecretPurpose.Password)]);
    }

    [Fact]
    public async Task Servers_of_an_account_signed_in_with_a_provider_cannot_be_changed()
    {
        var google = Account.CreateOAuth(OAuthProvider.Google, "Ada", "ada@gmail.com", DateTimeOffset.UtcNow);
        var (edit, accounts, _, _) = Create(ProbeOutcome.Success, google, storedPassword: null);
        var ct = TestContext.Current.CancellationToken;

        var check = await edit.SaveAsync(google.Id, "x", new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect), google.Outgoing, null, ct);
        Assert.Equal(ConnectionCheckStatus.NotEditable, check.Status);
        Assert.Equal(google, accounts.Items.Single());

        // No refresh token: the test asks to sign in again.
        Assert.Equal(ConnectionCheckStatus.SignInRequired, (await edit.TestAsync(google.Id, ct)).Status);
    }

    private sealed class RecordingProbe(ProbeOutcome outcome) : IMailServerProbe
    {
        public List<string> Passwords { get; } = [];

        public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken)
        {
            lock (Passwords)
            {
                Passwords.Add(credentials.Secret);
            }

            return Task.FromResult(new ProbeResult(outcome));
        }

        public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(outcome));
    }
}
