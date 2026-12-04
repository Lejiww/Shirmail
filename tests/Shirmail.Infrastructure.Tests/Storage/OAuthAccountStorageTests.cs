// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Tests.Storage;

public sealed class OAuthAccountStorageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Provider_is_stored_and_password_accounts_stay_password_accounts()
    {
        await using var db = new TempDatabase();
        var oauth = Account.CreateOAuth(OAuthProvider.Microsoft, "Ada", "ada@outlook.com", DateTimeOffset.UtcNow);
        var password = Account.Create(
            new ManualAccountSettings("Bob", "bob@example.org", "bob", new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
            DateTimeOffset.UtcNow);
        await db.Accounts.AddAsync(oauth, Ct);
        await db.Accounts.AddAsync(password, Ct);
        await db.Accounts.UpdateAsync(oauth with { DisplayName = "Ada L." }, Ct);

        var loaded = await db.Accounts.GetAsync(oauth.Id, Ct);
        Assert.Equal(OAuthProvider.Microsoft, loaded!.OAuthProvider);
        Assert.Equal("Ada L.", loaded.DisplayName);
        Assert.False(loaded.SaveSentCopy);
        Assert.Equal(oauth.Outgoing, loaded.Outgoing);
        Assert.Null((await db.Accounts.GetAsync(password.Id, Ct))!.OAuthProvider);
    }

    [Fact]
    public async Task The_formatted_signature_is_stored_with_its_text()
    {
        await using var db = new TempDatabase();
        var account = TempDatabase.NewAccount() with { Signature = "Ada", SignatureHtml = "<p><strong>Ada</strong></p>" };
        await db.Accounts.AddAsync(account, Ct);
        Assert.Equal(("Ada", "<p><strong>Ada</strong></p>"), ((await db.Accounts.GetAsync(account.Id, Ct))!.Signature, (await db.Accounts.GetAsync(account.Id, Ct))!.SignatureHtml));

        await db.Accounts.UpdateAsync(account with { SignatureHtml = string.Empty }, Ct);
        Assert.Empty((await db.Accounts.GetAsync(account.Id, Ct))!.SignatureHtml);
    }
}
