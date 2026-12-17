// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MimeKit;
using MimeKit.Cryptography;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Utilities.Collections;
using Shirmail.Application.Mail;
using Shirmail.Application.Smime;
using Shirmail.Domain.Accounts;
using BcCertificate = Org.BouncyCastle.X509.X509Certificate;

namespace Shirmail.Infrastructure.Mail.Smime;

/// <summary>
/// S/MIME with MimeKit (RFC 8551): SHA-256 signatures, AES encryption only (no fallback to older algorithms), signing
/// before encrypting. Reading works on the original bytes, with limits on size, nesting and time; only a signature that
/// covers the whole body is reported, never one found deeper in the message.
/// </summary>
public sealed class MimeKitSmime : ISmimeProtector, ISmimeReader
{
    /// <summary>Largest protected message read (it is held in memory while it is opened).</summary>
    public const int MaxProtectedBytes = 50 * 1024 * 1024;

    /// <summary>Most S/MIME layers unwrapped (signed, encrypted, signed again…).</summary>
    public const int MaxLayers = 4;

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
    private static readonly EncryptionAlgorithm[] Allowed = [EncryptionAlgorithm.Aes256, EncryptionAlgorithm.Aes192, EncryptionAlgorithm.Aes128];

    private readonly FileSmimeKeyStore _store;
    private readonly TimeProvider _time;

    public MimeKitSmime(FileSmimeKeyStore store, TimeProvider? time = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<SmimeIssue>> CheckAsync(AccountId accountId, string senderAddress, bool sign, bool encrypt, IReadOnlyList<string> recipients, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        var issues = new List<SmimeIssue>();
        if (!sign && !encrypt)
        {
            return issues;
        }

        var material = await _store.TrustMaterialAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var identities = await _store.PublicIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (sign)
        {
            var signing = identities.FirstOrDefault(i => i.Signs);
            if (signing.Certificate is null)
            {
                issues.Add(new SmimeIssue(SmimeProblem.NoSigningIdentity, senderAddress));
            }
            else if (Unusable(signing.Certificate, signing.Chain, material, now, senderAddress, forSigning: true) is { } trust)
            {
                issues.Add(new SmimeIssue(SmimeProblem.SigningIdentityUnusable, senderAddress, trust));
            }
        }

        if (encrypt)
        {
            var own = identities.FirstOrDefault(i => i.Receives);
            if (own.Certificate is null)
            {
                issues.Add(new SmimeIssue(SmimeProblem.NoOwnEncryptionCertificate, senderAddress));
            }
            else if (Unusable(own.Certificate, own.Chain, material, now, senderAddress, forSigning: false) is { } trust)
            {
                issues.Add(new SmimeIssue(SmimeProblem.OwnEncryptionCertificateUnusable, senderAddress, trust));
            }

            foreach (var address in recipients.Select(r => r.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal))
            {
                var certificate = await _store.RecipientCertificateAsync(address, cancellationToken).ConfigureAwait(false);
                if (certificate is null)
                {
                    issues.Add(new SmimeIssue(SmimeProblem.NoRecipientCertificate, address));
                }
                else if (Unusable(certificate, [], material, now, address, forSigning: false) is { } trust)
                {
                    issues.Add(new SmimeIssue(SmimeProblem.RecipientCertificateUnusable, address, trust));
                }
            }
        }

        return issues;
    }

    /// <summary>Null when the certificate can be used for a new message; else why not (<see cref="SmimeTrust.Invalid"/> for a wrong usage or address).</summary>
    private static SmimeTrust? Unusable(BcCertificate certificate, IReadOnlyList<BcCertificate> chain, TrustMaterial material, DateTimeOffset now, string address, bool forSigning)
    {
        var described = SmimeCertificates.Describe(certificate, forSigning);
        if (!described.Covers(address) || (forSigning ? !described.CanSign : !described.CanEncrypt))
        {
            return SmimeTrust.Invalid;
        }

        var report = SmimeCertificates.Evaluate(certificate, chain, material, now);
        return report.IsTrusted ? null : report.Trust;
    }

    public async Task<byte[]> ProtectAsync(AccountId accountId, string senderAddress, byte[] mime, bool sign, IReadOnlyList<string>? encryptFor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mime);
        var encrypt = encryptFor is not null;
        if (!sign && !encrypt)
        {
            return mime;
        }

        var issues = await CheckAsync(accountId, senderAddress, sign, encrypt, encryptFor ?? [], cancellationToken).ConfigureAwait(false);
        if (issues.Count > 0)
        {
            throw new SmimeProtectionException(issues);
        }

        IReadOnlyList<LoadedIdentity> identities;
        try
        {
            identities = await _store.LoadIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false);
        }
        catch (SmimeKeysUnavailableException ex)
        {
            throw new SmimeProtectionException([new SmimeIssue(SmimeProblem.KeysLocked, senderAddress)], ex);
        }

        var recipients = new List<BcCertificate>();
        if (encryptFor is not null)
        {
            foreach (var address in encryptFor.Select(r => r.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal))
            {
                recipients.Add(await _store.RecipientCertificateAsync(address, cancellationToken).ConfigureAwait(false)
                               ?? throw new SmimeProtectionException([new SmimeIssue(SmimeProblem.NoRecipientCertificate, address)]));
            }
        }

        return await Task.Run(() => Protect(mime, sign ? identities.First(i => i.SignsNewMessages) : null, encrypt ? identities.First(i => i.ReceivesEncryptedMessages) : null, recipients), cancellationToken).ConfigureAwait(false);
    }

    private static byte[] Protect(byte[] mime, LoadedIdentity? signer, LoadedIdentity? own, List<BcCertificate> recipients)
    {
        using var input = new MemoryStream(mime, writable: false);
        var message = MimeMessage.Load(input);
        using var context = new KeyContext([]);
        var body = message.Body ?? throw new SmimeProtectionException("The message has no body");
        if (signer is not null)
        {
            var cms = new CmsSigner([signer.Certificate, .. signer.Chain], signer.PrivateKey) { DigestAlgorithm = DigestAlgorithm.Sha256 };
            body = MultipartSigned.Create(context, cms, body);
        }

        if (own is not null)
        {
            var collection = new CmsRecipientCollection();
            foreach (var certificate in recipients.Append(own.Certificate).DistinctBy(SmimeCertificates.Sha256Of))
            {
                collection.Add(new CmsRecipient(certificate) { EncryptionAlgorithms = Allowed });
            }

            body = ApplicationPkcs7Mime.Encrypt(context, collection, body);
        }

        message.Body = body;
        using var output = new MemoryStream();
        var format = FormatOptions.Default.Clone();
        format.NewLineFormat = NewLineFormat.Dos;
        message.WriteTo(format, output);
        return output.ToArray();
    }

    public async Task<SmimeReadResult> ReadAsync(AccountId accountId, byte[] protectedMime, string? fromAddress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(protectedMime);
        if (protectedMime.Length > MaxProtectedBytes)
        {
            return new SmimeReadResult(SmimeEncryptionState.NotEncrypted, [], null, SmimeReadFailure.TooLarge);
        }

        var opened = await OpenAsync(accountId, protectedMime, fromAddress, cancellationToken).ConfigureAwait(false);
        return opened.Result with
        {
            Content = opened.Inner is { } inner ? MailKitImapSession.ContentOf(inner) : null,
        };
    }

    public async Task<bool> CopyAttachmentAsync(AccountId accountId, byte[] protectedMime, int index, Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(protectedMime);
        ArgumentNullException.ThrowIfNull(destination);
        if (protectedMime.Length > MaxProtectedBytes || index < 0)
        {
            return false;
        }

        var opened = await OpenAsync(accountId, protectedMime, null, cancellationToken).ConfigureAwait(false);
        if (opened.Inner is null || MessageAttachments.Of(opened.Inner).ElementAtOrDefault(index) is not { } entity)
        {
            return false;
        }

        if (entity is MimePart { Content: { } content })
        {
            await content.DecodeToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        else if (entity is MessagePart { Message: { } attached })
        {
            await attached.WriteToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return false;
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<(SmimeReadResult Result, MimeMessage? Inner)> OpenAsync(AccountId accountId, byte[] raw, string? fromAddress, CancellationToken cancellationToken)
    {
        IReadOnlyList<LoadedIdentity>? identities = null;
        var keysLocked = false;
        if (LooksEncrypted(raw))
        {
            try
            {
                identities = await _store.LoadIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false);
            }
            catch (SmimeKeysUnavailableException)
            {
                keysLocked = true;
            }
        }

        var material = await _store.TrustMaterialAsync(cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReadTimeout);
        var work = Task.Run(() => Open(raw, identities ?? [], keysLocked, material, fromAddress, timeout.Token), timeout.Token);
        try
        {
            return await work.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (new SmimeReadResult(SmimeEncryptionState.NotEncrypted, [], null, SmimeReadFailure.TimedOut), null);
        }
    }

    /// <summary>Cheap test on the outer Content-Type: the keys are loaded only for an encrypted message.</summary>
    private static bool LooksEncrypted(byte[] raw)
    {
        using var stream = new MemoryStream(raw, writable: false);
        try
        {
            var headers = HeaderList.Load(stream);
            return ContentType.TryParse(headers[HeaderId.ContentType] ?? string.Empty, out var type) && IsPkcs7Mime(type)
                   && !string.Equals(type.Parameters["smime-type"], "signed-data", StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsPkcs7Mime(ContentType type) =>
        type.IsMimeType("application", "pkcs7-mime") || type.IsMimeType("application", "x-pkcs7-mime");

    private (SmimeReadResult, MimeMessage?) Open(byte[] raw, IReadOnlyList<LoadedIdentity> identities, bool keysLocked, TrustMaterial material, string? fromAddress, CancellationToken cancellationToken)
    {
        MimeMessage message;
        try
        {
            using var stream = new MemoryStream(raw, writable: false);
            message = MimeMessage.Load(stream, cancellationToken);
        }
        catch (FormatException)
        {
            return (new SmimeReadResult(SmimeEncryptionState.NotEncrypted, [], null, SmimeReadFailure.Malformed), null);
        }

        using var context = new KeyContext(identities);
        var signatures = new List<SmimeSignature>();
        var encryption = SmimeEncryptionState.NotEncrypted;
        var entity = message.Body;
        for (var layer = 0; ; layer++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (layer > MaxLayers)
            {
                return (new SmimeReadResult(encryption, signatures, null, SmimeReadFailure.TooDeep), null);
            }

            if (entity is MultipartSigned signed && signed.Count >= 2)
            {
                signatures.AddRange(Verify(() => signed.Verify(context, cancellationToken), CertificatesOf(signed[1]), material, fromAddress));
                entity = signed[0];
                continue;
            }

            if (entity is ApplicationPkcs7Mime pkcs7)
            {
                switch (pkcs7.SecureMimeType)
                {
                    case SecureMimeType.EnvelopedData:
                    case SecureMimeType.AuthEnvelopedData:
                        if (keysLocked)
                        {
                            return (new SmimeReadResult(SmimeEncryptionState.KeysLocked, signatures, null), null);
                        }

                        try
                        {
                            entity = pkcs7.Decrypt(context, cancellationToken);
                            encryption = SmimeEncryptionState.Decrypted;
                        }
                        catch (PrivateKeyNotFoundException)
                        {
                            return (new SmimeReadResult(SmimeEncryptionState.NoKey, signatures, null), null);
                        }
                        catch (Exception ex) when (ex is CmsException or FormatException or InvalidCipherTextException or IOException or ArgumentException or NotSupportedException)
                        {
                            // No key of this account matched any recipient: unreadable here, not damaged.
                            return (new SmimeReadResult(context.KeyFound ? SmimeEncryptionState.Failed : SmimeEncryptionState.NoKey, signatures, null), null);
                        }

                        continue;
                    case SecureMimeType.SignedData:
                        MimeEntity? inner = null;
                        signatures.AddRange(Verify(() => pkcs7.Verify(context, out inner, cancellationToken), CertificatesOf(pkcs7), material, fromAddress));
                        if (inner is null)
                        {
                            return (new SmimeReadResult(encryption, signatures, null, SmimeReadFailure.Malformed), null);
                        }

                        entity = inner;
                        continue;
                }
            }

            break;
        }

        // The inner message keeps the outer headers (sender, recipients, subject), with the content that was protected.
        var result = new MimeMessage(message.Headers.Where(h => h.Id is not HeaderId.ContentType and not HeaderId.ContentTransferEncoding and not HeaderId.ContentDisposition));
        result.Body = entity;
        return (new SmimeReadResult(encryption, signatures, null), result);
    }

    private List<SmimeSignature> Verify(Func<DigitalSignatureCollection> verify, IReadOnlyList<BcCertificate> embedded, TrustMaterial material, string? fromAddress)
    {
        DigitalSignatureCollection collection;
        try
        {
            collection = verify();
        }
        catch (Exception ex) when (ex is CmsException or FormatException or IOException or ArgumentException or NotSupportedException or Org.BouncyCastle.Security.GeneralSecurityException)
        {
            return [new SmimeSignature(SmimeSignatureState.Unverifiable, null, null, false, null)];
        }

        var signatures = new List<SmimeSignature>();
        foreach (var signature in collection.OfType<SecureMimeDigitalSignature>())
        {
            SmimeSignatureState state;
            try
            {
                // The content against the signature only: trust and identity are checked separately below.
                state = signature.Verify(true) ? SmimeSignatureState.Valid : SmimeSignatureState.Invalid;
            }
            catch (DigitalSignatureVerifyException)
            {
                state = SmimeSignatureState.Invalid;
            }
            catch (Exception ex) when (ex is NotSupportedException or CmsException or Org.BouncyCastle.Security.GeneralSecurityException)
            {
                state = SmimeSignatureState.Unverifiable;
            }

            var certificate = (signature.SignerCertificate as SecureMimeDigitalCertificate)?.Certificate;
            if (certificate is null)
            {
                signatures.Add(new SmimeSignature(state == SmimeSignatureState.Valid ? SmimeSignatureState.Unverifiable : state, null, null, false, null));
                continue;
            }

            var now = _time.GetUtcNow();
            DateTimeOffset? signedAt = signature.CreationDate == default ? null : new DateTimeOffset(DateTime.SpecifyKind(signature.CreationDate, DateTimeKind.Utc));

            // Checked at the signing time it gives, unless that time is in the future (a claim, not a proof).
            var at = signedAt is { } claimed && claimed <= now ? claimed : now;
            var described = SmimeCertificates.Describe(certificate, false);
            signatures.Add(new SmimeSignature(
                state,
                described,
                SmimeCertificates.Evaluate(certificate, embedded.Where(c => !c.Equals(certificate)), material, at),
                fromAddress is not null && described.Covers(fromAddress),
                signedAt));
        }

        return signatures.Count > 0 ? signatures : [new SmimeSignature(SmimeSignatureState.Unverifiable, null, null, false, null)];
    }

    /// <summary>The certificates carried by a signature (signer and intermediates), to build its chain.</summary>
    private static IReadOnlyList<BcCertificate> CertificatesOf(MimeEntity entity)
    {
        if (entity is not MimePart { Content: { } content })
        {
            return [];
        }

        try
        {
            using var buffer = new MemoryStream();
            content.DecodeTo(buffer);
            var data = new CmsSignedData(buffer.ToArray());
            return [.. data.GetCertificates().EnumerateMatches(null)];
        }
        catch (Exception ex) when (ex is CmsException or IOException or ArgumentException or InvalidCastException)
        {
            return [];
        }
    }

    /// <summary>
    /// A context holding only the keys of one operation. No certificate store, no trusted anchors: trust is checked by
    /// <see cref="SmimeCertificates"/>, and MimeKit is asked for the signature value only.
    /// </summary>
    private sealed class KeyContext : TemporarySecureMimeContext
    {
        private readonly IReadOnlyList<LoadedIdentity> _identities;

        /// <summary>A key of the account matched one of the recipients of the message being decrypted.</summary>
        public bool KeyFound { get; private set; }

        public KeyContext(IReadOnlyList<LoadedIdentity> identities)
        {
            _identities = identities;
            foreach (var algorithm in new[] { EncryptionAlgorithm.TripleDes, EncryptionAlgorithm.RC2128, EncryptionAlgorithm.RC264, EncryptionAlgorithm.RC240, EncryptionAlgorithm.Des, EncryptionAlgorithm.Cast5, EncryptionAlgorithm.Idea, EncryptionAlgorithm.Blowfish, EncryptionAlgorithm.Twofish, EncryptionAlgorithm.Seed })
            {
                Disable(algorithm);
            }

            foreach (var digest in new[] { DigestAlgorithm.MD5, DigestAlgorithm.MD4, DigestAlgorithm.MD2, DigestAlgorithm.RipeMD160, DigestAlgorithm.Tiger192, DigestAlgorithm.Haval5160 })
            {
                Disable(digest);
            }
        }

        protected override AsymmetricKeyParameter GetPrivateKey(ISelector<BcCertificate> selector)
        {
            foreach (var identity in _identities)
            {
                if (selector.Match(identity.Certificate))
                {
                    KeyFound = true;
                    return identity.PrivateKey;
                }
            }

            return base.GetPrivateKey(selector)!;
        }
    }
}
