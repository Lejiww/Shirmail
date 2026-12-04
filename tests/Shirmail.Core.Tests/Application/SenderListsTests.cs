// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class SenderListsTests
{
    private static SenderRule Rule(string pattern, SenderListKind kind) => new(0, pattern, kind, default);

    [Theory]
    [InlineData("Ada@Example.org", "ada@example.org")]
    [InlineData(" <ada@example.org> ", "ada@example.org")]
    [InlineData("example.org", "@example.org")]
    [InlineData("@Example.org", "@example.org")]
    [InlineData("*@example.org", "@example.org")]
    [InlineData("news.example.co.uk", "@news.example.co.uk")]
    public void Addresses_and_domains_are_normalized(string input, string expected) =>
        Assert.Equal(expected, SenderLists.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("ada")]
    [InlineData("ada@")]
    [InlineData("ada @example.org")]
    [InlineData("example")]
    [InlineData("@.org")]
    [InlineData("exa_mple.org")]
    public void Anything_else_is_refused(string input) =>
        Assert.Null(SenderLists.Normalize(input));

    [Fact]
    public void An_address_rule_wins_over_its_domain_and_allowed_wins_at_the_same_level()
    {
        var rules = new[]
        {
            Rule("@example.org", SenderListKind.Blocked),
            Rule("boss@example.org", SenderListKind.Allowed),
            Rule("@mail.example.org", SenderListKind.Allowed),
            Rule("@promo.test", SenderListKind.Blocked),
        };

        Assert.Equal(SenderListKind.Blocked, SenderLists.Classify(rules, "anyone@example.org"));
        Assert.Equal(SenderListKind.Allowed, SenderLists.Classify(rules, "Boss@Example.org"));
        Assert.Equal(SenderListKind.Allowed, SenderLists.Classify(rules, "x@mail.example.org"));      // closer domain
        Assert.Equal(SenderListKind.Blocked, SenderLists.Classify(rules, "x@deals.promo.test"));      // subdomain
        Assert.Null(SenderLists.Classify(rules, "x@notexample.org"));
        Assert.Null(SenderLists.Classify(rules, null));

        var overlap = new[] { Rule("@a.test", SenderListKind.Blocked), Rule("@a.test", SenderListKind.Allowed) };
        Assert.Equal(SenderListKind.Allowed, SenderLists.Classify(overlap, "x@a.test"));
    }
}
