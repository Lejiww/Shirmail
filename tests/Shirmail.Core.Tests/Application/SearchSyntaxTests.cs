// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class SearchSyntaxTests
{
    [Fact]
    public void Plain_words_are_required_anywhere() =>
        Assert.Equal([new SearchTerm(SearchField.Any, "facture"), new SearchTerm(SearchField.Any, "octobre")], SearchSyntax.Parse("facture  octobre"));

    [Theory]
    [InlineData("from:paul", SearchField.From, "paul")]
    [InlineData("to:sophie", SearchField.To, "sophie")]
    [InlineData("cc:anne@example.org", SearchField.Cc, "anne@example.org")]
    [InlineData("subject:devis", SearchField.Subject, "devis")]
    [InlineData("FROM:Paul", SearchField.From, "Paul")]
    [InlineData("from: paul", SearchField.From, "paul")]
    [InlineData("from:*@gmail.com", SearchField.From, "*@gmail.com")]
    public void A_field_restricts_its_term(string input, SearchField field, string text) =>
        Assert.Equal([new SearchTerm(field, text)], SearchSyntax.Parse(input));

    [Fact]
    public void Quotes_make_an_exact_phrase_with_or_without_field()
    {
        Assert.Equal([new SearchTerm(SearchField.From, "Paul Martin", Exact: true), new SearchTerm(SearchField.Any, "devis")], SearchSyntax.Parse("from:\"Paul Martin\" devis"));
        Assert.Equal([new SearchTerm(SearchField.Any, "devis signé", Exact: true)], SearchSyntax.Parse("\"devis signé\""));

        // An unclosed quote runs to the end.
        Assert.Equal([new SearchTerm(SearchField.Any, "devis signé", Exact: true)], SearchSyntax.Parse("\"devis signé"));
    }

    [Fact]
    public void A_minus_excludes_a_term()
    {
        Assert.Equal(
            [new SearchTerm(SearchField.Any, "devis"), new SearchTerm(SearchField.Any, "newsletter", Negated: true), new SearchTerm(SearchField.From, "shop", Negated: true)],
            SearchSyntax.Parse("devis -newsletter -from:shop"));

        // A dash alone or inside a word is text.
        Assert.Equal([new SearchTerm(SearchField.Any, "porte-clés")], SearchSyntax.Parse("- porte-clés"));
    }

    [Theory]
    [InlineData("cert*")]
    [InlineData("*maison")]
    [InlineData("ma*son")]
    [InlineData("*mais*")]
    [InlineData("r?union")]
    public void Wildcards_are_kept_in_the_term(string input)
    {
        var term = Assert.Single(SearchSyntax.Parse(input));
        Assert.Equal(input, term.Text);
        Assert.True(term.HasWildcard);
    }

    [Fact]
    public void Fragments_are_the_parts_between_wildcards()
    {
        Assert.Equal(["ma", "son"], new SearchTerm(SearchField.Any, "ma*son").Fragments);
        Assert.Equal(["@gmail.com"], new SearchTerm(SearchField.From, "*@gmail.com").Fragments);
        Assert.Equal(["devis"], new SearchTerm(SearchField.Any, "devis").Fragments);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*")]
    [InlineData("-* ?")]
    [InlineData("from:")]
    [InlineData("\"\"")]
    public void Nothing_to_search_gives_no_term(string input) =>
        Assert.Empty(SearchSyntax.Parse(input));

    [Fact]
    public void Unknown_prefixes_stay_plain_text()
    {
        Assert.Equal([new SearchTerm(SearchField.Any, "https://example.org")], SearchSyntax.Parse("https://example.org"));
        Assert.Equal([new SearchTerm(SearchField.Any, "note:")], SearchSyntax.Parse("note:"));
    }

    [Fact]
    public void Too_many_terms_are_cut() =>
        Assert.Equal(SearchSyntax.MaxTerms, SearchSyntax.Parse(string.Join(' ', Enumerable.Range(0, 40).Select(i => "w" + i))).Count);

    [Fact]
    public void A_query_with_only_exclusions_is_not_empty() =>
        Assert.False(new SearchQuery(default, "-newsletter").IsEmpty);
}
