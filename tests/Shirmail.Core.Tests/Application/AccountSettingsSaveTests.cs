// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

/// <summary>The settings of an account are saved together: checked first, then the connection, then the rest at once.</summary>
public sealed class AccountSettingsSaveTests
{
    private static readonly Account Saved = Account.Create(
        new ManualAccountSettings("Ada", "ada@example.org", "ada", new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
        DateTimeOffset.UtcNow);

    private static readonly AccountSettingsChange Change = new("  Ada L. ", false, " Ada\r\nAnalyst ", false, 3, false, " Work ", AccountPictureKind.CustomImage, false);

    private static readonly AccountConnectionChange NewServers = new(
        "ada", new ServerEndpoint("imap2.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("smtp2.example.org", 465, TransportSecurity.SslOnConnect), "new");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (ManageAccounts Manage, MemoryAccounts Accounts, MemoryVault Vault, PictureStore Store) Create(ProbeOutcome outcome = ProbeOutcome.Success)
    {
        var accounts = new MemoryAccounts();
        accounts.Items.Add(Saved);
        var vault = new MemoryVault();
        vault.Items[new SecretKey(Saved.Id, SecretPurpose.Password)] = "stored";
        var test = new TestAccountConnection(new Probe(outcome), NullLogger<TestAccountConnection>.Instance);
        var credentials = TestCredentials.For(vault);
        var connection = new EditAccountConnection(accounts, vault, credentials, test, NullLogger<EditAccountConnection>.Instance);
        var store = new PictureStore();
        var pictures = new AccountPictures(store, new NoPictureSource(), credentials, vault, new FakeOAuth(), TimeProvider.System, NullLogger<AccountPictures>.Instance);
        var manage = new ManageAccounts(accounts, vault, test, NullLogger<ManageAccounts>.Instance, connection: connection, pictures: pictures);
        return (manage, accounts, vault, store);
    }

    [Fact]
    public async Task Everything_is_saved_in_one_go()
    {
        var (manage, accounts, vault, store) = Create();

        var result = await manage.SaveSettingsAsync(Saved.Id, Change with { Connection = NewServers, CustomImage = AccountPicturesTests.Png }, Ct);

        Assert.Equal(AccountSettingsStatus.Saved, result.Status);
        Assert.True(result.Connection!.Succeeded);
        var stored = accounts.Items.Single();
        Assert.Equal(result.Account, stored);
        Assert.Equal(("Ada L.", "Ada\nAnalyst", "Work", 3), (stored.DisplayName, stored.Signature, stored.MenuName, stored.ColorIndex));
        Assert.False(stored.NotifyNewMail || stored.SaveSentCopy || stored.SignatureOnReplies);
        Assert.Equal(AccountPictureKind.CustomImage, stored.Picture);
        Assert.Equal("imap2.example.org", stored.Incoming.Host);
        Assert.Equal("new", vault.Items[new SecretKey(Saved.Id, SecretPurpose.Password)]);
        Assert.Single(store.Items);
    }

    [Fact]
    public async Task A_formatted_signature_is_kept_cleaned_and_refused_when_too_large()
    {
        var (manage, accounts, _, _) = Create();
        const string Logo = "<img src=\"data:image/png;base64,iVBORw0KGgo=\">";

        var result = await manage.SaveSettingsAsync(Saved.Id, Change with { SignatureHtml = "<p><strong>Ada</strong></p><script>x()</script>" + Logo }, Ct);

        Assert.Equal(AccountSettingsStatus.Saved, result.Status);
        Assert.Equal("<p><strong>Ada</strong></p>" + Logo, accounts.Items.Single().SignatureHtml);
        var draft = new Shirmail.Application.Compose.Composer(null!, null!, null!, TimeProvider.System).CreateNew(accounts.Items.Single() with { Signature = string.Empty });
        Assert.Contains(Logo, draft.HtmlBody, StringComparison.Ordinal); // an image alone still signs
        Assert.Empty(draft.Body);

        var tooLarge = Change with { SignatureHtml = "<img src=\"data:image/png;base64," + new string('A', Account.MaxSignatureHtmlLength) + "\">" };
        Assert.Equal(AccountSettingsProblem.SignatureTooLong, (await manage.SaveSettingsAsync(Saved.Id, tooLarge, Ct)).Problem);
        Assert.Equal("<p><strong>Ada</strong></p>" + Logo, accounts.Items.Single().SignatureHtml);
    }

    [Fact]
    public async Task One_value_refused_and_nothing_is_saved_not_even_the_connection()
    {
        var (manage, accounts, vault, store) = Create();
        var refused = new[]
        {
            (Change with { DisplayName = new string('x', ManageAccounts.MaxDisplayNameLength + 1) }, AccountSettingsProblem.DisplayNameTooLong),
            (Change with { Signature = new string('x', Account.MaxSignatureLength + 1) }, AccountSettingsProblem.SignatureTooLong),
            (Change with { MenuName = new string('x', Account.MaxMenuNameLength + 1) }, AccountSettingsProblem.MenuNameTooLong),
            (Change with { ColorIndex = Account.ColorCount }, AccountSettingsProblem.ColorOutOfRange),
            (Change with { Picture = (AccountPictureKind)42 }, AccountSettingsProblem.PictureUnknown),
            (Change with { CustomImage = [1, 2, 3] }, AccountSettingsProblem.ImageInvalid),
        };

        foreach (var (change, problem) in refused)
        {
            var result = await manage.SaveSettingsAsync(Saved.Id, change with { Connection = NewServers }, Ct);
            Assert.Equal((AccountSettingsStatus.Invalid, problem), (result.Status, result.Problem));
        }

        Assert.Equal(Saved, accounts.Items.Single());
        Assert.Equal("stored", vault.Items[new SecretKey(Saved.Id, SecretPurpose.Password)]);
        Assert.Empty(store.Items);
        Assert.Equal(AccountSettingsStatus.AccountNotFound, (await manage.SaveSettingsAsync(new AccountId(Guid.NewGuid()), Change, Ct)).Status);
    }

    [Fact]
    public async Task A_connection_refused_by_the_servers_leaves_every_setting_as_it_was()
    {
        var (manage, accounts, vault, store) = Create(ProbeOutcome.AuthenticationFailed);

        var result = await manage.SaveSettingsAsync(Saved.Id, Change with { Connection = NewServers, CustomImage = AccountPicturesTests.Png }, Ct);

        Assert.Equal(AccountSettingsStatus.ConnectionFailed, result.Status);
        Assert.False(result.Connection!.Succeeded);
        Assert.Equal(Saved, accounts.Items.Single());
        Assert.Equal("stored", vault.Items[new SecretKey(Saved.Id, SecretPurpose.Password)]);
        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task An_image_that_cannot_be_written_puts_the_other_settings_back()
    {
        var (manage, accounts, _, store) = Create();
        store.Fail = true;

        var result = await manage.SaveSettingsAsync(Saved.Id, Change with { CustomImage = AccountPicturesTests.Png }, Ct);

        Assert.Equal(AccountSettingsStatus.PictureNotSaved, result.Status);
        Assert.Equal(Saved, accounts.Items.Single());
    }

    [Fact]
    public async Task Without_a_connection_service_new_servers_are_refused()
    {
        var accounts = new MemoryAccounts();
        accounts.Items.Add(Saved);
        var manage = new ManageAccounts(accounts, new MemoryVault(), new TestAccountConnection(new Probe(ProbeOutcome.Success), NullLogger<TestAccountConnection>.Instance), NullLogger<ManageAccounts>.Instance);

        var result = await manage.SaveSettingsAsync(Saved.Id, Change with { Connection = NewServers }, Ct);

        Assert.Equal(AccountSettingsProblem.ConnectionNotEditable, result.Problem);
        Assert.Equal(Saved, accounts.Items.Single());
    }

    private sealed class PictureStore : IAccountPictureStore
    {
        public Dictionary<string, byte[]> Items { get; } = [];

        public bool Fail { get; set; }

        public Task<StoredPicture?> ReadAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(Items.TryGetValue(key, out var image) ? new StoredPicture(image, DateTimeOffset.UtcNow) : null);

        public Task WriteAsync(string key, byte[] image, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new IOException("Disk full.");
            }

            Items[key] = image;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            Items.Remove(key);
            return Task.CompletedTask;
        }
    }

    private sealed class NoPictureSource : IAccountPictureSource
    {
        public Task<byte[]?> FetchDomainIconAsync(string domain, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);

        public Task<byte[]?> FetchProviderPhotoAsync(OAuthProvider provider, string accessToken, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);

        public Task<byte[]?> FetchGravatarAsync(string emailAddress, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }

    private sealed class Probe(ProbeOutcome outcome) : IMailServerProbe
    {
        public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(outcome));

        public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(outcome));
    }
}
