// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Smime;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Mail.Smime;
using Xunit;

namespace Shirmail.Infrastructure.Tests.Mail;

public sealed class SmimeTests : IDisposable
{
    private const string Alice = "alice@example.org";
    private const string Bob = "bob@example.org";
    private const string Carol = "carol@example.org";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "shirmail-smime-" + Guid.NewGuid().ToString("N"));
    private readonly SmimeTestPki _pki = new();
    private readonly MemoryVault _vault = new();
    private readonly FileSmimeKeyStore _store;
    private readonly MimeKitSmime _smime;
    private readonly AccountId _alice = AccountId.New();
    private readonly AccountId _bob = AccountId.New();
    private readonly AccountId _carol = AccountId.New();

    public SmimeTests()
    {
        _store = new FileSmimeKeyStore(_directory, _vault);
        _smime = new MimeKitSmime(_store);
    }

    public void Dispose()
    {
        _store.Dispose();
        _pki.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>Two accounts that know each other: identities imported, the test authority trusted in Shirmail only, certificates exchanged.</summary>
    private async Task<(byte[] AlicePublic, byte[] BobPublic)> TwoAccountsAsync()
    {
        Assert.True(await _store.AddAuthorityAsync(_pki.AuthorityDer, Ct));
        var alice = _pki.Issue(Alice);
        var bob = _pki.Issue(Bob);
        await _store.AddIdentityAsync(_alice, alice.Pfx, SmimeTestPki.Password, Ct);
        await _store.AddIdentityAsync(_bob, bob.Pfx, SmimeTestPki.Password, Ct);
        Assert.Equal(SmimeRecipientImportStatus.Added, (await _store.AddRecipientAsync(Bob, bob.PublicDer, false, Ct)).Status);
        Assert.Equal(SmimeRecipientImportStatus.Added, (await _store.AddRecipientAsync(Alice, alice.PublicDer, false, Ct)).Status);
        return (alice.PublicDer, bob.PublicDer);
    }

    private static byte[] Message(string from, string to, string body = "Meeting moved to 3 pm.\nSee you there.", byte[]? attachment = null, string? html = null)
    {
        var message = new OutgoingMessage(
            new MailboxAddress("Sender", from),
            [new MailboxAddress(null, to)],
            [],
            [],
            "Quarterly figures",
            body,
            attachment is null ? [] : [new OutgoingAttachment("figures.pdf", "application/pdf", attachment)],
            "<" + Guid.NewGuid().ToString("N") + "@example.org>",
            null,
            [],
            DateTimeOffset.UtcNow)
        {
            HtmlBody = html,
        };
        return new MimeKitComposer().Compose(message).Transport;
    }

    [Fact]
    public async Task A_message_signed_and_encrypted_by_one_account_is_read_by_the_other_and_by_its_sender()
    {
        await TwoAccountsAsync();
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4 test attachment");
        var mime = Message(Alice, Bob, attachment: pdf, html: "<p>Meeting moved to <b>3 pm</b>.</p>");

        var protectedMime = await _smime.ProtectAsync(_alice, Alice, mime, sign: true, encryptFor: [Bob], Ct);

        Assert.DoesNotContain("Meeting moved", Encoding.ASCII.GetString(protectedMime), StringComparison.Ordinal);
        Assert.Contains("application/pkcs7-mime", Encoding.ASCII.GetString(protectedMime), StringComparison.OrdinalIgnoreCase);
        foreach (var reader in new[] { _bob, _alice })
        {
            var read = await _smime.ReadAsync(reader, protectedMime, Alice, Ct);
            Assert.Equal(SmimeEncryptionState.Decrypted, read.Encryption);
            var signature = Assert.Single(read.Signatures);
            Assert.Equal(SmimeSignatureState.Valid, signature.State);
            Assert.Equal(SmimeTrust.Trusted, signature.Trust!.Trust);
            Assert.True(signature.MatchesSender);
            Assert.Contains("Meeting moved", read.Content!.PlainText, StringComparison.Ordinal);
            Assert.Contains("3 pm", read.Content.Html, StringComparison.Ordinal);
            var attachment = Assert.Single(read.Content.Attachments);
            Assert.Equal("figures.pdf", attachment.FileName);
            using var copy = new MemoryStream();
            Assert.True(await _smime.CopyAttachmentAsync(reader, protectedMime, 0, copy, Ct));
            Assert.Equal(pdf, copy.ToArray());
        }
    }

    [Fact]
    public async Task A_signed_message_is_readable_by_anyone_and_its_signature_is_checked()
    {
        await TwoAccountsAsync();
        var signed = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), sign: true, encryptFor: null, Ct);

        var read = await _smime.ReadAsync(_carol, signed, Alice, Ct);

        Assert.Equal(SmimeEncryptionState.NotEncrypted, read.Encryption);
        Assert.Equal(SmimeSignatureState.Valid, Assert.Single(read.Signatures).State);
        Assert.Contains("multipart/signed", Encoding.ASCII.GetString(signed), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_encrypted_message_without_signature_says_so()
    {
        await TwoAccountsAsync();
        var encrypted = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), sign: false, encryptFor: [Bob], Ct);

        var read = await _smime.ReadAsync(_bob, encrypted, Alice, Ct);

        Assert.Equal(SmimeEncryptionState.Decrypted, read.Encryption);
        Assert.Empty(read.Signatures);
        Assert.Contains("Meeting moved", read.Content!.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_signing_or_encrypting_the_message_is_left_as_it_is()
    {
        var mime = Message(Alice, Bob);

        Assert.Same(mime, await _smime.ProtectAsync(_alice, Alice, mime, sign: false, encryptFor: null, Ct));
        Assert.Empty(await _smime.CheckAsync(_alice, Alice, false, false, [Bob], Ct));
    }

    [Fact]
    public async Task A_changed_signed_message_is_reported_as_altered()
    {
        await TwoAccountsAsync();
        var signed = Encoding.ASCII.GetString(await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), sign: true, encryptFor: null, Ct));

        var tampered = Encoding.ASCII.GetBytes(signed.Replace("3 pm", "4 pm", StringComparison.Ordinal));
        var read = await _smime.ReadAsync(_bob, tampered, Alice, Ct);

        Assert.Equal(SmimeSignatureState.Invalid, Assert.Single(read.Signatures).State);
    }

    [Fact]
    public async Task A_valid_signature_from_another_address_is_told_apart_from_the_sender()
    {
        await TwoAccountsAsync();
        var signed = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), sign: true, encryptFor: null, Ct);

        // The same bytes, presented as coming from someone else.
        var read = await _smime.ReadAsync(_bob, signed, "ceo@example.org", Ct);

        var signature = Assert.Single(read.Signatures);
        Assert.Equal(SmimeSignatureState.Valid, signature.State);
        Assert.False(signature.MatchesSender);
    }

    [Fact]
    public async Task A_wrong_password_imports_nothing()
    {
        var alice = _pki.Issue(Alice);

        Assert.Equal(SmimeFileError.WrongPassword, (await _store.InspectAsync(alice.Pfx, "wrong", Ct)).Error);
        var failure = await Assert.ThrowsAsync<SmimeImportException>(() => _store.AddIdentityAsync(_alice, alice.Pfx, "wrong", Ct));
        Assert.Equal(SmimeFileError.WrongPassword, failure.Error);
        Assert.Empty(await _store.ListIdentitiesAsync(_alice, Ct));
        Assert.Empty(_vault.Secrets);
    }

    [Fact]
    public async Task A_failed_import_keeps_the_previous_identity()
    {
        await TwoAccountsAsync();
        var before = await _store.ListIdentitiesAsync(_alice, Ct);

        await Assert.ThrowsAsync<SmimeImportException>(() => _store.AddIdentityAsync(_alice, [0x30, 0x03, 0x02, 0x01, 0x03, 1, 2, 3], "x", Ct));

        Assert.Equal(before.Select(i => i.Certificate.Sha256), (await _store.ListIdentitiesAsync(_alice, Ct)).Select(i => i.Certificate.Sha256));
    }

    [Fact]
    public async Task A_preview_shows_identity_addresses_validity_fingerprint_and_usages()
    {
        var alice = _pki.Issue(Alice);

        var preview = await _store.InspectAsync(alice.Pfx, SmimeTestPki.Password, Ct);

        Assert.True(preview.IsValid);
        Assert.Equal(SmimeFileKind.PersonalIdentity, preview.Kind);
        Assert.Equal([Alice], preview.Certificate!.Addresses);
        Assert.Equal(64, preview.Certificate.Sha256.Length);
        Assert.True(preview.Certificate.CanSign);
        Assert.True(preview.Certificate.CanEncrypt);
        Assert.True(preview.Certificate.HasPrivateKey);
        Assert.Contains("Shirmail Test Authority", preview.Certificate.Issuer, StringComparison.Ordinal);

        // The authority is not trusted until the user says so: nothing is added on its own.
        Assert.Equal(SmimeTrust.UnknownAuthority, preview.Trust!.Trust);
        Assert.Empty(await _store.ListAuthoritiesAsync(Ct));
    }

    [Fact]
    public async Task An_unknown_authority_is_shown_and_blocks_sending()
    {
        var alice = _pki.Issue(Alice);
        var bob = _pki.Issue(Bob);
        await _store.AddIdentityAsync(_alice, alice.Pfx, SmimeTestPki.Password, Ct);
        await _store.AddRecipientAsync(Bob, bob.PublicDer, false, Ct);

        var issues = await _smime.CheckAsync(_alice, Alice, true, true, [Bob], Ct);

        Assert.Contains(issues, i => i.Problem == SmimeProblem.SigningIdentityUnusable && i.Trust == SmimeTrust.UnknownAuthority);
        Assert.Contains(issues, i => i.Problem == SmimeProblem.RecipientCertificateUnusable && i.Address == Bob);
        await Assert.ThrowsAsync<SmimeProtectionException>(() => _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), true, [Bob], Ct));
    }

    [Fact]
    public async Task An_expired_certificate_cannot_be_used_for_a_new_message()
    {
        await _store.AddAuthorityAsync(_pki.AuthorityDer, Ct);
        var expired = _pki.Issue(Alice, DateTimeOffset.UtcNow.AddYears(-2), DateTimeOffset.UtcNow.AddDays(-1));
        await _store.AddIdentityAsync(_alice, expired.Pfx, SmimeTestPki.Password, Ct);

        Assert.Equal(SmimeTrust.Expired, Assert.Single(await _store.ListIdentitiesAsync(_alice, Ct)).Trust.Trust);
        var issue = Assert.Single(await _smime.CheckAsync(_alice, Alice, true, false, [], Ct));
        Assert.Equal(SmimeProblem.SigningIdentityUnusable, issue.Problem);
        Assert.Equal(SmimeTrust.Expired, issue.Trust);
    }

    [Fact]
    public async Task A_revocation_list_imported_by_the_user_revokes_a_certificate_offline()
    {
        var (_, _) = await TwoAccountsAsync();
        var revoked = _pki.Issue(Carol);
        await _store.AddRecipientAsync(Carol, revoked.PublicDer, false, Ct);
        Assert.True(await _store.AddRevocationListAsync(_pki.RevocationList(revoked.Serial), Ct));

        var recipients = await _store.ListRecipientsAsync(Ct);

        Assert.Equal(SmimeTrust.Revoked, recipients.Single(r => r.Address == Carol).Trust.Trust);
        var bob = recipients.Single(r => r.Address == Bob).Trust;
        Assert.Equal(SmimeTrust.Trusted, bob.Trust);
        Assert.True(bob.RevocationChecked);
        Assert.Contains(await _smime.CheckAsync(_alice, Alice, false, true, [Carol], Ct), i => i.Address == Carol && i.Trust == SmimeTrust.Revoked);
    }

    [Fact]
    public async Task After_a_renewal_older_encrypted_messages_stay_readable()
    {
        await TwoAccountsAsync();
        var old = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob, "Before renewal"), false, [Bob], Ct);
        var renewed = _pki.Issue(Bob);
        await _store.AddIdentityAsync(_bob, renewed.Pfx, SmimeTestPki.Password, Ct);
        Assert.Equal(SmimeRecipientImportStatus.NeedsConfirmation, (await _store.AddRecipientAsync(Bob, renewed.PublicDer, false, Ct)).Status);
        await _store.AddRecipientAsync(Bob, renewed.PublicDer, true, Ct);
        var fresh = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob, "After renewal"), false, [Bob], Ct);

        var identities = await _store.ListIdentitiesAsync(_bob, Ct);

        Assert.Equal(2, identities.Count);
        Assert.Single(identities, i => i.IsRetired);
        Assert.Contains("Before renewal", (await _smime.ReadAsync(_bob, old, Alice, Ct)).Content!.PlainText, StringComparison.Ordinal);
        Assert.Contains("After renewal", (await _smime.ReadAsync(_bob, fresh, Alice, Ct)).Content!.PlainText, StringComparison.Ordinal);

        // Deleting the old key for good makes the old message unreadable, and only that one.
        await _store.DeleteIdentityAsync(_bob, identities.Single(i => i.IsRetired).Certificate.Sha256, Ct);
        Assert.Equal(SmimeEncryptionState.NoKey, (await _smime.ReadAsync(_bob, old, Alice, Ct)).Encryption);
        Assert.Equal(SmimeEncryptionState.Decrypted, (await _smime.ReadAsync(_bob, fresh, Alice, Ct)).Encryption);
    }

    [Fact]
    public async Task A_message_for_someone_else_stays_unreadable_and_can_be_tried_again()
    {
        await TwoAccountsAsync();
        var encrypted = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), true, [Bob], Ct);

        var read = await _smime.ReadAsync(_carol, encrypted, Alice, Ct);

        Assert.Equal(SmimeEncryptionState.NoKey, read.Encryption);
        Assert.Null(read.Content);
    }

    [Fact]
    public async Task A_locked_credential_store_is_reported_and_nothing_leaves_unprotected()
    {
        await TwoAccountsAsync();
        var encrypted = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), true, [Bob], Ct);
        _vault.Locked = true;

        Assert.Equal(SmimeEncryptionState.KeysLocked, (await _smime.ReadAsync(_bob, encrypted, Alice, Ct)).Encryption);
        var failure = await Assert.ThrowsAsync<SmimeProtectionException>(() => _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), true, [Bob], Ct));
        Assert.Equal(SmimeProblem.KeysLocked, Assert.Single(failure.Issues).Problem);
    }

    [Fact]
    public async Task Private_keys_are_stored_encrypted_and_bound_to_their_account()
    {
        await TwoAccountsAsync();
        var files = Directory.GetFiles(_directory, "*", SearchOption.AllDirectories);

        Assert.DoesNotContain(files, f => File.ReadAllText(f).Contains("PRIVATE KEY", StringComparison.Ordinal) || File.ReadAllText(f).Contains(SmimeTestPki.Password, StringComparison.Ordinal));
        var aliceKey = Directory.GetFiles(Path.Combine(_directory, "accounts", _alice.ToString()), "*.key").Single();
        var bobDirectory = Path.Combine(_directory, "accounts", _bob.ToString());
        var bobKey = Directory.GetFiles(bobDirectory, "*.key").Single();

        // Alice's key file put in place of Bob's is refused: each key is sealed with its own account and fingerprint.
        File.Copy(aliceKey, bobKey, overwrite: true);
        var encrypted = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob), false, [Bob], Ct);
        Assert.Equal(SmimeEncryptionState.KeysLocked, (await _smime.ReadAsync(_bob, encrypted, Alice, Ct)).Encryption);
    }

    [Fact]
    public async Task Removing_an_account_deletes_its_keys_and_their_protection()
    {
        await TwoAccountsAsync();

        await _store.DeleteAccountAsync(_bob, Ct);

        Assert.Empty(await _store.ListIdentitiesAsync(_bob, Ct));
        Assert.DoesNotContain(_vault.Secrets.Keys, k => k.Contains(_bob.ToString(), StringComparison.Ordinal));
        Assert.Single(await _store.ListIdentitiesAsync(_alice, Ct));
    }

    [Fact]
    public async Task A_certificate_for_another_address_is_refused_for_a_recipient()
    {
        var bob = _pki.Issue(Bob);

        var import = await _store.AddRecipientAsync(Carol, bob.PublicDer, false, Ct);

        Assert.Equal(SmimeRecipientImportStatus.NotUsable, import.Status);
        Assert.Empty(await _store.ListRecipientsAsync(Ct));
    }

    [Fact]
    public async Task A_large_message_goes_through_protection_intact()
    {
        await TwoAccountsAsync();
        var large = new byte[6 * 1024 * 1024];
        new Random(4).NextBytes(large);
        var encrypted = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob, attachment: large), true, [Bob], Ct);

        using var copy = new MemoryStream();
        Assert.True(await _smime.CopyAttachmentAsync(_bob, encrypted, 0, copy, Ct));

        Assert.Equal(large, copy.ToArray());
        Assert.Equal(SmimeSignatureState.Valid, Assert.Single((await _smime.ReadAsync(_bob, encrypted, Alice, Ct)).Signatures).State);
    }

    [Fact]
    public async Task A_message_over_the_size_limit_is_not_opened()
    {
        var read = await _smime.ReadAsync(_bob, new byte[MimeKitSmime.MaxProtectedBytes + 1], Alice, Ct);

        Assert.Equal(SmimeReadFailure.TooLarge, read.Failure);
        Assert.Null(read.Content);
    }

    [Fact]
    public async Task The_bytes_received_by_an_smtp_server_keep_a_valid_signature()
    {
        await TwoAccountsAsync();
        var signed = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob, "Line one\nLine two with trailing space \n.leading dot\nAccents: é à ü"), true, null, Ct);
        var received = new StringBuilder();
        using var certificate = LocalServer.CreateSelfSignedCertificate();
        var inData = false;
        await using var server = LocalServer.ScriptedTls(certificate, "220 test ESMTP\r\n", line =>
        {
            if (inData)
            {
                if (line == ".")
                {
                    inData = false;
                    return "250 2.0.0 queued\r\n";
                }

                received.Append(line.StartsWith("..", StringComparison.Ordinal) ? line[1..] : line).Append("\r\n");
                return null;
            }

            return line.ToUpperInvariant() switch
            {
                var l when l.StartsWith("EHLO", StringComparison.Ordinal) => "250-test\r\n250-8BITMIME\r\n250 AUTH PLAIN\r\n",
                var l when l.StartsWith("AUTH", StringComparison.Ordinal) => "235 2.7.0 ok\r\n",
                var l when l.StartsWith("MAIL", StringComparison.Ordinal) || l.StartsWith("RCPT", StringComparison.Ordinal) => "250 ok\r\n",
                "DATA" => Data(),
                var l when l.StartsWith("QUIT", StringComparison.Ordinal) => "221 bye\r\n",
                _ => "502 no\r\n",
            };

            string Data()
            {
                inData = true;
                return "354 go\r\n";
            }
        });
        var account = Account.Create(
            new ManualAccountSettings(
                "Alice",
                Alice,
                "alice",
                new ServerEndpoint("127.0.0.1", 1, TransportSecurity.SslOnConnect),
                new ServerEndpoint("127.0.0.1", server.Port, TransportSecurity.SslOnConnect, SecureConnection.Sha256Fingerprint(certificate))),
            DateTimeOffset.UtcNow);
        var sender = new MailKitSmtpSender(new MailConnectionOptions { ProbeTimeout = TimeSpan.FromSeconds(5) }, NullLogger<MailKitSmtpSender>.Instance);

        Assert.Equal(SendStatus.Sent, (await sender.SendAsync(account, new MailCredentials("alice", "pw"), Alice, [Bob], signed, Ct)).Status);

        var read = await _smime.ReadAsync(_bob, Encoding.UTF8.GetBytes(received.ToString()), Alice, Ct);
        Assert.Equal(SmimeSignatureState.Valid, Assert.Single(read.Signatures).State);
        Assert.Contains("Accents: é à ü", read.Content!.PlainText, StringComparison.Ordinal);
        Assert.Contains(".leading dot", read.Content.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenSsl_verifies_and_decrypts_what_Shirmail_produces()
    {
        var openssl = OpenSsl();
        if (openssl is null)
        {
            Assert.Skip("OpenSSL is not installed");
        }

        await TwoAccountsAsync();
        var work = Path.Combine(_directory, "openssl");
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "ca.pem"), _pki.Authority.ExportCertificatePem());
        var bob = _pki.Issue(Bob, password: "openssl-test");
        await _store.AddIdentityAsync(_bob, bob.Pfx, "openssl-test", Ct);
        await _store.AddRecipientAsync(Bob, bob.PublicDer, true, Ct);
        var protectedMime = await _smime.ProtectAsync(_alice, Alice, Message(Alice, Bob, "Checked by OpenSSL"), true, [Bob], Ct);
        File.WriteAllBytes(Path.Combine(work, "message.eml"), protectedMime);
        using (var withKey = X509CertificateLoader.LoadPkcs12(bob.Pfx, "openssl-test", X509KeyStorageFlags.Exportable))
        {
            using var rsa = withKey.GetRSAPrivateKey()!;
            File.WriteAllText(Path.Combine(work, "bob.key"), rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(Path.Combine(work, "bob.pem"), withKey.ExportCertificatePem());
        }

        var (decryptExit, _) = Run(openssl, work, "cms -decrypt -in message.eml -inkey bob.key -recip bob.pem -out inner.eml");
        Assert.Equal(0, decryptExit);
        var (verifyExit, verifyOutput) = Run(openssl, work, "cms -verify -in inner.eml -CAfile ca.pem -out content.txt");
        Assert.True(verifyExit == 0, verifyOutput);
        Assert.Contains("Checked by OpenSSL", File.ReadAllText(Path.Combine(work, "content.txt")), StringComparison.Ordinal);

        // And the other way round: a message signed and encrypted by OpenSSL is read by Shirmail.
        File.WriteAllText(Path.Combine(work, "plain.eml"), "Content-Type: text/plain; charset=utf-8\r\n\r\nWritten by OpenSSL\r\n");
        using (var aliceCertificate = X509CertificateLoader.LoadCertificate((await _store.ListRecipientsAsync(Ct)).Single(r => r.Address == Alice).Certificate.Der))
        {
            File.WriteAllText(Path.Combine(work, "alice.pem"), aliceCertificate.ExportCertificatePem());
        }

        Assert.Equal(0, Run(openssl, work, "cms -sign -in plain.eml -signer bob.pem -inkey bob.key -md sha256 -out signed.eml").Exit);
        Assert.Equal(0, Run(openssl, work, $"cms -encrypt -in signed.eml -aes256 -out encrypted.eml -from {Bob} -to {Alice} -subject Hello alice.pem").Exit);
        var read = await _smime.ReadAsync(_alice, File.ReadAllBytes(Path.Combine(work, "encrypted.eml")), Bob, Ct);
        Assert.Equal(SmimeEncryptionState.Decrypted, read.Encryption);
        var signature = Assert.Single(read.Signatures);
        Assert.Equal(SmimeSignatureState.Valid, signature.State);
        Assert.True(signature.MatchesSender);
        Assert.Contains("Written by OpenSSL", read.Content!.PlainText, StringComparison.Ordinal);
    }

    private static string? OpenSsl()
    {
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "openssl.exe" : "openssl"))
            .Append(@"C:\Program Files\Git\usr\bin\openssl.exe")
            .Append(@"C:\Program Files\Git\ucrt64\bin\openssl.exe");
        return candidates.FirstOrDefault(File.Exists);
    }

    private static (int Exit, string Output) Run(string program, string directory, string arguments)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
