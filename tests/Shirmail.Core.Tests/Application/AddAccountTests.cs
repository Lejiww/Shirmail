// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

public sealed class AddAccountTests
{
    private static readonly ManualAccountSettings Settings = new(
        "Ada",
        "ada@example.org",
        "ada",
        new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
        new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect));

    private static AddAccount Create(IMailServerProbe probe, IAccountRepository repository, ISecretVault vault) =>
        new(new TestAccountConnection(probe, NullLogger<TestAccountConnection>.Instance), repository, vault, TimeProvider.System, NullLogger<AddAccount>.Instance);

    [Fact]
    public async Task Successful_test_saves_settings_and_password_in_the_vault()
    {
        var repository = new MemoryAccounts();
        var vault = new MemoryVault();
        var result = await Create(new Probe(ProbeOutcome.Success), repository, vault).ExecuteAsync(Settings, "pw", TestContext.Current.CancellationToken);

        Assert.Equal(AddAccountStatus.Added, result.Status);
        var saved = Assert.Single(repository.Items);
        Assert.Equal("ada@example.org", saved.EmailAddress);
        Assert.Equal("pw", vault.Items[new SecretKey(saved.Id, SecretPurpose.Password)]);
    }

    [Fact]
    public async Task Failed_test_saves_nothing()
    {
        var repository = new MemoryAccounts();
        var vault = new MemoryVault();
        var result = await Create(new Probe(ProbeOutcome.AuthenticationFailed), repository, vault).ExecuteAsync(Settings, "pw", TestContext.Current.CancellationToken);

        Assert.Equal(AddAccountStatus.ConnectionFailed, result.Status);
        Assert.Empty(repository.Items);
        Assert.Empty(vault.Items);
    }

    [Fact]
    public async Task Unavailable_vault_is_reported_and_no_account_is_created()
    {
        var repository = new MemoryAccounts();
        var result = await Create(new Probe(ProbeOutcome.Success), repository, new MemoryVault { Unavailable = true })
            .ExecuteAsync(Settings, "pw", TestContext.Current.CancellationToken);

        Assert.Equal(AddAccountStatus.SecretVaultUnavailable, result.Status);
        Assert.Empty(repository.Items);
    }

    [Fact]
    public async Task Repository_failure_removes_the_stored_secret()
    {
        var vault = new MemoryVault();
        var repository = new MemoryAccounts { FailOnAdd = true };
        await Assert.ThrowsAsync<IOException>(() => Create(new Probe(ProbeOutcome.Success), repository, vault).ExecuteAsync(Settings, "pw", TestContext.Current.CancellationToken));
        Assert.Empty(vault.Items);
    }

    [Fact]
    public async Task A_secret_that_cannot_be_removed_never_hides_why_the_account_was_not_saved()
    {
        var vault = new MemoryVault { FailOnDelete = true };
        var repository = new MemoryAccounts { FailOnAdd = true };
        await Assert.ThrowsAsync<IOException>(() => Create(new Probe(ProbeOutcome.Success), repository, vault).ExecuteAsync(Settings, "pw", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Mail_access_reports_missing_password_vault_errors_and_server_errors()
    {
        var account = Account.Create(Settings, DateTimeOffset.UtcNow);
        var repository = new MemoryAccounts();
        await repository.AddAsync(account, TestContext.Current.CancellationToken);
        static Task<SyncReport> Noop(Account a, IImapSession s, CancellationToken c) => Task.FromResult(new SyncReport(SyncStatus.Success));

        var missing = await new MailAccess(repository, TestCredentials.For(new MemoryVault()), new FailingSessions(ProbeOutcome.Success), NullLogger<MailAccess>.Instance)
            .RunAsync(account.Id, Noop, TestContext.Current.CancellationToken);
        Assert.Equal(SyncStatus.MissingPassword, missing.Status);

        var locked = await new MailAccess(repository, TestCredentials.For(new MemoryVault { Unavailable = true }), new FailingSessions(ProbeOutcome.Success), NullLogger<MailAccess>.Instance)
            .RunAsync(account.Id, Noop, TestContext.Current.CancellationToken);
        Assert.Equal(SyncStatus.SecretVaultUnavailable, locked.Status);

        var vault = new MemoryVault();
        await vault.StoreAsync(new SecretKey(account.Id, SecretPurpose.Password), "pw", TestContext.Current.CancellationToken);
        var refused = await new MailAccess(repository, TestCredentials.For(vault), new FailingSessions(ProbeOutcome.AuthenticationFailed), NullLogger<MailAccess>.Instance)
            .RunAsync(account.Id, Noop, TestContext.Current.CancellationToken);
        Assert.Equal(SyncStatus.ServerError, refused.Status);
        Assert.Equal(ProbeOutcome.AuthenticationFailed, refused.ServerOutcome);

        var unknown = await new MailAccess(repository, TestCredentials.For(vault), new FailingSessions(ProbeOutcome.Success), NullLogger<MailAccess>.Instance)
            .RunAsync(AccountId.New(), Noop, TestContext.Current.CancellationToken);
        Assert.Equal(SyncStatus.AccountNotFound, unknown.Status);
    }

    [Fact]
    public void Pinned_fingerprint_is_normalized_and_validated()
    {
        var pinned = new ServerEndpoint("mail.example.org", 993, TransportSecurity.SslOnConnect, "ab:cd" + new string('0', 60));
        Assert.Equal("ABCD" + new string('0', 60), pinned.PinnedCertificateSha256);
        Assert.Empty(pinned.Validate(ServerRole.Incoming));
        Assert.Contains(
            new AccountValidationError(ServerRole.Incoming, AccountField.Certificate),
            new ServerEndpoint("mail.example.org", 993, TransportSecurity.SslOnConnect, "xyz").Validate(ServerRole.Incoming));
    }

    private sealed class Probe(ProbeOutcome outcome) : IMailServerProbe
    {
        public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(outcome));

        public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(outcome));
    }

    private sealed class FailingSessions(ProbeOutcome outcome) : IImapSessionFactory
    {
        public Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken) =>
            outcome == ProbeOutcome.Success ? throw new InvalidOperationException("not expected") : throw new MailServerException(outcome);
    }
}

internal sealed class MemoryAccounts : IAccountRepository
{
    public List<Account> Items { get; } = [];

    public bool FailOnAdd { get; init; }

    public bool FailOnUpdate { get; set; }

    public Task<IReadOnlyList<Account>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Account>>([.. Items]);

    public Task<Account?> GetAsync(AccountId id, CancellationToken cancellationToken) => Task.FromResult(Items.FirstOrDefault(a => a.Id == id));

    public Task AddAsync(Account account, CancellationToken cancellationToken)
    {
        if (FailOnAdd)
        {
            throw new IOException("disk full");
        }

        Items.Add(account);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Account account, CancellationToken cancellationToken)
    {
        if (FailOnUpdate)
        {
            throw new IOException("disk full");
        }

        Items[Items.FindIndex(a => a.Id == account.Id)] = account;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(AccountId id, CancellationToken cancellationToken)
    {
        Items.RemoveAll(a => a.Id == id);
        return Task.CompletedTask;
    }
}

internal sealed class MemoryVault : ISecretVault
{
    public Dictionary<SecretKey, string> Items { get; } = [];

    public bool Unavailable { get; init; }

    /// <summary>Deleting fails too, as when the store locks between two calls.</summary>
    public bool FailOnDelete { get; init; }

    public Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken)
    {
        if (Unavailable)
        {
            throw new SecretVaultUnavailableException("locked");
        }

        Items[key] = secret;
        return Task.CompletedTask;
    }

    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken) =>
        Unavailable ? throw new SecretVaultUnavailableException("locked") : Task.FromResult(Items.GetValueOrDefault(key));

    public Task DeleteAsync(SecretKey key, CancellationToken cancellationToken)
    {
        if (FailOnDelete)
        {
            throw new SecretVaultUnavailableException("locked");
        }

        Items.Remove(key);
        return Task.CompletedTask;
    }
}
