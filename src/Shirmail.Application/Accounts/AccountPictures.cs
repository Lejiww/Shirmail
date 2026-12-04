// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>Images kept on this computer for the accounts (files, never the database). An empty image means "none found".</summary>
public interface IAccountPictureStore
{
    Task<StoredPicture?> ReadAsync(string key, CancellationToken cancellationToken);

    Task WriteAsync(string key, byte[] image, CancellationToken cancellationToken);

    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

/// <summary>An image read back, with the time it was stored (to know when to look again).</summary>
public sealed record StoredPicture(byte[] Image, DateTimeOffset StoredAt);

/// <summary>Where account pictures come from on the network. Each call returns null when there is none.</summary>
public interface IAccountPictureSource
{
    /// <summary>The icon of the website of <paramref name="domain"/>, fetched from that website only, over HTTPS.</summary>
    Task<byte[]?> FetchDomainIconAsync(string domain, CancellationToken cancellationToken);

    /// <summary>The profile picture of the account signed in with <paramref name="provider"/>.</summary>
    Task<byte[]?> FetchProviderPhotoAsync(OAuthProvider provider, string accessToken, CancellationToken cancellationToken);

    /// <summary>The Gravatar picture of <paramref name="emailAddress"/> (only its SHA-256 fingerprint is sent).</summary>
    Task<byte[]?> FetchGravatarAsync(string emailAddress, CancellationToken cancellationToken);
}

/// <summary>What an account shows in front of its name: an image (and which kind it is) or the letter.</summary>
public sealed record AccountPicture(AccountPictureKind Shown, byte[]? Image)
{
    public static readonly AccountPicture Letter = new(AccountPictureKind.Letter, null);
}

/// <summary>The images an account can show, as found on this computer (null: none).</summary>
public sealed record AccountPictureChoices(byte[]? AccountPhoto, byte[]? DomainIcon, byte[]? CustomImage)
{
    public static readonly AccountPictureChoices None = new(null, null, null);
}

/// <summary>
/// Pictures of the accounts: the photo of the account at its provider, the icon of its
/// domain, an image chosen by the user, or the letter. Images are kept on this computer and looked up
/// again after a while; a missing image falls back to the next kind.
/// </summary>
public sealed partial class AccountPictures
{
    /// <summary>Largest image accepted, from the network or from a file.</summary>
    public const int MaxImageBytes = 1024 * 1024;

    /// <summary>The icon of a domain is looked up again after this delay.</summary>
    public static readonly TimeSpan DomainIconLifetime = TimeSpan.FromDays(7);

    /// <summary>The photo of an account is looked up again after this delay.</summary>
    public static readonly TimeSpan PhotoLifetime = TimeSpan.FromDays(1);

    private readonly IAccountPictureStore _store;
    private readonly IAccountPictureSource _source;
    private readonly AccountCredentials _credentials;
    private readonly TimeProvider _time;
    private readonly ILogger<AccountPictures> _logger;

    public AccountPictures(
        IAccountPictureStore store,
        IAccountPictureSource source,
        AccountCredentials credentials,
        TimeProvider time,
        ILogger<AccountPictures> logger)
    {
        _store = store;
        _source = source;
        _credentials = credentials;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Kept for existing callers: the vault and the OAuth client are reached through
    /// <paramref name="credentials"/>, which serializes every use of a refresh token.
    /// </summary>
    public AccountPictures(
        IAccountPictureStore store,
        IAccountPictureSource source,
        AccountCredentials credentials,
        ISecretVault vault,
        IOAuthClient oauth,
        TimeProvider time,
        ILogger<AccountPictures> logger)
        : this(store, source, credentials, time, logger)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(oauth);
    }

    /// <summary>The picture to show for <paramref name="account"/>, from what is on this computer.</summary>
    public async Task<AccountPicture> GetAsync(Account account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return Resolve(account.Picture, await ChoicesAsync(account, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Every image the account could show (for its settings).</summary>
    public async Task<AccountPictureChoices> ChoicesAsync(Account account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return new AccountPictureChoices(
            NonEmpty(await _store.ReadAsync(PhotoKey(account.Id), cancellationToken).ConfigureAwait(false)),
            account.Domain.Length == 0 ? null : NonEmpty(await _store.ReadAsync(DomainKey(account.Domain), cancellationToken).ConfigureAwait(false)),
            NonEmpty(await _store.ReadAsync(CustomKey(account.Id), cancellationToken).ConfigureAwait(false)));
    }

    /// <summary>The image shown for a choice, the next kind standing in for a missing one.</summary>
    public static AccountPicture Resolve(AccountPictureKind kind, AccountPictureChoices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return kind switch
        {
            AccountPictureKind.AccountPhoto when choices.AccountPhoto is { } photo => new(AccountPictureKind.AccountPhoto, photo),
            AccountPictureKind.AccountPhoto or AccountPictureKind.DomainIcon when choices.DomainIcon is { } icon => new(AccountPictureKind.DomainIcon, icon),
            AccountPictureKind.CustomImage when choices.CustomImage is { } custom => new(AccountPictureKind.CustomImage, custom),
            _ => AccountPicture.Letter,
        };
    }

    /// <summary>
    /// Looks up the icon of the domain and the photo of the account when they are missing or old
    /// (or always with <paramref name="force"/>). Returns whether an image changed. A network problem
    /// is logged, never thrown: the images kept stay.
    /// </summary>
    public async Task<bool> RefreshAsync(Account account, CancellationToken cancellationToken, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(account);
        var changed = false;
        if (account.Domain.Length > 0 && await IsDueAsync(DomainKey(account.Domain), DomainIconLifetime, force, cancellationToken).ConfigureAwait(false))
        {
            var icon = await FetchAsync(() => _source.FetchDomainIconAsync(account.Domain, cancellationToken), "domain icon", cancellationToken).ConfigureAwait(false);
            changed |= await StoreAsync(DomainKey(account.Domain), icon, cancellationToken).ConfigureAwait(false);
        }

        if (await IsDueAsync(PhotoKey(account.Id), PhotoLifetime, force, cancellationToken).ConfigureAwait(false))
        {
            var (available, photo) = await FetchPhotoAsync(account, cancellationToken).ConfigureAwait(false);
            if (available)
            {
                changed |= await StoreAsync(PhotoKey(account.Id), photo, cancellationToken).ConfigureAwait(false);
            }
        }

        return changed;
    }

    /// <summary>Keeps an image chosen and cropped by the user. Refused when empty, too big or not an image.</summary>
    public async Task<bool> SetCustomImageAsync(AccountId id, byte[] image, CancellationToken cancellationToken)
    {
        if (!IsImage(image))
        {
            return false;
        }

        await _store.WriteAsync(CustomKey(id), image, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Forgets the images of a removed account (the icon of its domain may serve other accounts).</summary>
    public async Task ForgetAsync(AccountId id, CancellationToken cancellationToken)
    {
        await _store.DeleteAsync(PhotoKey(id), cancellationToken).ConfigureAwait(false);
        await _store.DeleteAsync(CustomKey(id), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether <paramref name="image"/> starts like a PNG, JPEG, GIF, WebP, BMP or ICO file of an accepted size.</summary>
    public static bool IsImage(byte[]? image)
    {
        if (image is null || image.Length < 12 || image.Length > MaxImageBytes)
        {
            return false;
        }

        ReadOnlySpan<byte> b = image;
        return b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])
            || b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
            || b.StartsWith("GIF8"u8)
            || (b.StartsWith("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8))
            || b.StartsWith("BM"u8)
            || b.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0x00]);
    }

    internal static string PhotoKey(AccountId id) => $"photo-{id}";

    internal static string CustomKey(AccountId id) => $"custom-{id}";

    internal static string DomainKey(string domain) => $"domain-{domain}";

    /// <summary>The photo, or "unavailable" (offline, sign-in needed) so that the photo kept stays.</summary>
    private async Task<(bool Available, byte[]? Photo)> FetchPhotoAsync(Account account, CancellationToken cancellationToken)
    {
        if (account.OAuthProvider is { } provider)
        {
            var token = await ProfileTokenAsync(account, cancellationToken).ConfigureAwait(false);
            return token is null
                ? (false, null)
                : (true, await FetchAsync(() => _source.FetchProviderPhotoAsync(provider, token, cancellationToken), "account photo", cancellationToken).ConfigureAwait(false));
        }

        return account.UseGravatar
            ? (true, await FetchAsync(() => _source.FetchGravatarAsync(account.EmailAddress, cancellationToken), "Gravatar", cancellationToken).ConfigureAwait(false))
            : (true, null);
    }

    private async Task<string?> ProfileTokenAsync(Account account, CancellationToken cancellationToken)
    {
        try
        {
            return (await _credentials.GetProfileAsync(account, cancellationToken).ConfigureAwait(false)).Credentials?.Secret;
        }
        catch (OAuthException exception)
        {
            // Typically: the authorization does not include the profile scope.
            LogNoProfileToken(account.Id, exception.Error);
            return null;
        }
    }

    private async Task<byte[]?> FetchAsync(Func<Task<byte[]?>> fetch, string what, CancellationToken cancellationToken)
    {
        try
        {
            var image = await fetch().ConfigureAwait(false);
            return IsImage(image) ? image : null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var error = exception.GetType().Name;
            LogFetchFailed(what, error);
            return null;
        }
    }

    private async Task<bool> IsDueAsync(string key, TimeSpan lifetime, bool force, CancellationToken cancellationToken)
    {
        if (force)
        {
            return true;
        }

        var stored = await _store.ReadAsync(key, cancellationToken).ConfigureAwait(false);
        return stored is null || _time.GetUtcNow() - stored.StoredAt > lifetime;
    }

    /// <summary>Keeps what was found (an empty file for "none", so that the lookup waits for its delay).</summary>
    private async Task<bool> StoreAsync(string key, byte[]? image, CancellationToken cancellationToken)
    {
        var previous = await _store.ReadAsync(key, cancellationToken).ConfigureAwait(false);
        var next = image ?? [];
        await _store.WriteAsync(key, next, cancellationToken).ConfigureAwait(false);
        return previous is null ? next.Length > 0 : !previous.Image.AsSpan().SequenceEqual(next);
    }

    private static byte[]? NonEmpty(StoredPicture? stored) => stored is { Image.Length: > 0 } ? stored.Image : null;

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: no token to read the profile picture ({Error})")]
    private partial void LogNoProfileToken(AccountId accountId, OAuthError error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account picture lookup failed ({What}): {Error}")]
    private partial void LogFetchFailed(string what, string error);
}
