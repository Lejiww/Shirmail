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
        if (ex is SslHandshakeException)
        {
            // What broke the TLS handshake: the exceptions beneath it, with their messages (no secret reaches them).
            var causes = new List<string> { ex.GetType().Name };
            for (var inner = ex.InnerException; inner is not null && causes.Count < 5; inner = inner.InnerException)
            {
                causes.Add(string.IsNullOrWhiteSpace(inner.Message) ? inner.GetType().Name : $"{inner.GetType().Name}: {Printable(inner.Message)}");
            }

            return string.Join(" <- ", causes);
        }

        if (ex is not AuthenticationException || string.IsNullOrWhiteSpace(ex.Message))
        {
            return ex.GetType().Name;
        }

        return $"{ex.GetType().Name}: {Printable(ex.Message)}";
    }

    private static string Printable(string message) =>
        new string([.. message.Take(160).Select(c => c is >= ' ' and <= '~' ? c : ' ')]).Trim();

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
