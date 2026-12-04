// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Translates OAuth sign-in outcomes, shared by the add-account dialog and Settings.</summary>
internal static class OAuthTexts
{
    public static OAuthBrowserPage BrowserPage(Localizer localizer) =>
        new(localizer["oauth.browser.title"], localizer["oauth.browser.success"], localizer["oauth.browser.failure"]);

    public static string ProviderName(OAuthProvider provider, Localizer localizer) => localizer[$"oauth.provider.{provider}"];

    public static string Waiting(OAuthProvider provider, Localizer localizer) =>
        localizer.Format("oauth.waiting", ("provider", ProviderName(provider, localizer)));

    public static string Describe(OAuthSignInResult result, OAuthProvider provider, Localizer localizer)
    {
        var name = ProviderName(provider, localizer);
        return result.Status switch
        {
            OAuthSignInStatus.AuthorizationFailed => localizer.Format($"oauth.error.{result.Error ?? OAuthError.ProtocolError}", ("provider", name)),
            OAuthSignInStatus.ConnectionFailed => localizer.Format(
                "oauth.status.ConnectionFailed",
                ("provider", name),
                ("reason", localizer[$"probe.outcome.{FirstFailure(result.Report)}"])),
            OAuthSignInStatus.WrongAccount => localizer.Format("oauth.status.WrongAccount", ("address", result.Account?.EmailAddress ?? string.Empty)),
            _ => localizer.Format($"oauth.status.{result.Status}", ("provider", name)),
        };
    }

    private static ProbeOutcome FirstFailure(ConnectionTestReport? report) =>
        report?.Incoming is { Succeeded: false } incoming ? incoming.Outcome
        : report?.Outgoing is { Succeeded: false } outgoing ? outgoing.Outcome
        : ProbeOutcome.ProtocolError;
}
