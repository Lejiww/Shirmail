// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

public sealed class ManageAccountsTests
{
    private static readonly Account Account = Shirmail.Domain.Accounts.Account.Create(
        new ManualAccountSettings("Ada", "ada@example.org", "ada", new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
        DateTimeOffset.UtcNow);

    private static (ManageAccounts Manage, MemoryAccounts Accounts, MemoryVault Vault) Create(ProbeOutcome outcome, bool vaultUnavailable = false)
    {
        var accounts = new MemoryAccounts();
        accounts.Items.Add(Account);
        var vault = new MemoryVault { Unavailable = vaultUnavailable };
        var test = new TestAccountConnection(new Probe(outcome), NullLogger<TestAccountConnection>.Instance);
        return (new ManageAccounts(accounts, vault, test, NullLogger<ManageAccounts>.Instance), accounts, vault);
    }

    [Fact]
    public async Task Password_is_stored_only_after_a_successful_test()
    {
        var (manage, _, vault) = Create(ProbeOutcome.AuthenticationFailed);
        var (status, _) = await manage.ChangePasswordAsync(Account.Id, "wrong", TestContext.Current.CancellationToken);
        Assert.Equal(PasswordChangeStatus.ConnectionFailed, status);
        Assert.Empty(vault.Items);

        (manage, _, vault) = Create(ProbeOutcome.Success);
        (status, _) = await manage.ChangePasswordAsync(Account.Id, "right", TestContext.Current.CancellationToken);
        Assert.Equal(PasswordChangeStatus.Changed, status);
        Assert.Equal("right", vault.Items[new SecretKey(Account.Id, SecretPurpose.Password)]);
    }

    [Fact]
    public async Task The_notification_settings_of_an_account_change_nothing_else_of_it()
    {
        var (manage, accounts, _) = Create(ProbeOutcome.Success);
        var ct = TestContext.Current.CancellationToken;
        var renamed = Account with { DisplayName = "Ada Lovelace", ColorIndex = 4 };
        accounts.Items[0] = renamed;

        var own = new AccountNotifications { NewMailDetail = NotificationDetail.SenderAndSubject, Reminders = false };
        var saved = await manage.SetNotificationsAsync(Account.Id, false, own, ct);
        Assert.Equal(renamed with { NotifyNewMail = false, Notifications = own }, saved);
        Assert.Equal(saved, accounts.Items.Single());

        // The other settings of the account, saved from its own dialog, leave them as they are.
        var other = (await manage.SaveSettingsAsync(Account.Id, Settings(2, notify: false), ct)).Account;
        Assert.Equal(own, other!.Notifications);

        Assert.True((await manage.SetNotificationsAsync(Account.Id, true, null, ct))!.SharesNotificationSettings);
        Assert.Null(await manage.SetNotificationsAsync(new AccountId(Guid.NewGuid()), true, own, ct));
    }

    private static AccountSettingsChange Settings(int? color = null, bool notify = true, string name = "Ada", string signature = "", bool onReplies = true) =>
        new(name, true, signature, onReplies, color, notify, string.Empty, AccountPictureKind.AccountPhoto, false);

    [Fact]
    public async Task Colour_and_notifications_are_saved_and_a_colour_out_of_range_is_refused()
    {
        var (manage, accounts, _) = Create(ProbeOutcome.Success);
        var ct = TestContext.Current.CancellationToken;

        var updated = (await manage.SaveSettingsAsync(Account.Id, Settings(3, notify: false), ct)).Account;
        Assert.Equal(3, updated!.ColorIndex);
        Assert.False(accounts.Items.Single().NotifyNewMail);

        var refused = await manage.SaveSettingsAsync(Account.Id, Settings(Shirmail.Domain.Accounts.Account.ColorCount), ct);
        Assert.Equal(AccountSettingsProblem.ColorOutOfRange, refused.Problem);
        Assert.Equal(3, accounts.Items.Single().ColorIndex);

        updated = (await manage.SaveSettingsAsync(Account.Id, Settings(), ct)).Account;
        Assert.Null(updated!.ColorIndex);
        Assert.True(updated.NotifyNewMail);
    }

    [Fact]
    public async Task Accounts_take_the_order_given_and_the_others_follow()
    {
        var (manage, accounts, _) = Create(ProbeOutcome.Success);
        var work = Account with { Id = AccountId.New(), EmailAddress = "work@example.org" };
        var home = Account with { Id = AccountId.New(), EmailAddress = "home@example.org" };
        accounts.Items.Add(work);
        accounts.Items.Add(home);

        await manage.ReorderAsync([home.Id, Account.Id], TestContext.Current.CancellationToken);

        Assert.Equal(0, accounts.Items.Single(a => a.Id == home.Id).SortOrder);
        Assert.Equal(1, accounts.Items.Single(a => a.Id == Account.Id).SortOrder);
        Assert.Equal(2, accounts.Items.Single(a => a.Id == work.Id).SortOrder);
    }

    [Fact]
    public async Task Removing_deletes_the_account_and_its_secret()
    {
        var (manage, accounts, vault) = Create(ProbeOutcome.Success);
        await vault.StoreAsync(new SecretKey(Account.Id, SecretPurpose.Password), "pw", TestContext.Current.CancellationToken);

        Assert.True(await manage.RemoveAsync(Account.Id, TestContext.Current.CancellationToken));

        Assert.Empty(accounts.Items);
        Assert.Empty(vault.Items);
        Assert.False(await manage.RemoveAsync(Account.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Removing_still_works_when_the_vault_is_locked()
    {
        var (manage, accounts, _) = Create(ProbeOutcome.Success, vaultUnavailable: true);
        Assert.True(await manage.RemoveAsync(Account.Id, TestContext.Current.CancellationToken));
        Assert.Empty(accounts.Items);
    }

    [Fact]
    public async Task Preferences_are_updated_and_validated()
    {
        var (manage, accounts, _) = Create(ProbeOutcome.Success);
        var ct = TestContext.Current.CancellationToken;
        var updated = (await manage.SaveSettingsAsync(Account.Id, Settings(name: "  Ada L. ") with { SaveSentCopy = false }, ct)).Account;
        Assert.Equal("Ada L.", updated!.DisplayName);
        Assert.False(accounts.Items.Single().SaveSentCopy);
        Assert.Equal(AccountSettingsProblem.DisplayNameTooLong, (await manage.SaveSettingsAsync(Account.Id, Settings(name: new string('x', 201)), ct)).Problem);

        // The signature: trimmed, refused when too long.
        Assert.Equal(string.Empty, updated.Signature);
        var signed = (await manage.SaveSettingsAsync(Account.Id, Settings(signature: "  Ada\r\nAnalyst \n", onReplies: false), ct)).Account;
        Assert.Equal("Ada\nAnalyst", signed!.Signature);
        Assert.False(signed.SignatureOnReplies);
        Assert.Equal(AccountSettingsProblem.SignatureTooLong, (await manage.SaveSettingsAsync(Account.Id, Settings(signature: new string('x', Shirmail.Domain.Accounts.Account.MaxSignatureLength + 1)), ct)).Problem);
        Assert.Equal("Ada\nAnalyst", accounts.Items.Single().Signature);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_an_oauth_account_revokes_its_authorization_then_forgets_the_token(bool providerConfirms)
    {
        var ct = TestContext.Current.CancellationToken;
        var google = Shirmail.Domain.Accounts.Account.CreateOAuth(OAuthProvider.Google, "Ada", "ada@gmail.com", DateTimeOffset.UtcNow);
        var accounts = new MemoryAccounts();
        accounts.Items.Add(google);
        var vault = new MemoryVault();
        await vault.StoreAsync(new SecretKey(google.Id, SecretPurpose.RefreshToken), "refresh-1", ct);
        var oauth = new RevokingOAuth(providerConfirms);
        var manage = new ManageAccounts(accounts, vault, new TestAccountConnection(new Probe(ProbeOutcome.Success), NullLogger<TestAccountConnection>.Instance), NullLogger<ManageAccounts>.Instance, oauth);

        Assert.True(await manage.RemoveAsync(google.Id, ct));

        // The provider was asked first, with the stored token; the account is gone whatever it answered.
        Assert.Equal([(OAuthProvider.Google, "refresh-1")], oauth.Revoked);
        Assert.Empty(accounts.Items);
        Assert.Empty(vault.Items);
    }

    [Fact]
    public async Task A_password_account_or_a_missing_token_asks_the_provider_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var oauth = new RevokingOAuth(confirms: true);
        var accounts = new MemoryAccounts();
        var google = Shirmail.Domain.Accounts.Account.CreateOAuth(OAuthProvider.Google, "Ada", "ada@gmail.com", DateTimeOffset.UtcNow);
        accounts.Items.AddRange([Account, google]);
        var manage = new ManageAccounts(accounts, new MemoryVault(), new TestAccountConnection(new Probe(ProbeOutcome.Success), NullLogger<TestAccountConnection>.Instance), NullLogger<ManageAccounts>.Instance, oauth);

        Assert.True(await manage.RemoveAsync(Account.Id, ct));
        Assert.True(await manage.RemoveAsync(google.Id, ct));

        Assert.Empty(oauth.Revoked);
        Assert.Empty(accounts.Items);
    }

    private sealed class RevokingOAuth(bool confirms) : IOAuthClient
    {
        public List<(OAuthProvider Provider, string Token)> Revoked { get; } = [];

        public bool IsConfigured(OAuthProvider provider) => true;

        public Task<OAuthAuthorization> AuthorizeAsync(OAuthProvider provider, string? loginHint, OAuthBrowserPage page, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OAuthTokens> RefreshAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> RevokeAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken)
        {
            Revoked.Add((provider, refreshToken));
            return Task.FromResult(confirms);
        }
    }

    private sealed class Probe(ProbeOutcome outcome) : IMailServerProbe
    {
        public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(outcome));

        public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(outcome));
    }
}
