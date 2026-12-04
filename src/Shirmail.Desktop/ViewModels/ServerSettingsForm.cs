// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The server fields shared by "Add an account" and the settings of an account: security choices, default
/// ports, the port typed, and what a connection test says about each server.
/// </summary>
public static class ServerSettingsForm
{
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    /// <summary>The security choices offered for a server (each one to dispose with its form).</summary>
    public static IReadOnlyList<OptionItem<TransportSecurity>> SecurityOptions(Localizer localizer) =>
    [
        new(TransportSecurity.SslOnConnect, "account.security.SslOnConnect", localizer),
        new(TransportSecurity.StartTls, "account.security.StartTls", localizer),
    ];

    public static decimal DefaultPort(ServerRole role, TransportSecurity security) => (role, security) switch
    {
        (ServerRole.Incoming, TransportSecurity.SslOnConnect) => 993,
        (ServerRole.Incoming, _) => 143,
        (_, TransportSecurity.SslOnConnect) => 465,
        _ => 587,
    };

    /// <summary>
    /// The port after the security changed: the default of the new security when the port was the default of
    /// the old one, or empty; a port the user typed is kept.
    /// </summary>
    public static decimal? SwapDefaultPort(ServerRole role, OptionItem<TransportSecurity>? oldValue, OptionItem<TransportSecurity> newValue, decimal? current)
    {
        ArgumentNullException.ThrowIfNull(newValue);
        return oldValue is null || current is null || current == DefaultPort(role, oldValue.Value)
            ? DefaultPort(role, newValue.Value)
            : current;
    }

    /// <summary>The port typed, or 0 (refused by the validation of the settings) when empty, fractional or out of 1–65535.</summary>
    public static int ToPort(decimal? value) =>
        value is { } port && port == decimal.Truncate(port) && port is >= MinPort and <= MaxPort ? (int)port : 0;

    /// <summary>What a test says about the incoming and the outgoing server (empty for a server not tested).</summary>
    public static (string Incoming, string Outgoing) ResultTexts(ConnectionTestReport? report, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return (
            report?.Incoming is { } incoming ? localizer.Format("probe.incoming", ("result", localizer[$"probe.outcome.{incoming.Outcome}"])) : string.Empty,
            report?.Outgoing is { } outgoing ? localizer.Format("probe.outgoing", ("result", localizer[$"probe.outcome.{outgoing.Outcome}"])) : string.Empty);
    }

    /// <summary>The fields a test found wrong, as messages.</summary>
    public static IEnumerable<string> ValidationTexts(ConnectionTestReport? report, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return report is null ? [] : report.ValidationErrors.Select(error => localizer[$"account.invalid.{error.Role}.{error.Field}"]);
    }
}
