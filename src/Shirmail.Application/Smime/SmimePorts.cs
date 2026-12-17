// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Smime;

/// <summary>What a certificate says, read from its public part only (no key material).</summary>
public sealed record SmimeCertificate(
    string Sha256,
    string Subject,
    IReadOnlyList<string> Addresses,
    string Issuer,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    bool CanSign,
    bool CanEncrypt,
    bool HasPrivateKey)
{
    /// <summary>The certificate itself (DER), public: lets a verified signer be saved for encryption.</summary>
    public byte[] Der { get; init; } = [];

    public bool Covers(string address) =>
        Addresses.Any(a => string.Equals(a, address?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>How far a certificate can be trusted on this device, checked without any network access.</summary>
public enum SmimeTrust
{
    /// <summary>The chain ends at a trusted authority and the dates are valid.</summary>
    Trusted,

    /// <summary>The chain does not end at an authority trusted by this system or added in Shirmail.</summary>
    UnknownAuthority,

    Expired,

    NotYetValid,

    /// <summary>A revocation list known to this device lists the certificate.</summary>
    Revoked,

    /// <summary>Malformed, wrong signature in the chain, or forbidden usage.</summary>
    Invalid,
}

/// <summary>
/// The result of a trust check. <see cref="RevocationChecked"/> is false when no revocation list was available offline:
/// Shirmail never asks a server when a message is opened, so the state stays unknown instead of being guessed.
/// </summary>
public sealed record SmimeTrustReport(SmimeTrust Trust, bool RevocationChecked)
{
    public bool IsTrusted => Trust == SmimeTrust.Trusted;
}

/// <summary>One certificate with its private key, kept for an account.</summary>
public sealed record SmimeIdentity(
    SmimeCertificate Certificate,
    SmimeTrustReport Trust,
    bool SignsNewMessages,
    bool ReceivesEncryptedMessages,
    DateTimeOffset AddedAt)
{
    /// <summary>Kept only to read older encrypted messages: not used for anything new.</summary>
    public bool IsRetired => !SignsNewMessages && !ReceivesEncryptedMessages;
}

/// <summary>A correspondent's public certificate, used to encrypt for them.</summary>
public sealed record SmimeRecipientCertificate(string Address, SmimeCertificate Certificate, SmimeTrustReport Trust, DateTimeOffset AddedAt);

public enum SmimeFileKind
{
    /// <summary>A .p12/.pfx file with a private key, for one of the user's own accounts.</summary>
    PersonalIdentity,

    /// <summary>A .cer/.crt/.pem file: a correspondent's public certificate.</summary>
    PublicCertificate,
}

public enum SmimeFileError
{
    None,
    Unreadable,
    WrongPassword,
    NoPrivateKey,
    NoCertificate,
    TooLarge,
}

/// <summary>What a file holds, shown before anything is saved.</summary>
public sealed record SmimeFilePreview(SmimeFileError Error, SmimeFileKind Kind, SmimeCertificate? Certificate, SmimeTrustReport? Trust)
{
    public bool IsValid => Error == SmimeFileError.None && Certificate is not null;
}

public enum SmimeRecipientImportStatus
{
    Added,

    /// <summary>Another certificate is already saved for this address: replacing it needs a confirmation with both fingerprints.</summary>
    NeedsConfirmation,

    /// <summary>The certificate is not for this address, or cannot encrypt.</summary>
    NotUsable,
}

public sealed record SmimeRecipientImport(SmimeRecipientImportStatus Status, SmimeRecipientCertificate? Existing, SmimeCertificate? Imported);

/// <summary>
/// Port to the S/MIME keys and certificates kept on this device. Private keys never leave the adapter: they are stored
/// encrypted with a key held by the system credential store, one per account, and an import password is never kept.
/// </summary>
public interface ISmimeKeyStore
{
    /// <summary>Reads a file without saving anything; <paramref name="password"/> is needed only for a .p12/.pfx file.</summary>
    Task<SmimeFilePreview> InspectAsync(byte[] file, string? password, CancellationToken cancellationToken);

    Task<IReadOnlyList<SmimeIdentity>> ListIdentitiesAsync(AccountId accountId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves a personal certificate for an account and makes it the one used for new messages (for what its key usages allow).
    /// The identities it replaces are kept to read older messages. Nothing changes when the import fails.
    /// </summary>
    Task<SmimeIdentity> AddIdentityAsync(AccountId accountId, byte[] pkcs12, string password, CancellationToken cancellationToken);

    /// <summary>Chooses which identity signs new messages and which one receives encrypted messages (null: none).</summary>
    Task SetRolesAsync(AccountId accountId, string? signingSha256, string? encryptionSha256, CancellationToken cancellationToken);

    /// <summary>Deletes an identity and its private key for good: messages encrypted for it can no longer be read.</summary>
    Task DeleteIdentityAsync(AccountId accountId, string sha256, CancellationToken cancellationToken);

    /// <summary>Deletes every identity of an account (the account is removed).</summary>
    Task DeleteAccountAsync(AccountId accountId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SmimeRecipientCertificate>> ListRecipientsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Saves a correspondent's certificate for <paramref name="address"/>. When one is already saved for it, nothing
    /// changes unless <paramref name="replace"/> is true (after the user compared the fingerprints).
    /// </summary>
    Task<SmimeRecipientImport> AddRecipientAsync(string address, byte[] certificate, bool replace, CancellationToken cancellationToken);

    Task RemoveRecipientAsync(string address, CancellationToken cancellationToken);

    /// <summary>Whether new messages of the account start signed and encrypted (both off until the user turns them on).</summary>
    Task<SmimeDefaults> GetDefaultsAsync(AccountId accountId, CancellationToken cancellationToken);

    Task SetDefaultsAsync(AccountId accountId, SmimeDefaults defaults, CancellationToken cancellationToken);

    /// <summary>Authorities the user chose to trust in Shirmail, on top of the system's (never added on its own).</summary>
    Task<IReadOnlyList<SmimeCertificate>> ListAuthoritiesAsync(CancellationToken cancellationToken);

    /// <summary>Trusts an authority certificate in Shirmail only (the system store is never changed). False: not an authority.</summary>
    Task<bool> AddAuthorityAsync(byte[] certificate, CancellationToken cancellationToken);

    Task RemoveAuthorityAsync(string sha256, CancellationToken cancellationToken);

    /// <summary>Keeps a revocation list (.crl) to check certificates offline. False: unreadable.</summary>
    Task<bool> AddRevocationListAsync(byte[] revocationList, CancellationToken cancellationToken);
}

/// <summary>The account's choice for new messages; each message can then change it.</summary>
public sealed record SmimeDefaults(bool Sign, bool Encrypt)
{
    public static SmimeDefaults Off { get; } = new(false, false);
}

public enum SmimeProblem
{
    /// <summary>Signing is asked but the account has no identity chosen to sign.</summary>
    NoSigningIdentity,

    /// <summary>The signing identity is expired, revoked, untrusted, or not made for signing.</summary>
    SigningIdentityUnusable,

    /// <summary>Encryption is asked but the account has no certificate to read its own copy.</summary>
    NoOwnEncryptionCertificate,

    OwnEncryptionCertificateUnusable,

    /// <summary>No certificate is saved for a recipient.</summary>
    NoRecipientCertificate,

    RecipientCertificateUnusable,

    /// <summary>The system credential store holding the key protection is locked or unavailable.</summary>
    KeysLocked,
}

/// <summary>One reason why a protected message cannot leave now; <see cref="Address"/> names the recipient concerned.</summary>
public sealed record SmimeIssue(SmimeProblem Problem, string? Address = null, SmimeTrust? Trust = null);

/// <summary>The keys could not be used (store locked, file damaged); nothing was sent.</summary>
public sealed class SmimeKeysUnavailableException : Exception
{
    public SmimeKeysUnavailableException()
    {
    }

    public SmimeKeysUnavailableException(string message)
        : base(message)
    {
    }

    public SmimeKeysUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Signs and encrypts complete outgoing MIME (RFC 8551): sign first, then encrypt.</summary>
public interface ISmimeProtector
{
    /// <summary>What prevents signing or encrypting for these recipients now (empty: ready).</summary>
    Task<IReadOnlyList<SmimeIssue>> CheckAsync(AccountId accountId, string senderAddress, bool sign, bool encrypt, IReadOnlyList<string> recipients, CancellationToken cancellationToken);

    /// <summary>
    /// Protects <paramref name="mime"/>: signed with the account's signing identity when <paramref name="sign"/>, then
    /// encrypted for <paramref name="encryptFor"/> and the sender's own certificate when it is not null. Throws
    /// <see cref="SmimeProtectionException"/> when a key or certificate cannot be used: never returns the message unprotected.
    /// </summary>
    Task<byte[]> ProtectAsync(AccountId accountId, string senderAddress, byte[] mime, bool sign, IReadOnlyList<string>? encryptFor, CancellationToken cancellationToken);
}

/// <summary>The message could not be protected: it is not sent.</summary>
public sealed class SmimeProtectionException : Exception
{
    public SmimeProtectionException()
    {
    }

    public SmimeProtectionException(string message)
        : base(message)
    {
    }

    public SmimeProtectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public SmimeProtectionException(IReadOnlyList<SmimeIssue> issues)
        : base("The message cannot be protected: " + string.Join(", ", issues.Select(i => i.Problem)))
    {
        Issues = issues;
    }

    public SmimeProtectionException(IReadOnlyList<SmimeIssue> issues, Exception innerException)
        : base("The message cannot be protected: " + string.Join(", ", issues.Select(i => i.Problem)), innerException)
    {
        Issues = issues;
    }

    public IReadOnlyList<SmimeIssue> Issues { get; } = [];
}

public enum SmimeEncryptionState
{
    NotEncrypted,
    Decrypted,

    /// <summary>None of the account's keys can open it (yet): the message stays as received, ready for a new attempt.</summary>
    NoKey,

    /// <summary>The keys are in the system credential store, which is locked or unavailable.</summary>
    KeysLocked,

    /// <summary>Damaged or unsupported content.</summary>
    Failed,
}

public enum SmimeSignatureState
{
    /// <summary>The signed content is exactly what the signer signed.</summary>
    Valid,

    /// <summary>The content was changed after signing, or the signature does not match it.</summary>
    Invalid,

    /// <summary>The signature cannot be checked (unsupported algorithm, damaged data).</summary>
    Unverifiable,
}

/// <summary>
/// One signature, checked on three separate points: the content is intact (<see cref="State"/>), the certificate can be
/// trusted (<see cref="Trust"/>), and it belongs to the sender shown in From (<see cref="MatchesSender"/>).
/// </summary>
public sealed record SmimeSignature(SmimeSignatureState State, SmimeCertificate? Signer, SmimeTrustReport? Trust, bool MatchesSender, DateTimeOffset? SignedAt);

public enum SmimeReadFailure
{
    None,
    TooLarge,
    TooDeep,
    Malformed,
    TimedOut,
}

/// <summary>
/// A protected message as read on this device. <see cref="Content"/> is the inner message, sanitized like any other;
/// when it was decrypted it lives in memory only and is never cached, indexed or logged.
/// </summary>
public sealed record SmimeReadResult(
    SmimeEncryptionState Encryption,
    IReadOnlyList<SmimeSignature> Signatures,
    RemoteContent? Content,
    SmimeReadFailure Failure = SmimeReadFailure.None)
{
    public bool IsSigned => Signatures.Count > 0;
}

/// <summary>Verifies and decrypts received S/MIME messages from their original bytes.</summary>
public interface ISmimeReader
{
    Task<SmimeReadResult> ReadAsync(AccountId accountId, byte[] protectedMime, string? fromAddress, CancellationToken cancellationToken);

    /// <summary>Writes the attachment at <paramref name="index"/> (in the order of <see cref="RemoteContent.Attachments"/>) of the inner message.</summary>
    Task<bool> CopyAttachmentAsync(AccountId accountId, byte[] protectedMime, int index, Stream destination, CancellationToken cancellationToken);
}

/// <summary>A personal certificate file could not be imported; nothing was changed.</summary>
public sealed class SmimeImportException : Exception
{
    public SmimeImportException()
    {
    }

    public SmimeImportException(string message)
        : base(message)
    {
    }

    public SmimeImportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public SmimeImportException(SmimeFileError error)
        : base("Certificate import failed: " + error)
    {
        Error = error;
    }

    public SmimeFileError Error { get; }
}
