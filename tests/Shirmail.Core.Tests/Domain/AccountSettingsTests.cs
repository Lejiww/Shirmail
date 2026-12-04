// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Domain;

public sealed class AccountSettingsTests
{
    private static ManualAccountSettings Valid() => new(
        "Ada Lovelace",
        "ada@example.org",
        "ada",
        new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
        new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect));

    [Fact]
    public void Valid_settings_have_no_errors() => Assert.Empty(Valid().Validate());

    [Fact]
    public void Password_account_keeps_its_own_sent_copy() =>
        Assert.True(Account.Create(Valid(), DateTimeOffset.UnixEpoch).SaveSentCopy);

    [Theory]
    [InlineData("smtp.gmail.com")]
    [InlineData("SMTP.Gmail.com.")]
    public void Gmail_app_password_account_lets_gmail_store_the_sent_copy(string host)
    {
        var settings = Valid() with { Outgoing = new ServerEndpoint(host, 465, TransportSecurity.SslOnConnect) };
        Assert.False(Account.Create(settings, DateTimeOffset.UnixEpoch).SaveSentCopy);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-address")]
    [InlineData("Ada <ada@example.org>")]
    [InlineData("ada@localhost")]
    [InlineData("a b@example.org")]
    public void Invalid_email_is_reported(string email)
    {
        var errors = (Valid() with { EmailAddress = email }).Validate();
        Assert.Contains(new AccountValidationError(ServerRole.Account, AccountField.EmailAddress), errors);
    }

    [Fact]
    public void Blank_user_name_is_reported()
    {
        var errors = (Valid() with { UserName = "  " }).Validate();
        Assert.Contains(new AccountValidationError(ServerRole.Account, AccountField.UserName), errors);
    }

    [Theory]
    [InlineData("", 993)]
    [InlineData("imap example.org", 993)]
    [InlineData("imap.example.org", 0)]
    [InlineData("imap.example.org", 65536)]
    public void Invalid_incoming_endpoint_is_reported(string host, int port)
    {
        var errors = (Valid() with { Incoming = new ServerEndpoint(host, port, TransportSecurity.StartTls) }).Validate();
        Assert.Contains(errors, e => e.Role == ServerRole.Incoming);
        Assert.DoesNotContain(errors, e => e.Role == ServerRole.Outgoing);
    }

    [Fact]
    public void Undefined_security_mode_is_reported()
    {
        var errors = new ServerEndpoint("smtp.example.org", 587, (TransportSecurity)42).Validate(ServerRole.Outgoing);
        Assert.Equal([new AccountValidationError(ServerRole.Outgoing, AccountField.Security)], errors);
    }

    [Theory]
    [InlineData("192.168.1.10")]
    [InlineData("::1")]
    [InlineData("mail.example.co.uk")]
    public void Ip_addresses_and_fqdn_are_valid_hosts(string host) =>
        Assert.Empty(new ServerEndpoint(host, 993, TransportSecurity.SslOnConnect).Validate(ServerRole.Incoming));

    [Fact]
    public void Host_is_trimmed() =>
        Assert.Equal("imap.example.org", new ServerEndpoint("  imap.example.org ", 993, TransportSecurity.SslOnConnect).Host);

    [Fact]
    public void Email_address_parsing_keeps_only_the_address()
    {
        Assert.True(EmailAddress.TryParse(" ada@example.org ", out var address));
        Assert.Equal("ada@example.org", address!.Value);
    }

    [Fact]
    public void Account_ids_are_unique() => Assert.NotEqual(AccountId.New(), AccountId.New());
}
