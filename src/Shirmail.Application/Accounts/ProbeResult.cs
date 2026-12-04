// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Accounts;

/// <summary>Non-secret description of a server certificate, shown before the user decides to trust it.</summary>
public sealed record ServerCertificateInfo(
    string Subject,
    string Issuer,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    string Sha256Fingerprint);

/// <summary>Outcome of a probe; carries the rejected certificate so the user can inspect it.</summary>
public sealed record ProbeResult(ProbeOutcome Outcome, ServerCertificateInfo? RejectedCertificate = null)
{
    public static readonly ProbeResult Success = new(ProbeOutcome.Success);

    public bool Succeeded => Outcome == ProbeOutcome.Success;

    public static implicit operator ProbeResult(ProbeOutcome outcome) => new(outcome);

    public static ProbeResult FromProbeOutcome(ProbeOutcome outcome) => new(outcome);
}
