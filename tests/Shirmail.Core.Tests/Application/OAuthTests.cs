// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

public sealed class OAuthTests
{
    private static readonly OAuthBrowserPage Page = new("Shirmail", "Done", "Failed");
    private static readonly DateTimeOffset Now = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Account GoogleAccount() => Account.CreateOAuth(OAuthProvider.Google, "Ada", "ada@gmail.com", Now);

    private static SecretKey Refresh(Account account) => new(account.Id, SecretPurpose.RefreshToken);

    [Fact]
    public void Oauth_accounts_use_the_provider_servers_and_the_address_as_login()
    {
        var account = GoogleAccount();
        Assert.True(account.UsesOAuth);
        Assert.Equal("ada@gmail.com", account.UserName);
        Assert.Equal("imap.gmail.com", account.Incoming.Host);
        Assert.Equal("smtp.gmail.com", account.Outgoing.Host);
        Assert.False(account.SaveSentCopy);

        var microsoft = Account.CreateOAuth(OAuthProvider.Microsoft, string.Empty, "ada@outlook.com", Now);
        Assert.Equal(TransportSecurity.StartTls, microsoft.Outgoing.Security);
    }

    [Fact]
    public async Task Access_token_is_renewed_from_the_vault_then_reused_until_it_nearly_expires()
    {
        var account = GoogleAccount();
        var vault = new MemoryVault();
        vault.Items[Refresh(account)] = "refresh-1";
        var time = new ManualTime(Now);
        var oauth = new FakeOAuth { NextRefresh = new OAuthTokens("access-1", Now.AddHours(1), null) };
        var credentials = new AccountCredentials(vault, oauth, time, NullLogger<AccountCredentials>.Instance);

        var first = await credentials.GetAsync(account, Ct);
        Assert.Equal(CredentialStatus.Available, first.Status);
        Assert.Equal(CredentialKind.AccessToken, first.Credentials!.Kind);
        Assert.Equal("access-1", first.Credentials.Secret);
        Assert.Equal("ada@gmail.com", first.Credentials.UserName);
        Assert.Equal(["refresh-1"], oauth.RefreshedWith);

        time.Now = Now.AddMinutes(50);
        Assert.Equal("access-1", (await credentials.GetAsync(account, Ct)).Credentials!.Secret);
        Assert.Single(oauth.RefreshedWith);

        time.Now = Now.AddMinutes(59);
        oauth.NextRefresh = new OAuthTokens("access-2", time.Now.AddHours(1), null);
        Assert.Equal("access-2", (await credentials.GetAsync(account, Ct)).Credentials!.Secret);
        Assert.Equal(2, oauth.RefreshedWith.Count);
    }

    [Fact]
    public async Task A_rotated_refresh_token_replaces_the_stored_one()
    {
        var account = GoogleAccount();
        var vault = new MemoryVault();
        vault.Items[Refresh(account)] = "refresh-1";
        var oauth = new FakeOAuth { NextRefresh = new OAuthTokens("access", Now.AddHours(1), "refresh-2") };
        await new AccountCredentials(vault, oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance).GetAsync(account, Ct);

        Assert.Equal("refresh-2", vault.Items[Refresh(account)]);
    }

    [Fact]
    public async Task Concurrent_requests_renew_the_token_once()
    {
        var account = GoogleAccount();
        var vault = new MemoryVault();
        vault.Items[Refresh(account)] = "refresh";
        var oauth = new FakeOAuth { NextRefresh = new OAuthTokens("access", Now.AddHours(1), null), RefreshDelay = TimeSpan.FromMilliseconds(100) };
        var credentials = new AccountCredentials(vault, oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => credentials.GetAsync(account, Ct)));

        Assert.All(results, r => Assert.Equal("access", r.Credentials!.Secret));
        Assert.Single(oauth.RefreshedWith);
    }

    [Theory]
    [InlineData(OAuthError.InvalidGrant, CredentialStatus.ReauthorizationRequired)]
    [InlineData(OAuthError.ProtocolError, CredentialStatus.ReauthorizationRequired)]
    [InlineData(OAuthError.Unreachable, CredentialStatus.ProviderUnreachable)]
    public async Task Renewal_failures_are_reported(OAuthError error, CredentialStatus expected)
    {
        var account = GoogleAccount();
        var vault = new MemoryVault();
        vault.Items[Refresh(account)] = "refresh";
        var oauth = new FakeOAuth { RefreshError = error };
        var result = await new AccountCredentials(vault, oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance).GetAsync(account, Ct);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Credentials);
        Assert.Equal("refresh", vault.Items[Refresh(account)]);
    }

    [Fact]
    public async Task Missing_refresh_token_requires_a_new_sign_in_and_a_locked_vault_is_reported()
    {
        var account = GoogleAccount();
        var oauth = new FakeOAuth();
        Assert.Equal(CredentialStatus.ReauthorizationRequired, (await new AccountCredentials(new MemoryVault(), oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance).GetAsync(account, Ct)).Status);
        Assert.Equal(CredentialStatus.SecretVaultUnavailable, (await new AccountCredentials(new MemoryVault { Unavailable = true }, oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance).GetAsync(account, Ct)).Status);
        Assert.Empty(oauth.RefreshedWith);
    }

    [Fact]
    public async Task Mail_access_renews_a_refused_token_once_then_reports_the_status()
    {
        var account = GoogleAccount();
        var repository = new MemoryAccounts();
        await repository.AddAsync(account, Ct);
        var vault = new MemoryVault();
        vault.Items[Refresh(account)] = "refresh";
        var oauth = new FakeOAuth { NextRefresh = new OAuthTokens("access", Now.AddHours(1), null) };
        var credentials = new AccountCredentials(vault, oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance);
        var sessions = new RefusingSessions();
        static Task<SyncReport> Noop(Account a, IImapSession s, CancellationToken c) => Task.FromResult(new SyncReport(SyncStatus.Success));

        var report = await new MailAccess(repository, credentials, sessions, NullLogger<MailAccess>.Instance).RunAsync(account.Id, Noop, Ct);

        Assert.Equal(SyncStatus.ServerError, report.Status);
        Assert.Equal(ProbeOutcome.AuthenticationFailed, report.ServerOutcome);
        Assert.Equal(2, sessions.Attempts);
        Assert.Equal(2, oauth.RefreshedWith.Count);

        oauth.RefreshError = OAuthError.InvalidGrant;
        credentials.Invalidate(account.Id);
        var revoked = await new MailAccess(repository, credentials, sessions, NullLogger<MailAccess>.Instance).RunAsync(account.Id, Noop, Ct);
        Assert.Equal(SyncStatus.ReauthorizationRequired, revoked.Status);
    }

    [Fact]
    public async Task Sign_in_adds_the_account_and_stores_only_the_refresh_token()
    {
        var (signIn, repository, vault, oauth, credentials) = Create();
        oauth.NextAuthorization = new OAuthAuthorization(new OAuthTokens("access", Now.AddHours(1), "refresh"), "Ada@Gmail.com", "Ada Lovelace");

        var result = await signIn.AddAsync(OAuthProvider.Google, Page, Ct);

        Assert.Equal(OAuthSignInStatus.Added, result.Status);
        var saved = Assert.Single(repository.Items);
        Assert.Equal(OAuthProvider.Google, saved.OAuthProvider);
        Assert.Equal("Ada@Gmail.com", saved.EmailAddress);
        Assert.Equal("Ada Lovelace", saved.DisplayName);
        Assert.Equal("refresh", Assert.Single(vault.Items).Value);
        Assert.Equal(new SecretKey(saved.Id, SecretPurpose.RefreshToken), vault.Items.Keys.Single());

        // The access token of the sign-in is used first: no renewal is needed.
        Assert.Equal("access", (await credentials.GetAsync(saved, Ct)).Credentials!.Secret);
        Assert.Empty(oauth.RefreshedWith);
    }

    [Fact]
    public async Task Sign_in_failures_save_nothing()
    {
        var (signIn, repository, vault, oauth, _) = Create();
        oauth.Configured = false;
        Assert.Equal(OAuthSignInStatus.NotConfigured, (await signIn.AddAsync(OAuthProvider.Microsoft, Page, Ct)).Status);

        oauth.Configured = true;
        oauth.AuthorizeError = OAuthError.Denied;
        var denied = await signIn.AddAsync(OAuthProvider.Google, Page, Ct);
        Assert.Equal((OAuthSignInStatus.AuthorizationFailed, OAuthError.Denied), (denied.Status, denied.Error));

        oauth.AuthorizeError = null;
        oauth.NextAuthorization = new OAuthAuthorization(new OAuthTokens("access", Now.AddHours(1), null), "ada@gmail.com", null);
        var noRefresh = await signIn.AddAsync(OAuthProvider.Google, Page, Ct);
        Assert.Equal((OAuthSignInStatus.AuthorizationFailed, OAuthError.ProtocolError), (noRefresh.Status, noRefresh.Error));

        Assert.Empty(repository.Items);
        Assert.Empty(vault.Items);
    }

    [Fact]
    public async Task A_connection_lost_just_after_the_browser_is_tested_again_before_giving_up()
    {
        var repository = new MemoryAccounts();
        var vault = new MemoryVault();
        var oauth = new FakeOAuth { NextAuthorization = new OAuthAuthorization(new OAuthTokens("access", Now.AddHours(1), "refresh"), "ada@gmail.com", null) };
        var time = new ManualTime(Now);
        var credentials = new AccountCredentials(vault, oauth, time, NullLogger<AccountCredentials>.Instance);
        var probe = new RecoveringProbe(failures: 2);
        var test = new TestAccountConnection(probe, NullLogger<TestAccountConnection>.Instance);
        var signIn = new OAuthSignIn(oauth, test, repository, vault, credentials, TimeProvider.System, NullLogger<OAuthSignIn>.Instance, [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)]);

        var result = await signIn.AddAsync(OAuthProvider.Google, Page, Ct);

        Assert.Equal(OAuthSignInStatus.Added, result.Status);
        Assert.Single(repository.Items);

        // A refusal by the server is not tried again.
        var (refusing, _, _, refusingOAuth, _) = Create(ProbeOutcome.AuthenticationFailed);
        refusingOAuth.NextAuthorization = oauth.NextAuthorization;
        Assert.Equal(OAuthSignInStatus.ConnectionFailed, (await refusing.AddAsync(OAuthProvider.Google, Page, Ct)).Status);
    }

    [Fact]
    public async Task Refused_servers_or_locked_vault_save_nothing()
    {
        var (signIn, repository, vault, oauth, _) = Create(ProbeOutcome.AuthenticationFailed);
        oauth.NextAuthorization = new OAuthAuthorization(new OAuthTokens("access", Now.AddHours(1), "refresh"), "ada@gmail.com", null);
        var refused = await signIn.AddAsync(OAuthProvider.Google, Page, Ct);
        Assert.Equal(OAuthSignInStatus.ConnectionFailed, refused.Status);
        Assert.Equal(ProbeOutcome.AuthenticationFailed, refused.Report!.Incoming!.Outcome);

        var (locked, lockedRepository, _, lockedOAuth, _) = Create(vault: new MemoryVault { Unavailable = true });
        lockedOAuth.NextAuthorization = oauth.NextAuthorization;
        Assert.Equal(OAuthSignInStatus.SecretVaultUnavailable, (await locked.AddAsync(OAuthProvider.Google, Page, Ct)).Status);

        Assert.Empty(repository.Items);
        Assert.Empty(lockedRepository.Items);
        Assert.Empty(vault.Items);
    }

    [Fact]
    public async Task Reconnect_requires_the_same_address_and_replaces_the_refresh_token()
    {
        var (signIn, repository, vault, oauth, _) = Create();
        var account = GoogleAccount();
        await repository.AddAsync(account, Ct);
        vault.Items[Refresh(account)] = "old";

        oauth.NextAuthorization = new OAuthAuthorization(new OAuthTokens("access", Now.AddHours(1), "other"), "someone@gmail.com", null);
        Assert.Equal(OAuthSignInStatus.WrongAccount, (await signIn.ReconnectAsync(account.Id, Page, Ct)).Status);
        Assert.Equal("old", vault.Items[Refresh(account)]);
        Assert.Equal("ada@gmail.com", oauth.LastLoginHint);
        Assert.Equal(["other"], oauth.Revoked); // the authorization for the other account is given back

        // Another account of the user's: its authorization is not revoked (it would sign it out).
        await repository.AddAsync(Account.CreateOAuth(OAuthProvider.Google, "Sam", "sam@gmail.com", Now), Ct);
        oauth.NextAuthorization = new OAuthAuthorization(new OAuthTokens("access", Now.AddHours(1), "sam-token"), "sam@gmail.com", null);
        Assert.Equal(OAuthSignInStatus.WrongAccount, (await signIn.ReconnectAsync(account.Id, Page, Ct)).Status);
        Assert.Equal(["other"], oauth.Revoked);

        oauth.NextAuthorization = new OAuthAuthorization(new OAuthTokens("access", Now.AddHours(1), "new"), "ADA@gmail.com", null);
        Assert.Equal(OAuthSignInStatus.Reconnected, (await signIn.ReconnectAsync(account.Id, Page, Ct)).Status);
        Assert.Equal("new", vault.Items[Refresh(account)]);
    }

    [Fact]
    public async Task Removing_an_oauth_account_deletes_its_refresh_token_and_its_password_cannot_be_changed()
    {
        var repository = new MemoryAccounts();
        var vault = new MemoryVault();
        var account = GoogleAccount();
        await repository.AddAsync(account, Ct);
        vault.Items[Refresh(account)] = "refresh";
        var manage = new ManageAccounts(repository, vault, new TestAccountConnection(new Probe(ProbeOutcome.Success), NullLogger<TestAccountConnection>.Instance), NullLogger<ManageAccounts>.Instance);

        Assert.Equal(PasswordChangeStatus.Invalid, (await manage.ChangePasswordAsync(account.Id, "pw", Ct)).Status);
        Assert.True(await manage.RemoveAsync(account.Id, Ct));
        Assert.Empty(vault.Items);
    }

    [Fact]
    public async Task Removing_an_account_forgets_its_access_token_in_memory()
    {
        var repository = new MemoryAccounts();
        var vault = new MemoryVault();
        var account = GoogleAccount();
        await repository.AddAsync(account, Ct);
        vault.Items[Refresh(account)] = "refresh";
        var credentials = new AccountCredentials(vault, new FakeOAuth(), new ManualTime(Now), NullLogger<AccountCredentials>.Instance);
        credentials.Remember(account.Id, new OAuthTokens("access", Now.AddHours(1), null));
        var manage = new ManageAccounts(repository, vault, new TestAccountConnection(new Probe(ProbeOutcome.Success), NullLogger<TestAccountConnection>.Instance), NullLogger<ManageAccounts>.Instance, credentials: credentials);

        Assert.True(await manage.RemoveAsync(account.Id, Ct));

        Assert.Equal(CredentialStatus.ReauthorizationRequired, (await credentials.GetAsync(account, Ct)).Status);
    }

    [Fact]
    public async Task Calendar_and_profile_tokens_never_use_the_refresh_token_while_it_is_renewed()
    {
        var account = Account.CreateOAuth(OAuthProvider.Microsoft, "Ada", "ada@outlook.com", Now);
        var vault = new MemoryVault();
        vault.Items[Refresh(account)] = "refresh";
        var oauth = new FakeOAuth { NextRefresh = new OAuthTokens("access", Now.AddHours(1), "rotated"), RefreshDelay = TimeSpan.FromMilliseconds(50), ServiceToken = "graph" };
        var credentials = new AccountCredentials(vault, oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance);

        var results = await Task.WhenAll(credentials.GetAsync(account, Ct), credentials.GetCalendarAsync(account, Ct), credentials.GetProfileAsync(account, Ct));

        Assert.All(results, r => Assert.Equal(CredentialStatus.Available, r.Status));
        Assert.Equal(["access", "graph", "graph"], results.Select(r => r.Credentials!.Secret));
        Assert.Equal(1, oauth.MaxConcurrentUses);
        Assert.Equal(["refresh"], oauth.RefreshedWith);
    }

    [Fact]
    public async Task Refresh_tokens_rotated_by_the_calendar_and_profile_services_are_kept()
    {
        var account = Account.CreateOAuth(OAuthProvider.Microsoft, "Ada", "ada@outlook.com", Now);
        var vault = new MemoryVault();
        vault.Items[Refresh(account)] = "refresh";
        var oauth = new FakeOAuth { NextRefresh = new OAuthTokens("access", Now.AddHours(1), null), ServiceToken = "graph", ServiceRotates = true };
        var credentials = new AccountCredentials(vault, oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance);

        Assert.Equal("graph", (await credentials.GetCalendarAsync(account, Ct)).Credentials!.Secret);
        Assert.Equal("refresh+", vault.Items[Refresh(account)]);

        Assert.Equal("graph", (await credentials.GetProfileAsync(account, Ct)).Credentials!.Secret);
        Assert.Equal("refresh++", vault.Items[Refresh(account)]);

        // The mail renewal sends the latest rotation, not a token the provider has already replaced.
        Assert.Equal(CredentialStatus.Available, (await credentials.GetAsync(account, Ct)).Status);
        Assert.Equal(["refresh", "refresh+"], oauth.ServiceUsedWith);
        Assert.Equal(["refresh++"], oauth.RefreshedWith);
    }

    [Fact]
    public async Task Concurrent_service_tokens_each_send_the_latest_rotation()
    {
        var account = Account.CreateOAuth(OAuthProvider.Microsoft, "Ada", "ada@outlook.com", Now);
        var vault = new MemoryVault();
        vault.Items[Refresh(account)] = "refresh";
        var oauth = new FakeOAuth { ServiceToken = "graph", ServiceRotates = true, RefreshDelay = TimeSpan.FromMilliseconds(20) };
        var credentials = new AccountCredentials(vault, oauth, new ManualTime(Now), NullLogger<AccountCredentials>.Instance);

        await Task.WhenAll(credentials.GetCalendarAsync(account, Ct), credentials.GetProfileAsync(account, Ct), credentials.GetCalendarAsync(account, Ct));

        Assert.Equal(1, oauth.MaxConcurrentUses);
        Assert.Equal(["refresh", "refresh+", "refresh++"], oauth.ServiceUsedWith);
        Assert.Equal("refresh+++", vault.Items[Refresh(account)]);
    }

    [Fact]
    public void Secrets_never_appear_in_strings()
    {
        var tokens = new OAuthTokens("access-secret", Now, "refresh-secret");
        Assert.DoesNotContain("secret", tokens.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", new OAuthAuthorization(tokens, "a@b.c", null).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", MailCredentials.FromAccessToken("a@b.c", "access-secret").ToString(), StringComparison.Ordinal);
    }

    private static (OAuthSignIn SignIn, MemoryAccounts Repository, MemoryVault Vault, FakeOAuth OAuth, AccountCredentials Credentials) Create(
        ProbeOutcome probe = ProbeOutcome.Success,
        MemoryVault? vault = null)
    {
        var repository = new MemoryAccounts();
        vault ??= new MemoryVault();
        var oauth = new FakeOAuth();
        var time = new ManualTime(Now);
        var credentials = new AccountCredentials(vault, oauth, time, NullLogger<AccountCredentials>.Instance);
        var test = new TestAccountConnection(new Probe(probe), NullLogger<TestAccountConnection>.Instance);
        return (new OAuthSignIn(oauth, test, repository, vault, credentials, time, NullLogger<OAuthSignIn>.Instance, []), repository, vault, oauth, credentials);
    }

    private sealed class Probe(ProbeOutcome outcome) : IMailServerProbe
    {
        public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) =>
            Task.FromResult(credentials.Kind == CredentialKind.AccessToken || outcome != ProbeOutcome.Success ? new ProbeResult(outcome) : new ProbeResult(ProbeOutcome.ProtocolError));

        public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => ProbeImapAsync(endpoint, credentials, cancellationToken);
    }

    private sealed class RecoveringProbe(int failures) : IMailServerProbe
    {
        private int _failures = failures * 2;

        public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) =>
            Task.FromResult(new ProbeResult(Interlocked.Decrement(ref _failures) >= 0 ? ProbeOutcome.TlsUnavailable : ProbeOutcome.Success));

        public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => ProbeImapAsync(endpoint, credentials, cancellationToken);
    }

    private sealed class RefusingSessions : IImapSessionFactory
    {
        public int Attempts { get; private set; }

        public Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
        {
            Attempts++;
            throw new MailServerException(ProbeOutcome.AuthenticationFailed);
        }
    }
}

internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FakeOAuth : IOAuthClient
{
    public bool Configured { get; set; } = true;

    public OAuthAuthorization? NextAuthorization { get; set; }

    public OAuthError? AuthorizeError { get; set; }

    public OAuthTokens? NextRefresh { get; set; }

    public OAuthError? RefreshError { get; set; }

    public TimeSpan RefreshDelay { get; init; }

    public List<string> RefreshedWith { get; } = [];

    public List<string> Revoked { get; } = [];

    /// <summary>Token of the calendar and profile services; null when they take the mail token.</summary>
    public string? ServiceToken { get; init; }

    /// <summary>Whether the calendar and profile services return a new refresh token at each use.</summary>
    public bool ServiceRotates { get; init; }

    public List<string> ServiceUsedWith { get; } = [];

    private int _uses;

    /// <summary>Most uses of a refresh token running at the same time.</summary>
    public int MaxConcurrentUses { get; private set; }

    public string? LastLoginHint { get; private set; }

    public bool IsConfigured(OAuthProvider provider) => Configured;

    public Task<OAuthAuthorization> AuthorizeAsync(OAuthProvider provider, string? loginHint, OAuthBrowserPage page, CancellationToken cancellationToken)
    {
        LastLoginHint = loginHint;
        return AuthorizeError is { } error
            ? throw new OAuthException(error, "test")
            : Task.FromResult(NextAuthorization ?? throw new InvalidOperationException("No authorization scripted."));
    }

    public async Task<OAuthTokens> RefreshAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken)
    {
        lock (RefreshedWith)
        {
            RefreshedWith.Add(refreshToken);
        }

        Enter();
        try
        {
            await Task.Delay(RefreshDelay, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _uses);
        }

        return RefreshError is { } error
            ? throw new OAuthException(error, "test")
            : NextRefresh ?? throw new InvalidOperationException("No refresh scripted.");
    }

    public Task<OAuthTokens?> GetCalendarTokenAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken) => ServiceAsync(refreshToken, cancellationToken);

    public Task<OAuthTokens?> GetProfileTokenAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken) => ServiceAsync(refreshToken, cancellationToken);

    public Task<bool> RevokeAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken)
    {
        Revoked.Add(refreshToken);
        return Task.FromResult(true);
    }

    private async Task<OAuthTokens?> ServiceAsync(string refreshToken, CancellationToken cancellationToken)
    {
        lock (RefreshedWith)
        {
            ServiceUsedWith.Add(refreshToken);
        }

        Enter();
        try
        {
            await Task.Delay(RefreshDelay, cancellationToken);
            return ServiceToken is null
                ? null
                : new OAuthTokens(ServiceToken, DateTimeOffset.MaxValue, ServiceRotates ? refreshToken + "+" : null);
        }
        finally
        {
            Interlocked.Decrement(ref _uses);
        }
    }

    private void Enter()
    {
        var running = Interlocked.Increment(ref _uses);
        lock (Revoked)
        {
            MaxConcurrentUses = Math.Max(MaxConcurrentUses, running);
        }
    }
}
