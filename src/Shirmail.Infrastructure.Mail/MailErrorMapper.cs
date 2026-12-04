// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net.Sockets;
using MailKit;
using MailKit.Security;
using Shirmail.Application.Accounts;

namespace Shirmail.Infrastructure.Mail;

/// <summary>Maps MailKit and network exceptions to translatable outcomes.</summary>
internal static class MailErrorMapper
{
    public static bool IsExpected(Exception ex) =>
        ex is OperationCanceledException or TimeoutException or AuthenticationException or SslHandshakeException
            or NotSupportedException or SocketException or IOException or ProtocolException or CommandException
            or ServiceNotConnectedException or ServiceNotAuthenticatedException or FolderNotFoundException or FolderNotOpenException;

    /// <summary>
    /// Server reply carried by an authentication failure (for example "Invalid credentials" or a
    /// scope problem), reduced to printable ASCII and truncated, for diagnostics in the logs. Servers
    /// never echo the secret; other exceptions are described by their type only.
    /// </summary>
    public static string Describe(Exception ex)
    {
        if (ex is not AuthenticationException || string.IsNullOrWhiteSpace(ex.Message))
        {
            return ex.GetType().Name;
        }

        var text = new string([.. ex.Message.Take(160).Select(c => c is >= ' ' and <= '~' ? c : ' ')]);
        return $"{ex.GetType().Name}: {text.Trim()}";
    }

    public static ProbeOutcome Classify(Exception ex, SecureConnection tls, bool timedOut)
    {
        if (tls.CertificateWasRejected)
        {
            return ProbeOutcome.CertificateRejected;
        }

        return ex switch
        {
            OperationCanceledException or TimeoutException => ProbeOutcome.Timeout,
            _ when timedOut => ProbeOutcome.Timeout,
            AuthenticationException => ProbeOutcome.AuthenticationFailed,
            SslHandshakeException => ProbeOutcome.TlsUnavailable,
            NotSupportedException => ProbeOutcome.TlsUnavailable,
            SocketException => ProbeOutcome.Unreachable,
            IOException { InnerException: SocketException } => ProbeOutcome.Unreachable,
            ServiceNotConnectedException => ProbeOutcome.Unreachable,
            _ => ProbeOutcome.ProtocolError,
        };
    }
}
