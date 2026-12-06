// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

public sealed class SecureConnectionTests
{
    [Theory]
    [InlineData(X509ChainStatusFlags.RevocationStatusUnknown)]
    [InlineData(X509ChainStatusFlags.OfflineRevocation)]
    [InlineData(X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation)]
    public void A_revocation_status_that_cannot_be_found_out_does_not_reject_the_chain(X509ChainStatusFlags flags) =>
        Assert.True(SecureConnection.IsRevocationUnknown(flags));

    [Theory]
    [InlineData(X509ChainStatusFlags.NoError)]
    [InlineData(X509ChainStatusFlags.Revoked)]
    [InlineData(X509ChainStatusFlags.NotTimeValid)]
    [InlineData(X509ChainStatusFlags.UntrustedRoot)]
    [InlineData(X509ChainStatusFlags.PartialChain)]
    [InlineData(X509ChainStatusFlags.NotSignatureValid)]
    [InlineData(X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.UntrustedRoot)]
    public void Any_other_fault_of_the_chain_still_rejects_it(X509ChainStatusFlags flags) =>
        Assert.False(SecureConnection.IsRevocationUnknown(flags));

    [Theory]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch)]
    [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch)]
    public void A_wrong_name_or_a_missing_certificate_is_never_excused(SslPolicyErrors errors) =>
        Assert.False(SecureConnection.OnlyRevocationUnknown(errors, null));
}
