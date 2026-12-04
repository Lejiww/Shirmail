// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MailKit.Search;
using Shirmail.Application.Mail;
using Shirmail.Infrastructure.Mail;
using MailSearchTerm = Shirmail.Application.Mail.SearchTerm;
using SearchQuery = MailKit.Search.SearchQuery;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>What a search typed by the user asks an IMAP server (no wildcard there, substrings only).</summary>
public sealed class ImapSearchTermsTests
{
    private static SearchQuery Imap(string text) => MailKitImapSession.WithTerms(SearchQuery.All, SearchSyntax.Parse(text));

    private static IEnumerable<SearchQuery> Keys(SearchQuery query) =>
        query is BinarySearchQuery { Term: MailKit.Search.SearchTerm.And } and
            ? Keys(and.Left).Concat(Keys(and.Right))
            : query == SearchQuery.All ? [] : [query];

    [Theory]
    [InlineData("from:paul", MailKit.Search.SearchTerm.FromContains)]
    [InlineData("to:sophie", MailKit.Search.SearchTerm.ToContains)]
    [InlineData("cc:anne", MailKit.Search.SearchTerm.CcContains)]
    [InlineData("subject:devis", MailKit.Search.SearchTerm.SubjectContains)]
    [InlineData("devis", MailKit.Search.SearchTerm.MessageContains)]
    public void Each_field_uses_its_imap_key(string input, MailKit.Search.SearchTerm key)
    {
        var text = Assert.IsType<TextSearchQuery>(Assert.Single(Keys(Imap(input))));
        Assert.Equal(key, text.Term);
        Assert.Equal(input[(input.IndexOf(':') + 1)..], text.Text);
    }

    [Fact]
    public void A_wildcard_asks_for_every_part_between_stars()
    {
        var keys = Keys(Imap("ma*son")).Cast<TextSearchQuery>().ToList();
        Assert.Equal(["ma", "son"], keys.Select(k => k.Text));
        Assert.Equal("@gmail.com", Assert.IsType<TextSearchQuery>(Assert.Single(Keys(Imap("from:*@gmail.com")))).Text);
    }

    [Fact]
    public void An_exclusion_becomes_not()
    {
        var not = Assert.IsType<UnarySearchQuery>(Assert.Single(Keys(Imap("-from:shop"))));
        Assert.Equal(MailKit.Search.SearchTerm.Not, not.Term);
        var inner = Assert.IsType<TextSearchQuery>(not.Operand);
        Assert.Equal(MailKit.Search.SearchTerm.FromContains, inner.Term);
        Assert.Equal("shop", inner.Text);
    }

    [Fact]
    public void Terms_reach_the_cleanup_search_too()
    {
        var criteria = new MailSearch { Terms = [new MailSearchTerm(SearchField.Subject, "promo")] };
        Assert.Single(criteria.Terms);
        Assert.Equal("promo", Assert.IsType<TextSearchQuery>(Assert.Single(Keys(MailKitImapSession.WithTerms(SearchQuery.All, criteria.Terms)))).Text);
    }
}
