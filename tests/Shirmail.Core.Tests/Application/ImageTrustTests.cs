// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class ImageTrustTests
{
    private static OriginReport Origin(string dmarc, string from = "News <news@shop.example>", string server = "mx.example.org") =>
        MessageOrigin.Analyse(
            [
                new HeaderField("From", from, "From: " + from),
                new HeaderField("Authentication-Results", $"{server}; dmarc={dmarc} header.from=shop.example", $"Authentication-Results: {server}; dmarc={dmarc} header.from=shop.example"),
            ],
            "imap.example.org");

    [Fact]
    public void Nobody_is_trusted_until_the_user_adds_them()
    {
        var preferences = new UserPreferences();
        Assert.Empty(preferences.ImageSenders);
        Assert.False(ImageTrust.IsTrusted(preferences, "news@shop.example"));

        preferences = ImageTrust.With(preferences, " News@Shop.Example ");
        Assert.Equal(["news@shop.example"], preferences.ImageSenders);
        Assert.True(ImageTrust.IsTrusted(preferences, "NEWS@shop.example"));
        Assert.False(ImageTrust.IsTrusted(preferences, "other@shop.example"));
        Assert.Same(preferences, ImageTrust.With(preferences, "news@shop.example"));

        Assert.Empty(ImageTrust.Without(preferences, "News@shop.example").ImageSenders);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("@shop.example")]
    [InlineData("news@")]
    public void What_is_not_an_address_is_never_kept(string input)
    {
        Assert.Null(ImageTrust.Normalize(input));
        Assert.Empty(ImageTrust.With(new UserPreferences(), input).ImageSenders);
        Assert.Empty(new UserPreferences { ImageSenders = [input] }.Normalize().ImageSenders);
    }

    [Fact]
    public void The_list_is_kept_clean_and_bounded()
    {
        var many = Enumerable.Range(0, ImageTrust.MaxSenders + 20).Select(i => $"a{i}@example.org").Append("A1@example.org").ToList();
        var kept = new UserPreferences { ImageSenders = many }.Normalize().ImageSenders;
        Assert.Equal(ImageTrust.MaxSenders, kept.Count);
        Assert.Equal(kept.Count, kept.Distinct().Count());
        Assert.Equal($"a{ImageTrust.MaxSenders + 19}@example.org", kept[^1]);
    }

    [Fact]
    public void Only_a_message_that_passed_dmarc_for_the_senders_domain_is_proven()
    {
        Assert.True(ImageTrust.IsProven(Origin("pass"), "news@shop.example"));
        Assert.True(ImageTrust.IsProven(Origin("pass"), "Billing@SHOP.example"));

        Assert.False(ImageTrust.IsProven(Origin("fail"), "news@shop.example"));
        Assert.False(ImageTrust.IsProven(Origin("none"), "news@shop.example"));
        Assert.False(ImageTrust.IsProven(null, "news@shop.example"));
        // Passed, but for another domain than the address trusted.
        Assert.False(ImageTrust.IsProven(Origin("pass"), "news@other.example"));
        // A result written by a server that is not the user's own proves nothing.
        Assert.False(ImageTrust.IsProven(Origin("pass", server: "mx.attacker.example"), "news@shop.example"));
    }
}
