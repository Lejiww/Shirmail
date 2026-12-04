// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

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

/// <summary>
/// OAuth provider for UI tests. A sign-in waits on <see cref="Pending"/> until the test completes
/// it (or the user cancels), so the waiting state can be captured.
/// </summary>
internal sealed class ScriptedOAuth : IOAuthClient
{
    public HashSet<OAuthProvider> Configured { get; } = [OAuthProvider.Google];

    public TaskCompletionSource<OAuthAuthorization> Pending { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public OAuthBrowserPage? LastPage { get; private set; }

    public bool IsConfigured(OAuthProvider provider) => Configured.Contains(provider);

    public async Task<OAuthAuthorization> AuthorizeAsync(OAuthProvider provider, string? loginHint, OAuthBrowserPage page, CancellationToken cancellationToken)
    {
        LastPage = page;
        var pending = Pending;
        try
        {
            return await pending.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public Task<OAuthTokens> RefreshAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken) =>
        Task.FromResult(new OAuthTokens("access", DateTimeOffset.UtcNow.AddHours(1), null));
}
