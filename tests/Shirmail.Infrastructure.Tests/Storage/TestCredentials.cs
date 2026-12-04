// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Credentials of password accounts read from <paramref name="vault"/>; OAuth is not configured.</summary>
internal static class TestCredentials
{
    public static AccountCredentials For(ISecretVault vault) =>
        new(vault, new NoOAuth(), TimeProvider.System, NullLogger<AccountCredentials>.Instance);

    private sealed class NoOAuth : IOAuthClient
    {
        public bool IsConfigured(OAuthProvider provider) => false;

        public Task<OAuthAuthorization> AuthorizeAsync(OAuthProvider provider, string? loginHint, OAuthBrowserPage page, CancellationToken cancellationToken) =>
            throw new OAuthException(OAuthError.NotConfigured, "Not configured.");

        public Task<OAuthTokens> RefreshAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken) =>
            throw new OAuthException(OAuthError.NotConfigured, "Not configured.");
    }
}
