// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

/// <summary>A configured mail account. Secrets are never part of this entity.</summary>
public sealed record Account(
    AccountId Id,
    string DisplayName,
    string EmailAddress,
    string UserName,
    ServerEndpoint Incoming,
    ServerEndpoint Outgoing,
    DateTimeOffset CreatedAt)
{
    public static Account Create(ManualAccountSettings settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new Account(
            AccountId.New(),
            settings.DisplayName.Trim(),
            settings.EmailAddress.Trim(),
            settings.UserName.Trim(),
            settings.Incoming,
            settings.Outgoing,
            now)
        {
            // Gmail stores every message sent through smtp.gmail.com in Sent itself, app password included.
            SaveSentCopy = !OAuthProviderServers.StoresSentCopy(settings.Outgoing),
        };
    }

    /// <summary>
    /// Creates an account that signs in through <paramref name="provider"/>. The login is the
    /// address, and no Sent copy is appended because these providers store it themselves.
    /// </summary>
    public static Account CreateOAuth(OAuthProvider provider, string displayName, string emailAddress, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(emailAddress);
        var address = emailAddress.Trim();
        return new Account(
            AccountId.New(),
            (displayName ?? string.Empty).Trim(),
            address,
            address,
            OAuthProviderServers.Incoming(provider),
            OAuthProviderServers.Outgoing(provider),
            now)
        {
            OAuthProvider = provider,
            SaveSentCopy = false,
        };
    }

    /// <summary>Whether a copy of each sent message is stored in the Sent folder (off for providers that do it themselves).</summary>
    public bool SaveSentCopy { get; init; } = true;

    /// <summary>Longest signature accepted, in characters.</summary>
    public const int MaxSignatureLength = 2000;

    /// <summary>Text added under new messages (plain text, empty for none).</summary>
    public string Signature { get; init; } = string.Empty;

    /// <summary>Largest formatted signature accepted, in characters, its images included.</summary>
    public const int MaxSignatureHtmlLength = 1024 * 1024;

    /// <summary>
    /// The signature as formatted in Shirmail's editor (HTML, images inside as data: URIs, sent within the
    /// message), used in formatted messages; <see cref="Signature"/> stays its text. Empty: the text is used.
    /// </summary>
    public string SignatureHtml { get; init; } = string.Empty;

    /// <summary>Whether replies and forwards get the signature too.</summary>
    public bool SignatureOnReplies { get; init; } = true;

    /// <summary>Number of colours an account can take (indexes of the presentation palette).</summary>
    public const int ColorCount = 6;

    /// <summary>Colour chosen by the user (0 to <see cref="ColorCount"/> - 1), or null: chosen from the address.</summary>
    public int? ColorIndex { get; init; }

    /// <summary>Place in the list of accounts chosen by the user, or null: order of creation.</summary>
    public int? SortOrder { get; init; }

    /// <summary>Whether new mail of this account is notified on the desktop.</summary>
    public bool NotifyNewMail { get; init; } = true;

    /// <summary>The notification settings of this account only, or null: those shared by all accounts.</summary>
    public AccountNotifications? Notifications { get; init; }

    /// <summary>Nothing about the notifications of this account differs from the settings shared by all accounts.</summary>
    public bool SharesNotificationSettings => NotifyNewMail && Notifications is null;

    /// <summary>Longest name in the navigation accepted, in characters.</summary>
    public const int MaxMenuNameLength = 100;

    /// <summary>
    /// Name of the account, chosen by the user, in the navigation, the account lists (empty: the display name,
    /// else the address) and its notifications (<see cref="NotificationName"/>). Never sent: the sender name is
    /// <see cref="DisplayName"/>.
    /// </summary>
    public string MenuName { get; init; } = string.Empty;

    /// <summary>What is shown in front of the account's name (account photo by default).</summary>
    public AccountPictureKind Picture { get; init; } = AccountPictureKind.AccountPhoto;

    /// <summary>
    /// Whether the picture of an account without provider sign-in may be looked up on Gravatar, which
    /// then receives a fingerprint (hash) of the address. Off until the user turns it on.
    /// </summary>
    public bool UseGravatar { get; init; }

    /// <summary>Domain of the address, in lower case (empty when the address has none).</summary>
    public string Domain => EmailAddress.LastIndexOf('@') is var at and >= 0 ? EmailAddress[(at + 1)..].Trim().ToLowerInvariant() : string.Empty;

    /// <summary>Provider used to sign in, or null for an account that signs in with a password.</summary>
    public OAuthProvider? OAuthProvider { get; init; }

    public bool UsesOAuth => OAuthProvider is not null;

    /// <summary>Name shown to the user: the name chosen for the navigation, the display name, or the address.</summary>
    public string Label => !string.IsNullOrWhiteSpace(MenuName) ? MenuName
        : string.IsNullOrWhiteSpace(DisplayName) ? EmailAddress : DisplayName;

    /// <summary>
    /// What tells the account apart in a notification: the name chosen for it, else its address. Never the sender
    /// name, often the same for several accounts.
    /// </summary>
    public string NotificationName => string.IsNullOrWhiteSpace(MenuName) ? EmailAddress : MenuName;

    public ManualAccountSettings ToSettings() => new(DisplayName, EmailAddress, UserName, Incoming, Outgoing);
}
