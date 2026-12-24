// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application.Mail;

public sealed class UnicodeTextTests
{
    [Fact]
    public void No_character_alone_is_ever_refused()
    {
        for (var c = 0; c <= char.MaxValue; c++)
        {
            Assert.NotEmpty(UnicodeText.Decompose(((char)c).ToString()));
        }
    }

    [Fact]
    public void Every_character_outside_the_first_plane_is_accepted_whole()
    {
        for (var c = 0x10000; c <= 0x10FFFF; c++)
        {
            Assert.NotEmpty(UnicodeText.Decompose(char.ConvertFromUtf32(c)));
        }
    }

    // Not a theory: the arguments of an attribute are kept as UTF-8, where half an emoji does not exist.
    [Fact]
    public void Accents_come_apart_emoji_stay_whole_and_damage_is_marked()
    {
        Check("été", "e\u0301te\u0301");
        Check("Merci \U0001F642", "Merci \U0001F642");
        Check("a\uD83Db", "a\uFFFDb");
        Check("a\uDE42b", "a\uFFFDb");
        Check("a\uD83D", "a\uFFFD");
        Check("\uD83D\uD83D\uDE42", "\uFFFD\U0001F642");
        Check("a\uFFFFb", "a\uFFFDb");
        Check(string.Empty, string.Empty);

        static void Check(string text, string expected) => Assert.Equal(expected, UnicodeText.Decompose(text), StringComparer.Ordinal);
    }

    [Fact]
    public void Names_with_damaged_characters_are_still_found()
    {
        Assert.Equal("helene \uFFFD", Shirmail.Application.Compose.RecipientSuggestions.Fold("Hélène \uD83D"));
        Assert.Equal("helene \U0001F33B", Shirmail.Application.Compose.RecipientSuggestions.Fold("Hélène \U0001F33B"));
    }
}
