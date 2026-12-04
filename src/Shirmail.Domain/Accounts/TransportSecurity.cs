// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

/// <summary>
/// How the connection to a mail server is secured. There is deliberately no
/// unencrypted option: Shirmail never sends credentials in clear text.
/// </summary>
public enum TransportSecurity
{
    /// <summary>TLS from the first byte (IMAPS 993, SMTPS 465).</summary>
    SslOnConnect,

    /// <summary>Plain connection upgraded with a mandatory STARTTLS (IMAP 143, submission 587).</summary>
    StartTls,
}
