// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application.Mail;

public sealed class LoginCodesTests
{
    [Theory]
    [InlineData("Votre code de connexion est 004271", "004271")]
    [InlineData("Your verification code is 482 931", "482931")]
    [InlineData("Dein Anmeldecode lautet 482931", "482931")]
    [InlineData("Tu código de verificación es: 7351", "7351")]
    [InlineData("Il tuo codice di verifica è 55-0142", "550142")]
    [InlineData("Seu código de verificação: 00912345", "00912345")]
    [InlineData("Je verificatiecode is 918273.", "918273")]
    [InlineData("Twój kod weryfikacyjny to 662210", "662210")]
    [InlineData("Use 330 512 as your one-time password.", "330512")]
    [InlineData("Enter this code to sign in: 802-441\nIt expires in 10 minutes.", "802441")]
    public void A_code_next_to_a_word_of_sign_in_is_found_in_every_language(string text, string code) =>
        Assert.Equal(code, LoginCodes.Find("Message", text));

    [Fact]
    public void The_code_on_the_line_after_its_title_is_found()
    {
        Assert.Equal("004271", LoginCodes.Find("Your account", "Hello,\n\nYour security code:\n\n004271\n\nIf this was not you, ignore this message."));
        Assert.Equal("004271", LoginCodes.Find("Your sign-in code", "Hello,\n\n004271\n\nThe team"));
    }

    [Theory]
    [InlineData("Code promo 482931 : -20 % sur tout.")]
    [InlineData("Commande 004271 expédiée.")]
    [InlineData("Your order 482931 has shipped. Track parcel 99887766.")]
    [InlineData("The meeting is on 12/03/2026 at 10:30.")]
    [InlineData("Total: 1234.50 €")]
    [InlineData("Invoice reference 552211 is due.")]
    [InlineData("Call us on 0145 2266.")]
    [InlineData("Your number is 482931.")]
    [InlineData("Version 2026 is out.")]
    public void A_number_without_a_word_of_sign_in_or_with_another_meaning_is_not_a_code(string text) =>
        Assert.Null(LoginCodes.Find("Hello", text));

    [Fact]
    public void Digits_in_a_link_an_address_a_quote_a_forward_or_a_signature_are_left_out()
    {
        Assert.Null(LoginCodes.Find("Sign in", "Your verification code: https://example.org/verify?code=482931"));
        Assert.Null(LoginCodes.Find("Hi", "Thanks.\n\n> Your verification code is 482931"));
        Assert.Null(LoginCodes.Find("Hi", "See below.\n\nOn Monday, Ada wrote:\nYour verification code is 482931"));
        Assert.Null(LoginCodes.Find("Fwd: code", "FYI\n\n---------- Forwarded message ---------\nYour verification code is 482931"));
        Assert.Null(LoginCodes.Find("Hi", "Thanks.\n-- \nAda\nVerification code desk 482931"));
    }

    [Fact]
    public void Two_different_codes_give_none_and_the_same_code_twice_gives_it()
    {
        Assert.Null(LoginCodes.Find("Codes", "Your verification code is 111222. Your new verification code is 333444."));
        Assert.Equal("482931", LoginCodes.Find("Your verification code is 482931", "Your verification code is 482 931."));
    }

    [Fact]
    public void In_html_only_the_visible_text_is_read()
    {
        const string html = """
            <html><head><style>.x{}</style><title>verification code 999999</title></head><body>
            <p style="display:none">Your verification code is 111111</p>
            <div hidden>verification code 222222</div>
            <a href="https://example.org/?code=333333" title="verification code 444444">Open</a>
            <p>Your <b>verification code</b> is <span>004271</span></p>
            <blockquote>verification code 555555</blockquote>
            </body></html>
            """;
        Assert.Equal("004271", LoginCodes.Find("Sign in", null, html));
        var visible = LoginCodes.VisibleText(html);
        Assert.DoesNotContain("111111", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("444444", visible, StringComparison.Ordinal);
    }

    [Fact]
    public void A_very_long_text_is_read_quickly_and_only_its_beginning()
    {
        var filler = string.Concat(Enumerable.Repeat("Lorem ipsum 123 dolor 4567 sit amet. ", 50_000));
        var watch = Stopwatch.StartNew();
        Assert.Null(LoginCodes.Find("Hi", filler + "Your verification code is 482931"));
        Assert.Equal("482931", LoginCodes.Find("Hi", "Your verification code is 482931\n" + filler));
        Assert.Null(LoginCodes.Find("Hi", null, "<p>" + string.Concat(Enumerable.Repeat("<span>x</span>", 100_000)) + "</p>"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData("Merci pour le plan \U0001F642\n\u00C0 jeudi !", null)]
    [InlineData("\U0001F511 Votre code de connexion est 004271 \U0001F44D\U0001F3FD", "004271")]
    [InlineData("\U0001D403\U0001D41A\U0001D42D\U0001D41E\nYour verification code is 482931", "482931")]
    public void Emoji_never_stop_the_reading(string text, string? code)
    {
        Assert.Equal(code, LoginCodes.Find("Message", text));
        Assert.Equal(code, LoginCodes.Find("Message \U0001F642", null, "<p>" + text.Replace("\n", "</p><p>", StringComparison.Ordinal) + "</p>"));
    }

    // Not a theory: the arguments of an attribute are kept as UTF-8, where half an emoji does not exist.
    [Fact]
    public void Damaged_characters_never_stop_the_reading()
    {
        foreach (var damaged in new[] { "\uD83D", "\uDE42", "\uDE42\uD83D", "\uFFFE", "\uFFFF" })
        {
            Assert.Equal("482931", LoginCodes.Find("Message " + damaged, $"Cut {damaged}\nYour verification code is 482931"));
            Assert.Null(LoginCodes.Find("Message", $"Cut {damaged} 482931"));
        }
    }

    [Fact]
    public void A_text_cut_at_its_limit_in_the_middle_of_an_emoji_is_still_read()
    {
        const string start = "Your verification code is 482931\n";
        var text = start + new string('x', LoginCodes.MaxTextLength - start.Length - 1) + "\U0001F642";
        Assert.Equal("482931", LoginCodes.Find("Hi", text));
    }

    [Fact]
    public void Nothing_found_in_an_empty_message() =>
        Assert.Null(LoginCodes.Find(null, null, null));
}
