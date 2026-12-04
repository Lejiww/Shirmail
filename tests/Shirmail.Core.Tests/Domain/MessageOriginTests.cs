// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Domain;

/// <summary>Origin of a message read from its headers: SPF, DKIM, DMARC, route and sender identities.</summary>
public sealed class MessageOriginTests
{
    private static List<HeaderField> Headers(params (string Name, string Value)[] fields) =>
        [.. fields.Select(f => new HeaderField(f.Name, f.Value, $"{f.Name}: {f.Value}"))];

    [Fact]
    public void A_gmail_message_is_verified_with_its_route_oldest_first()
    {
        var report = MessageOrigin.Analyse(Headers(
            ("Delivered-To", "me@example.org"),
            ("Received", "by 2002:a05:6a10:a10b:b0:5c1:1234:abcd with SMTP id x11csp123456pxj; Wed, 12 Nov 2026 01:22:35 -0800 (PST)"),
            ("ARC-Authentication-Results", "i=1; mx.google.com; dkim=pass header.i=@news.shop.example header.s=s1 header.b=AbCd; spf=pass smtp.mailfrom=bounce@mail.shop.example; dmarc=pass (p=REJECT sp=REJECT dis=NONE) header.from=shop.example"),
            ("Received", "from mail-out.shop.example (mail-out.shop.example. [203.0.113.25]) by mx.google.com with ESMTPS id a1si123.2026.11.12.01.22.33 for <me@example.org> (version=TLS1_3 cipher=TLS_AES_256_GCM_SHA384 bits=256/256); Wed, 12 Nov 2026 01:22:33 -0800 (PST)"),
            ("Received-SPF", "pass (google.com: domain of bounce@mail.shop.example designates 203.0.113.25 as permitted sender) client-ip=203.0.113.25;"),
            ("Authentication-Results", "mx.google.com; dkim=pass header.i=@news.shop.example header.s=s1 header.b=AbCd; spf=pass (google.com: domain of bounce@mail.shop.example designates 203.0.113.25 as permitted sender) smtp.mailfrom=bounce@mail.shop.example; dmarc=pass (p=REJECT sp=REJECT dis=NONE) header.from=shop.example"),
            ("Return-Path", "<bounce@mail.shop.example>"),
            ("Received", "from app01.internal (unknown [10.1.2.3]) by mail-out.shop.example (Postfix) with ESMTP id 4F1; Wed, 12 Nov 2026 10:22:30 +0100 (CET)"),
            ("DKIM-Signature", "v=1; a=rsa-sha256; d=news.shop.example; s=s1; h=from:to:subject; bh=x; b=y"),
            ("From", "Shop <hello@shop.example>"),
            ("Message-ID", "<abc@shop.example>"),
            ("X-Mailer", "ShopMailer 3")), "imap.gmail.com");

        Assert.Equal(OriginVerdict.Verified, report.Verdict);
        Assert.Equal("mx.google.com", report.AuthServer);
        Assert.Equal(AuthVerdict.Pass, report.Spf.Verdict);
        Assert.Equal("mail.shop.example", report.Spf.Domain);
        Assert.True(report.Spf.IsAligned);
        var dkim = Assert.Single(report.Dkim);
        Assert.Equal(("news.shop.example", "s1", true), (dkim.Domain, dkim.Selector, dkim.IsAligned));
        Assert.Equal(AuthVerdict.Pass, report.Dmarc.Verdict);
        Assert.Equal("shop.example", report.Dmarc.Domain);
        Assert.Contains("designates 203.0.113.25", report.Spf.Comment, StringComparison.Ordinal);

        Assert.Equal(3, report.Route.Count);
        Assert.Equal("10.1.2.3", report.Route[0].FromIp);
        Assert.False(report.Route[0].IsPublicIp);
        Assert.Equal("mail-out.shop.example", report.Route[0].ByHost);
        Assert.Equal("203.0.113.25", report.Route[1].FromIp);
        Assert.Equal("mail-out.shop.example", report.Route[1].FromReverseName);
        Assert.Equal("mx.google.com", report.Route[1].ByHost);
        Assert.True(report.Route[1].Encrypted);
        Assert.Equal(TimeSpan.FromSeconds(3), report.Route[1].Delay);
        Assert.Equal(TimeSpan.FromSeconds(5), report.TotalDelay);
        Assert.Equal("203.0.113.25", report.OriginIp);
        Assert.Equal("mail-out.shop.example", report.OriginHost);
        Assert.Equal("hello@shop.example", AddressOrNull(report.From));
        Assert.Equal("bounce@mail.shop.example", report.ReturnPath);
        Assert.Equal("ShopMailer 3", report.Mailer);
        Assert.Empty(report.Warnings);
    }

    [Fact]
    public void Microsoft_results_without_authserv_id_are_read()
    {
        var report = MessageOrigin.Analyse(Headers(
            ("Authentication-Results", "spf=pass (sender IP is 209.85.128.41) smtp.mailfrom=gmail.com; dkim=pass (signature was verified) header.d=gmail.com;dmarc=pass action=none header.from=gmail.com;compauth=pass reason=100"),
            ("Received", "from mail-wm1-f41.google.com (209.85.128.41) by AM4PEPF00027A5F.mail.protection.outlook.com (10.167.16.73) with Microsoft SMTP Server (version=TLS1_3, cipher=TLS_AES_256_GCM_SHA384) id 15.20.8655.23 via Frontend Transport; Thu, 13 Nov 2026 09:14:03 +0000"),
            ("From", "Alice <alice@gmail.com>")), "outlook.office365.com");

        Assert.Null(report.AuthServer);
        Assert.Equal(OriginVerdict.Verified, report.Verdict);
        Assert.Equal(("gmail.com", AuthVerdict.Pass), (report.Spf.Domain, report.Spf.Verdict));
        Assert.Equal("gmail.com", Assert.Single(report.Dkim).Domain);
        Assert.Equal(AuthVerdict.Pass, report.Dmarc.Verdict);
        var hop = Assert.Single(report.Route);
        Assert.Equal("209.85.128.41", hop.FromIp);
        Assert.Equal("Microsoft SMTP Server", hop.Protocol);
        Assert.True(hop.Encrypted);
        Assert.Equal(new DateTimeOffset(2026, 11, 13, 9, 14, 3, TimeSpan.Zero), hop.Date);
    }

    [Fact]
    public void A_spoofed_sender_fails_and_says_why()
    {
        var report = MessageOrigin.Analyse(Headers(
            ("Authentication-Results", "mx.example.org; spf=fail smtp.mailfrom=evil.example; dkim=none; dmarc=fail (p=REJECT) header.from=bank.example"),
            // A result lower down was written by the sender: it must not count.
            ("Authentication-Results", "fake.evil.example; spf=pass smtp.mailfrom=bank.example; dkim=pass header.d=bank.example; dmarc=pass header.from=bank.example"),
            ("Received", "from evil.example ([198.51.100.7]) by mx.example.org with SMTP; Thu, 13 Nov 2026 09:00:00 +0000"),
            ("From", "\"security@bank.example\" <alert@evil.example>"),
            ("Reply-To", "help@other.example"),
            ("Return-Path", "<x@evil.example>")), "mail.example.org");

        Assert.Equal(OriginVerdict.Failed, report.Verdict);
        Assert.Equal(AuthVerdict.Fail, report.Spf.Verdict);
        Assert.Equal(AuthVerdict.Fail, report.Dmarc.Verdict);
        Assert.Equal(AuthVerdict.None, Assert.Single(report.Dkim).Verdict);
        Assert.Contains(OriginWarning.DmarcFailed, report.Warnings);
        Assert.Contains(OriginWarning.SpfFailed, report.Warnings);
        Assert.Contains(OriginWarning.DisplayNameHasOtherAddress, report.Warnings);
        Assert.Contains(OriginWarning.ReplyToOtherDomain, report.Warnings);
        Assert.Contains(OriginWarning.UnencryptedHop, report.Warnings);
        Assert.Equal("198.51.100.7", report.OriginIp);
    }

    [Fact]
    public void Without_results_signatures_are_listed_unchecked_and_spf_comes_from_received_spf()
    {
        var report = MessageOrigin.Analyse(Headers(
            ("Received-SPF", "softfail (domain of transitioning x@news.example does not designate 192.0.2.1 as permitted sender) client-ip=192.0.2.1; envelope-from=x@news.example; helo=mail.news.example;"),
            ("DKIM-Signature", "v=1; d=news.example;\r\n s=sel; b=abc"),
            ("From", "News <x@news.example>")), "imap.news.example");

        Assert.Equal(AuthVerdict.SoftFail, report.Spf.Verdict);
        Assert.Equal("news.example", report.Spf.Domain);
        var dkim = Assert.Single(report.Dkim);
        Assert.Equal((AuthVerdict.Missing, "news.example", "sel"), (dkim.Verdict, dkim.Domain, dkim.Selector));
        Assert.Equal(AuthVerdict.Missing, report.Dmarc.Verdict);
        Assert.Equal(OriginVerdict.Unverified, report.Verdict);
        Assert.Contains(OriginWarning.SpfFailed, report.Warnings);
    }

    [Fact]
    public void A_message_without_any_header_of_interest_is_unverified()
    {
        var report = MessageOrigin.Analyse(Headers(("From", "a@b.example"), ("Subject", "Hi")), "imap.b.example");
        Assert.Equal(OriginVerdict.Unverified, report.Verdict);
        Assert.Equal([OriginWarning.NoAuthenticationResults], report.Warnings);
        Assert.Empty(report.Route);
        Assert.Null(report.OriginIp);
    }

    [Fact]
    public void Results_lower_down_are_never_merged_even_with_the_same_authserv_id()
    {
        var report = MessageOrigin.Analyse(Headers(
            ("Authentication-Results", "mx.example.org; spf=none smtp.mailfrom=evil.example"),
            ("Authentication-Results", "mx.example.org; dkim=pass header.d=bank.example; dmarc=pass header.from=bank.example"),
            ("From", "Bank <alert@bank.example>")), "imap.example.org");

        Assert.Equal(OriginVerdict.Unverified, report.Verdict);
        Assert.Equal(AuthVerdict.Missing, report.Dmarc.Verdict);
        Assert.DoesNotContain(report.Dkim, d => d.Verdict == AuthVerdict.Pass);
        Assert.Contains(OriginWarning.FromNotAuthenticated, report.Warnings);
    }

    [Fact]
    public void Results_of_a_server_unknown_to_the_account_are_ignored()
    {
        // The receiving server wrote nothing: the topmost header is the sender's.
        var report = MessageOrigin.Analyse(Headers(
            ("Authentication-Results", "mx.google.com; spf=pass smtp.mailfrom=bank.example; dkim=pass header.d=bank.example; dmarc=pass header.from=bank.example"),
            ("DKIM-Signature", "v=1; d=bank.example; s=s1; b=abc"),
            ("From", "Bank <alert@bank.example>")), "imap.example.org");

        Assert.Equal(OriginVerdict.Unverified, report.Verdict);
        Assert.Null(report.AuthServer);
        Assert.Equal(AuthVerdict.Missing, report.Dmarc.Verdict);
        Assert.Equal(AuthVerdict.Missing, Assert.Single(report.Dkim).Verdict);
        Assert.Contains(OriginWarning.UntrustedAuthenticationResults, report.Warnings);
        Assert.DoesNotContain(OriginWarning.NoAuthenticationResults, report.Warnings);
    }

    [Fact]
    public void Without_the_incoming_server_nothing_is_verified()
    {
        var report = MessageOrigin.Analyse(Headers(
            ("Authentication-Results", "mx.example.org; dmarc=pass header.from=bank.example"),
            ("From", "Bank <alert@bank.example>")), null);

        Assert.Equal(OriginVerdict.Unverified, report.Verdict);
        Assert.Contains(OriginWarning.UntrustedAuthenticationResults, report.Warnings);
    }

    [Fact]
    public void An_aligned_received_spf_pass_alone_does_not_verify_the_sender()
    {
        var report = MessageOrigin.Analyse(Headers(
            ("Received-SPF", "pass (domain of x@bank.example designates 192.0.2.1 as permitted sender) envelope-from=x@bank.example;"),
            ("From", "Bank <x@bank.example>")), "imap.example.org");

        Assert.Equal(AuthVerdict.Pass, report.Spf.Verdict);
        Assert.Equal(OriginVerdict.Unverified, report.Verdict);
    }

    [Theory]
    [InlineData("mx.example.org", "imap.example.org", true)]
    [InlineData("mx2.mail.example.org", "imap.example.org", true)]
    [InlineData("mx.google.com", "imap.gmail.com", true)]
    [InlineData("mx.google.com", "imap.example.org", false)]
    [InlineData("evil.example", "imap.gmail.com", false)]
    [InlineData("AM4PEPF00027A5F.mail.protection.outlook.com", "outlook.office365.com", true)]
    [InlineData(null, "outlook.office365.com", true)]
    [InlineData(null, "imap.example.org", false)]
    [InlineData("outlook.com.evil.example", "outlook.office365.com", false)]
    [InlineData("mx.example.org", null, false)]
    public void Authserv_ids_are_trusted_only_for_the_account_server(string? server, string? incoming, bool trusted) =>
        Assert.Equal(trusted, MessageOrigin.IsTrustedAuthServer(server, incoming));

    [Fact]
    public void Oversized_headers_are_cut_and_read_without_failing()
    {
        var huge = "from a (" + new string('(', 200_000) + " by mx.example.org with ESMTP; Thu, 13 Nov 2026 09:00:00 +0000";
        var report = MessageOrigin.Analyse(Headers(("Received", huge), ("From", "a <" + new string('a', 100_000) + "@b.example>")), "imap.example.org");

        Assert.Single(report.Route);
        Assert.Equal(OriginVerdict.Unverified, report.Verdict);
    }

    [Theory]
    [InlineData("mail.shop.example", "shop.example", true)]
    [InlineData("shop.example", "news.shop.example", true)]
    [InlineData("a.example.co.uk", "example.co.uk", true)]
    [InlineData("other.co.uk", "example.co.uk", false)]
    [InlineData("sendgrid.net", "shop.example", false)]
    public void Relaxed_alignment_compares_organizational_domains(string domain, string from, bool aligned) =>
        Assert.Equal(aligned, MessageOrigin.IsAligned(domain, from));

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.20.1.1", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("2001:4860:4860::8888", true)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("not an ip", false)]
    public void Public_addresses_are_told_apart(string ip, bool isPublic) => Assert.Equal(isPublic, MessageOrigin.IsPublic(ip));

    [Theory]
    [InlineData("Wed, 12 Nov 2026 10:22:30 +0100 (CET)", "2026-11-12T10:22:30+01:00")]
    [InlineData(" 12 Nov 2026 09:00 GMT", "2026-11-12T09:00:00+00:00")]
    [InlineData("Thu, 13 Nov 2026 09:14:03.123 -0500", "2026-11-13T09:14:03-05:00")]
    public void Received_dates_are_read(string text, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), MessageOrigin.ParseDate(text));

    [Fact]
    public void An_unreadable_date_is_null() => Assert.Null(MessageOrigin.ParseDate("yesterday"));

    private static string? AddressOrNull(string? from) => from is null ? null : from[(from.IndexOf('<', StringComparison.Ordinal) + 1)..].TrimEnd('>');
}
