// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Tests.ViewModels;

/// <summary>Addresses written in the text of a message are found, without the punctuation around them.</summary>
public sealed class TextLinksTests
{
    private static string[] Addresses(string text) => [.. TextLinks.Find(text).Select(link => link.Address)];

    [Theory]
    [InlineData("Voir https://example.org/a?b=1&c=2 pour la suite", "https://example.org/a?b=1&c=2")]
    [InlineData("Voir http://example.org.", "http://example.org")]
    [InlineData("(https://example.org/page)", "https://example.org/page")]
    [InlineData("https://example.org/wiki/Mail_(client), puis", "https://example.org/wiki/Mail_(client)")]
    [InlineData("Site : www.example.org !", "https://www.example.org")]
    [InlineData("<https://example.org/x>", "https://example.org/x")]
    [InlineData("« https://example.org/x »", "https://example.org/x")]
    [InlineData("Écrire à paul.martin@example.org, merci", "mailto:paul.martin@example.org")]
    [InlineData("HTTPS://EXAMPLE.ORG/A", "HTTPS://EXAMPLE.ORG/A")]
    public void An_address_is_found_without_the_punctuation_of_its_sentence(string text, string expected)
    {
        Assert.Equal([expected], Addresses(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Rien à suivre ici, ni là.")]
    [InlineData("version 1.2.3 et fichier notes.txt")]
    [InlineData("http:// et www. seuls")]
    [InlineData("javascript:alert(1) file:///C:/x")]
    public void A_text_without_address_has_no_link(string text)
    {
        Assert.Empty(TextLinks.Find(text));
    }

    [Fact]
    public void Each_link_says_where_it_is_written()
    {
        const string text = "Un : https://example.org/a.\nDeux : paul@example.org\nTrois : www.example.org/b";
        var links = TextLinks.Find(text);

        Assert.Equal(3, links.Count);
        Assert.Equal(["https://example.org/a", "paul@example.org", "www.example.org/b"], links.Select(link => text.Substring(link.Start, link.Length)));
        Assert.Equal(["https://example.org/a", "mailto:paul@example.org", "https://www.example.org/b"], links.Select(link => link.Address));
    }

    [Fact]
    public void A_text_full_of_addresses_stops_at_a_bound()
    {
        var text = string.Join(' ', Enumerable.Range(0, 5000).Select(i => $"https://example.org/{i}"));
        Assert.Equal(2000, TextLinks.Find(text).Count);
    }
}
