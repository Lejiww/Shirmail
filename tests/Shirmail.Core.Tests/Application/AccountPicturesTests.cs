// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

/// <summary>Pictures of the accounts: what is shown, what falls back, what is looked up and when.</summary>
public sealed class AccountPicturesTests
{
    internal static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 1, 2, 3];
    internal static readonly byte[] OtherPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 9, 9, 9];

    private static readonly Account Ovh = Account.Create(
        new ManualAccountSettings("Ada", "ada@Example.ORG", "ada", new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
        DateTimeOffset.UtcNow);

    private static (AccountPictures Pictures, MemoryPictureStore Store, FakePictureSource Source, MemoryVault Vault, ManualTime Time) Create()
    {
        var store = new MemoryPictureStore();
        var source = new FakePictureSource();
        var vault = new MemoryVault();
        var time = new ManualTime();
        store.Time = time;
        var oauth = new FakeOAuth { NextRefresh = new OAuthTokens("access", time.GetUtcNow().AddHours(1), null) };
        var credentials = new AccountCredentials(vault, oauth, time, NullLogger<AccountCredentials>.Instance);
        var pictures = new AccountPictures(store, source, credentials, vault, oauth, time, NullLogger<AccountPictures>.Instance);
        return (pictures, store, source, vault, time);
    }

    [Fact]
    public void A_missing_picture_falls_back_to_the_next_kind()
    {
        var all = new AccountPictureChoices(Png, OtherPng, Png);
        Assert.Equal(AccountPictureKind.AccountPhoto, AccountPictures.Resolve(AccountPictureKind.AccountPhoto, all).Shown);
        Assert.Equal(AccountPictureKind.DomainIcon, AccountPictures.Resolve(AccountPictureKind.AccountPhoto, all with { AccountPhoto = null }).Shown);
        Assert.Equal(AccountPictureKind.Letter, AccountPictures.Resolve(AccountPictureKind.AccountPhoto, AccountPictureChoices.None).Shown);
        Assert.Equal(AccountPictureKind.Letter, AccountPictures.Resolve(AccountPictureKind.CustomImage, all with { CustomImage = null }).Shown);
        Assert.Equal(AccountPictureKind.Letter, AccountPictures.Resolve(AccountPictureKind.Letter, all).Shown);
        Assert.Same(OtherPng, AccountPictures.Resolve(AccountPictureKind.DomainIcon, all).Image);
    }

    [Fact]
    public void Only_images_of_an_accepted_size_are_kept()
    {
        Assert.True(AccountPictures.IsImage(Png));
        Assert.False(AccountPictures.IsImage("<svg xmlns='x'/>"u8.ToArray()));
        Assert.False(AccountPictures.IsImage(null));
        Assert.False(AccountPictures.IsImage([.. Png, .. new byte[AccountPictures.MaxImageBytes]]));
    }

    [Fact]
    public async Task The_icon_of_the_domain_is_looked_up_once_then_again_after_a_week()
    {
        var (pictures, _, source, _, time) = Create();
        var ct = TestContext.Current.CancellationToken;
        source.DomainIcon = Png;

        Assert.True(await pictures.RefreshAsync(Ovh, ct));
        Assert.Equal(["example.org"], source.Domains);
        var shown = await pictures.GetAsync(Ovh, ct);
        Assert.Equal(AccountPictureKind.DomainIcon, shown.Shown);

        Assert.False(await pictures.RefreshAsync(Ovh, ct));
        Assert.Single(source.Domains);

        time.Advance(AccountPictures.DomainIconLifetime + TimeSpan.FromMinutes(1));
        source.DomainIcon = OtherPng;
        Assert.True(await pictures.RefreshAsync(Ovh, ct));
        Assert.Equal(2, source.Domains.Count);
    }

    [Fact]
    public async Task Gravatar_is_asked_only_when_the_user_allowed_it()
    {
        var (pictures, _, source, _, _) = Create();
        var ct = TestContext.Current.CancellationToken;
        source.Gravatar = Png;

        await pictures.RefreshAsync(Ovh, ct);
        Assert.Empty(source.GravatarAddresses);
        Assert.Equal(AccountPictureKind.Letter, (await pictures.GetAsync(Ovh, ct)).Shown);

        await pictures.RefreshAsync(Ovh with { UseGravatar = true }, ct, force: true);
        Assert.Equal(["ada@Example.ORG"], source.GravatarAddresses);
        Assert.Equal(AccountPictureKind.AccountPhoto, (await pictures.GetAsync(Ovh, ct)).Shown);
    }

    [Fact]
    public async Task A_provider_account_photo_is_read_with_its_access_token_and_kept_when_the_provider_cannot_answer()
    {
        var (pictures, store, source, vault, _) = Create();
        var ct = TestContext.Current.CancellationToken;
        var google = Account.CreateOAuth(OAuthProvider.Google, "Ada", "ada@gmail.com", DateTimeOffset.UtcNow);
        await vault.StoreAsync(new SecretKey(google.Id, SecretPurpose.RefreshToken), "refresh", ct);
        source.ProviderPhoto = Png;

        await pictures.RefreshAsync(google, ct);
        Assert.Equal((OAuthProvider.Google, "access"), source.ProviderCalls.Single());
        Assert.Same(Png, (await pictures.GetAsync(google, ct)).Image);

        // Signed out: the photo kept stays.
        await vault.DeleteAsync(new SecretKey(google.Id, SecretPurpose.RefreshToken), ct);
        await pictures.RefreshAsync(google, ct, force: true);
        Assert.Same(Png, (await pictures.GetAsync(google, ct)).Image);
        Assert.Contains(store.Items.Keys, k => k.StartsWith("photo-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_network_failure_is_not_thrown_and_a_custom_image_is_kept_until_the_account_is_removed()
    {
        var (pictures, store, source, _, _) = Create();
        var ct = TestContext.Current.CancellationToken;
        source.Throw = true;
        Assert.False(await pictures.RefreshAsync(Ovh, ct));

        Assert.False(await pictures.SetCustomImageAsync(Ovh.Id, [1, 2, 3], ct));
        Assert.True(await pictures.SetCustomImageAsync(Ovh.Id, Png, ct));
        Assert.Equal(AccountPictureKind.CustomImage, (await pictures.GetAsync(Ovh with { Picture = AccountPictureKind.CustomImage }, ct)).Shown);

        await pictures.ForgetAsync(Ovh.Id, ct);
        Assert.DoesNotContain(store.Items.Keys, k => k.Contains(Ovh.Id.ToString(), StringComparison.Ordinal));
    }

    internal sealed class MemoryPictureStore : IAccountPictureStore
    {
        public Dictionary<string, StoredPicture> Items { get; } = [];

        public TimeProvider Time { get; set; } = TimeProvider.System;

        public Task<StoredPicture?> ReadAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(Items.TryGetValue(key, out var stored) ? stored : null);

        public Task WriteAsync(string key, byte[] image, CancellationToken cancellationToken)
        {
            Items[key] = new StoredPicture(image, Time.GetUtcNow());
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            Items.Remove(key);
            return Task.CompletedTask;
        }
    }

    private sealed class FakePictureSource : IAccountPictureSource
    {
        public byte[]? DomainIcon { get; set; }

        public byte[]? ProviderPhoto { get; set; }

        public byte[]? Gravatar { get; set; }

        public bool Throw { get; set; }

        public List<string> Domains { get; } = [];

        public List<(OAuthProvider, string)> ProviderCalls { get; } = [];

        public List<string> GravatarAddresses { get; } = [];

        public Task<byte[]?> FetchDomainIconAsync(string domain, CancellationToken cancellationToken)
        {
            Domains.Add(domain);
            return Throw ? throw new HttpRequestException("offline") : Task.FromResult(DomainIcon);
        }

        public Task<byte[]?> FetchProviderPhotoAsync(OAuthProvider provider, string accessToken, CancellationToken cancellationToken)
        {
            ProviderCalls.Add((provider, accessToken));
            return Task.FromResult(ProviderPhoto);
        }

        public Task<byte[]?> FetchGravatarAsync(string emailAddress, CancellationToken cancellationToken)
        {
            GravatarAddresses.Add(emailAddress);
            return Task.FromResult(Gravatar);
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delay) => _now += delay;
    }
}
