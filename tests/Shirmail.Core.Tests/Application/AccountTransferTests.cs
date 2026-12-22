// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

/// <summary>The accounts written to an encrypted file and created again from it on another device.</summary>
public sealed class AccountTransferTests
{
    private const string Passphrase = "correct horse battery";

    private static readonly string Fingerprint = string.Concat(Enumerable.Repeat("AB", 32));

    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private static AccountTransfer Transfer(MemoryAccounts accounts, MemoryVault vault) =>
        new(accounts, vault, TimeProvider.System, NullLogger<AccountTransfer>.Instance);

    private static Account PasswordAccount(string address = "alex@example.org") =>
        Account.Create(new ManualAccountSettings("Alex Martin", address, address,
            new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect, Fingerprint),
            new ServerEndpoint("smtp.example.org", 587, TransportSecurity.StartTls)), Now) with
        {
            Signature = "Alex",
            SignatureHtml = "<p>Alex</p>",
            SignatureOnReplies = false,
            ColorIndex = 3,
            SortOrder = 1,
            NotifyNewMail = false,
            Notifications = new AccountNotifications { NewMailDetail = NotificationDetail.Everything, ReminderSeconds = 60, Rules = false },
            MenuName = "Work",
            Picture = AccountPictureKind.CustomImage,
            UseGravatar = true,
            SaveSentCopy = false,
        };

    private static (MemoryAccounts Accounts, MemoryVault Vault) Device(params (Account Account, string? Secret)[] content)
    {
        var accounts = new MemoryAccounts();
        var vault = new MemoryVault();
        foreach (var (account, secret) in content)
        {
            accounts.Items.Add(account);
            if (secret is not null)
            {
                vault.Items[new SecretKey(account.Id, account.UsesOAuth ? SecretPurpose.RefreshToken : SecretPurpose.Password)] = secret;
            }
        }

        return (accounts, vault);
    }

    [Fact]
    public async Task Accounts_and_their_secrets_come_back_on_another_device_under_new_identities()
    {
        var alex = PasswordAccount();
        var google = Account.CreateOAuth(OAuthProvider.Google, "Alex", "alex@gmail.example", Now);
        var (accounts, vault) = Device((alex, "s3cret-password"), (google, "refresh-token-value"));
        var export = await Transfer(accounts, vault).ExportAsync(Passphrase, CancellationToken.None);
        Assert.Equal(AccountTransferStatus.Done, export.Status);
        Assert.Equal(2, export.Accounts);

        var (otherAccounts, otherVault) = Device();
        var import = await Transfer(otherAccounts, otherVault).ImportAsync(export.Content, Passphrase, CancellationToken.None);

        Assert.Equal(AccountTransferStatus.Done, import.Status);
        Assert.Equal((2, 0, 0), (import.Added.Count, import.AlreadyThere, import.Unusable));
        var restored = Assert.Single(otherAccounts.Items, a => a.EmailAddress == "alex@example.org");
        Assert.NotEqual(alex.Id, restored.Id);
        // What a device keeps for itself (the image picked there) is not carried; everything else is.
        Assert.Equal(alex with { Id = restored.Id, CreatedAt = restored.CreatedAt, Picture = AccountPictureKind.AccountPhoto }, restored);
        Assert.Equal(Fingerprint, restored.Incoming.PinnedCertificateSha256);
        Assert.Equal("s3cret-password", otherVault.Items[new SecretKey(restored.Id, SecretPurpose.Password)]);
        var restoredGoogle = Assert.Single(otherAccounts.Items, a => a.UsesOAuth);
        Assert.Equal(google.Incoming, restoredGoogle.Incoming);
        Assert.Equal("refresh-token-value", otherVault.Items[new SecretKey(restoredGoogle.Id, SecretPurpose.RefreshToken)]);
        Assert.Equal(2, otherVault.Items.Count);
    }

    [Fact]
    public async Task Nothing_about_the_accounts_is_readable_in_the_file()
    {
        var (accounts, vault) = Device((PasswordAccount(), "s3cret-password"));
        var export = await Transfer(accounts, vault).ExportAsync(Passphrase, CancellationToken.None);

        var text = Encoding.UTF8.GetString(export.Content);
        Assert.DoesNotContain("s3cret-password", text, StringComparison.Ordinal);
        Assert.DoesNotContain("alex", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.org", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"shirmail\":\"accounts\"", text, StringComparison.Ordinal);

        // Two files of the same accounts share neither salt nor content.
        var again = await Transfer(accounts, vault).ExportAsync(Passphrase, CancellationToken.None);
        Assert.NotEqual(export.Content, again.Content);
    }

    [Fact]
    public async Task Another_passphrase_or_an_altered_file_is_refused_and_changes_nothing()
    {
        var (accounts, vault) = Device((PasswordAccount(), "s3cret-password"));
        var export = await Transfer(accounts, vault).ExportAsync(Passphrase, CancellationToken.None);
        var (otherAccounts, otherVault) = Device();
        var other = Transfer(otherAccounts, otherVault);

        Assert.Equal(AccountTransferStatus.WrongPassphrase, (await other.ImportAsync(export.Content, "another passphrase", CancellationToken.None)).Status);

        // One bit of the encrypted content changed: the whole file is refused.
        var altered = JsonNode.Parse(export.Content)!.AsObject();
        var data = Convert.FromBase64String(altered["data"]!.GetValue<string>());
        data[0] ^= 1;
        altered["data"] = Convert.ToBase64String(data);
        Assert.NotEqual(export.Content, Encoding.UTF8.GetBytes(altered.ToJsonString()));
        Assert.Equal(AccountTransferStatus.WrongPassphrase, (await other.ImportAsync(Encoding.UTF8.GetBytes(altered.ToJsonString()), Passphrase, CancellationToken.None)).Status);

        Assert.Empty(otherAccounts.Items);
        Assert.Empty(otherVault.Items);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{ \"shirmail\": \"settings\", \"format\": 1 }")]
    [InlineData("{ \"shirmail\": \"accounts\", \"format\": 2, \"kdf\": \"PBKDF2-SHA256\", \"iterations\": 600000, \"salt\": \"AA==\", \"nonce\": \"AA==\", \"tag\": \"AA==\", \"data\": \"AA==\" }")]
    [InlineData("{ \"shirmail\": \"accounts\", \"format\": 1, \"kdf\": \"PBKDF2-SHA256\", \"iterations\": 2000000000, \"salt\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"nonce\": \"AAAAAAAAAAAAAAAA\", \"tag\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"data\": \"AA==\" }")]
    [InlineData("{ \"shirmail\": \"accounts\", \"format\": 1, \"kdf\": \"PBKDF2-SHA256\", \"iterations\": 600000, \"salt\": \"!\", \"nonce\": \"!\", \"tag\": \"!\", \"data\": \"!\" }")]
    public async Task A_file_that_is_not_an_accounts_file_is_told_apart(string content)
    {
        var (accounts, vault) = Device();
        var import = await Transfer(accounts, vault).ImportAsync(Encoding.UTF8.GetBytes(content), Passphrase, CancellationToken.None);
        Assert.Equal(AccountTransferStatus.NotABackup, import.Status);
        Assert.Empty(accounts.Items);
    }

    [Fact]
    public async Task An_account_already_here_is_never_replaced()
    {
        var (accounts, vault) = Device((PasswordAccount(), "from-the-file"), (PasswordAccount("sam@example.org"), "sam-password"));
        var export = await Transfer(accounts, vault).ExportAsync(Passphrase, CancellationToken.None);
        var here = PasswordAccount("ALEX@example.org") with { MenuName = "Kept" };
        var (otherAccounts, otherVault) = Device((here, "kept-password"));

        var import = await Transfer(otherAccounts, otherVault).ImportAsync(export.Content, Passphrase, CancellationToken.None);

        Assert.Equal((1, 1), (import.Added.Count, import.AlreadyThere));
        Assert.Equal("sam@example.org", import.Added[0].EmailAddress);
        Assert.Contains(here, otherAccounts.Items);
        Assert.Equal("kept-password", otherVault.Items[new SecretKey(here.Id, SecretPurpose.Password)]);
        Assert.Equal(2, otherAccounts.Items.Count);
    }

    [Fact]
    public async Task Entries_that_are_not_valid_accounts_are_skipped_and_counted()
    {
        var entries = new List<AccountBackupEntry>
        {
            new() { EmailAddress = "nobody@example.org", UserName = "nobody@example.org" },
            new() { EmailAddress = "bad@example.org", UserName = "bad@example.org", Incoming = new("", 993, TransportSecurity.SslOnConnect, null), Outgoing = new("smtp.example.org", 70000, TransportSecurity.StartTls, null) },
            new() { EmailAddress = "odd@example.org", OAuthProvider = (OAuthProvider)99 },
            new() { EmailAddress = "ok@example.org", UserName = "ok@example.org", ColorIndex = 99, Picture = (AccountPictureKind)42, MenuName = new string('m', 500),
                Incoming = new("imap.example.org", 993, TransportSecurity.SslOnConnect, null), Outgoing = new("smtp.example.org", 465, TransportSecurity.SslOnConnect, null) },
        };
        var (accounts, vault) = Device();

        var import = await Transfer(accounts, vault).ImportAsync(AccountsBackup.Write(entries, Passphrase), Passphrase, CancellationToken.None);

        Assert.Equal((1, 3), (import.Added.Count, import.Unusable));
        var ok = Assert.Single(accounts.Items);
        Assert.Null(ok.ColorIndex);
        Assert.Equal(AccountPictureKind.AccountPhoto, ok.Picture);
        Assert.Equal(Account.MaxMenuNameLength, ok.MenuName.Length);
        // No password in the file: the account is there, and the application asks for the password when it connects.
        Assert.Empty(vault.Items);
    }

    [Fact]
    public async Task A_short_passphrase_no_account_or_a_locked_credential_store_writes_nothing()
    {
        var (accounts, vault) = Device((PasswordAccount(), "s3cret-password"));
        Assert.Equal(AccountTransferStatus.WeakPassphrase, (await Transfer(accounts, vault).ExportAsync("short", CancellationToken.None)).Status);
        Assert.Equal(AccountTransferStatus.NoAccount, (await Transfer(new MemoryAccounts(), vault).ExportAsync(Passphrase, CancellationToken.None)).Status);

        var locked = await Transfer(accounts, new MemoryVault { Unavailable = true }).ExportAsync(Passphrase, CancellationToken.None);
        Assert.Equal(AccountTransferStatus.SecretVaultUnavailable, locked.Status);
        Assert.Empty(locked.Content);
    }

    [Fact]
    public async Task An_account_whose_secret_cannot_be_stored_is_not_created()
    {
        var (accounts, vault) = Device((PasswordAccount(), "s3cret-password"));
        var export = await Transfer(accounts, vault).ExportAsync(Passphrase, CancellationToken.None);
        var otherAccounts = new MemoryAccounts();

        var import = await Transfer(otherAccounts, new MemoryVault { Unavailable = true }).ImportAsync(export.Content, Passphrase, CancellationToken.None);

        Assert.Equal(AccountTransferStatus.SecretVaultUnavailable, import.Status);
        Assert.Empty(otherAccounts.Items);
    }

    [Fact]
    public async Task An_account_that_cannot_be_saved_leaves_no_secret_behind()
    {
        var (accounts, vault) = Device((PasswordAccount(), "s3cret-password"));
        var export = await Transfer(accounts, vault).ExportAsync(Passphrase, CancellationToken.None);
        var otherVault = new MemoryVault();

        await Assert.ThrowsAsync<IOException>(() => Transfer(new MemoryAccounts { FailOnAdd = true }, otherVault).ImportAsync(export.Content, Passphrase, CancellationToken.None));

        Assert.Empty(otherVault.Items);
    }
}
