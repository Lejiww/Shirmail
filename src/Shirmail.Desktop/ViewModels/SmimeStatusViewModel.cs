// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Shirmail.Application.Smime;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

public enum SmimeSeverity
{
    Good,
    Neutral,
    Warning,
    Danger,
}

/// <summary>One line of the security state of a message: an icon, a colour token and a sentence (never colour alone).</summary>
public sealed record SmimeStatusLine(IconKind Icon, SmimeSeverity Severity, string Text)
{
    public string BrushKey => Severity switch
    {
        SmimeSeverity.Good => "Brush.Success",
        SmimeSeverity.Warning => "Brush.Warning",
        SmimeSeverity.Danger => "Brush.Error",
        _ => "Brush.Text.Secondary",
    };
}

/// <summary>
/// What was checked on a signed or encrypted message, in words: encryption, then each signature on three separate points
/// (content intact, certificate trusted, signer is the sender). Texts only, built from <see cref="SmimeReadResult"/>.
/// </summary>
public sealed class SmimeStatusViewModel
{
    public SmimeStatusViewModel(SmimeReadResult result, string? senderAddress, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(localizer);
        Result = result;
        var lines = new List<SmimeStatusLine>();
        switch (result.Encryption)
        {
            case SmimeEncryptionState.Decrypted:
                lines.Add(new(IconKind.Lock, SmimeSeverity.Good, localizer["smime.read.encrypted"]));
                break;
            case SmimeEncryptionState.NoKey:
                lines.Add(new(IconKind.Key, SmimeSeverity.Warning, localizer["smime.read.noKey"]));
                CanRetry = true;
                break;
            case SmimeEncryptionState.KeysLocked:
                lines.Add(new(IconKind.Key, SmimeSeverity.Warning, localizer["smime.read.keysLocked"]));
                CanRetry = true;
                break;
            case SmimeEncryptionState.Failed:
                lines.Add(new(IconKind.Error, SmimeSeverity.Danger, localizer["smime.read.decryptFailed"]));
                CanRetry = true;
                break;
        }

        if (result.Failure != SmimeReadFailure.None)
        {
            lines.Add(new(IconKind.Warning, SmimeSeverity.Warning, localizer[$"smime.read.failure.{result.Failure}"]));
        }

        var details = new List<string>();
        foreach (var signature in result.Signatures)
        {
            lines.AddRange(SignatureLines(signature, senderAddress, localizer));
            if (signature.Signer is { } signer)
            {
                details.Add(CertificateDetails(signer, signature.SignedAt, localizer));
            }
        }

        if (lines.Count > 0 && (result.IsSigned || result.Encryption == SmimeEncryptionState.Decrypted))
        {
            // The subject and the outer headers are not covered by S/MIME: said once, plainly.
            details.Add(localizer["smime.read.headersNote"]);
        }

        Lines = lines;
        DetailsText = string.Join("\n\n", details);

        // A trusted signer that is the sender and can receive encrypted mail: its certificate can be kept to write back encrypted.
        Suggested = result.Signatures.FirstOrDefault(s => s is { State: SmimeSignatureState.Valid, MatchesSender: true, Trust.IsTrusted: true, Signer.CanEncrypt: true })?.Signer;
    }

    public SmimeReadResult Result { get; }

    public IReadOnlyList<SmimeStatusLine> Lines { get; }

    public string DetailsText { get; }

    public bool HasDetails => DetailsText.Length > 0;

    /// <summary>The message could not be opened here yet; another attempt may work (key imported, store unlocked).</summary>
    public bool CanRetry { get; }

    /// <summary>The signer's certificate, offered to encrypt the answers (null: nothing to offer).</summary>
    public SmimeCertificate? Suggested { get; }

    /// <summary>The worst state shown, for the colour of the summary.</summary>
    public SmimeSeverity Severity => Lines.Count == 0 ? SmimeSeverity.Neutral : Lines.Max(l => l.Severity);

    private static IEnumerable<SmimeStatusLine> SignatureLines(SmimeSignature signature, string? sender, Localizer localizer)
    {
        var signer = signature.Signer?.Addresses.FirstOrDefault() ?? signature.Signer?.Subject ?? localizer["smime.read.unknownSigner"];
        switch (signature.State)
        {
            case SmimeSignatureState.Invalid:
                yield return new(IconKind.Error, SmimeSeverity.Danger, localizer["smime.read.signatureInvalid"]);
                yield break;
            case SmimeSignatureState.Unverifiable:
                yield return new(IconKind.Warning, SmimeSeverity.Warning, localizer["smime.read.signatureUnverifiable"]);
                yield break;
        }

        yield return new(IconKind.Signature, SmimeSeverity.Good, localizer.Format("smime.read.signatureValid", ("signer", signer)));
        if (signature.Trust is { } trust)
        {
            yield return trust.IsTrusted
                ? new(IconKind.Certificate, SmimeSeverity.Good, localizer["smime.read.trusted"])
                : new(IconKind.Warning, trust.Trust is SmimeTrust.Revoked ? SmimeSeverity.Danger : SmimeSeverity.Warning, localizer[$"smime.trust.{trust.Trust}"]);
            if (trust.IsTrusted && !trust.RevocationChecked)
            {
                yield return new(IconKind.Info, SmimeSeverity.Neutral, localizer["smime.read.revocationUnchecked"]);
            }
        }

        yield return signature.MatchesSender
            ? new(IconKind.User, SmimeSeverity.Good, localizer["smime.read.matchesSender"])
            : new(IconKind.Warning, SmimeSeverity.Danger, localizer.Format("smime.read.otherSender", ("signer", signer), ("sender", sender ?? string.Empty)));
    }

    internal static string CertificateDetails(SmimeCertificate certificate, DateTimeOffset? signedAt, Localizer localizer)
    {
        var lines = new List<string>
        {
            localizer.Format("smime.details.subject", ("value", certificate.Subject)),
            localizer.Format("smime.details.addresses", ("value", string.Join(", ", certificate.Addresses))),
            localizer.Format("smime.details.issuer", ("value", certificate.Issuer)),
            localizer.Format("smime.details.validity", ("from", DisplayFormat.FullDate(certificate.NotBefore, localizer)), ("to", DisplayFormat.FullDate(certificate.NotAfter, localizer))),
            localizer.Format("smime.details.fingerprint", ("value", Fingerprint(certificate.Sha256))),
        };
        if (signedAt is { } at)
        {
            lines.Add(localizer.Format("smime.details.signedAt", ("value", DisplayFormat.FullDate(at, localizer))));
        }

        return string.Join("\n", lines);
    }

    /// <summary>The SHA-256 fingerprint in groups of two, easier to compare aloud.</summary>
    public static string Fingerprint(string sha256) =>
        string.Join(":", Enumerable.Range(0, sha256.Length / 2).Select(i => sha256.Substring(i * 2, 2).ToUpper(CultureInfo.InvariantCulture)));
}
