// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Accounts;

/// <summary>Result of a connection attempt to one mail server, as a translatable code.</summary>
public enum ProbeOutcome
{
    Success,
    AuthenticationFailed,
    CertificateRejected,
    TlsUnavailable,
    Unreachable,
    Timeout,
    ProtocolError,
}
