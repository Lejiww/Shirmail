// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Domain;

public sealed class ComposeRulesTests
{
    [Theory]
    [InlineData("Hello,\n\nSee you soon.\n\n-- \nAda", "Hello,\n\nSee you soon.")]
    [InlineData("Thanks!\n\nOn Monday, Bob wrote:\n> Hi\n> there", "Thanks!")]
    [InlineData("FYI\n\n---------- Forwarded message ----------\nFrom: x", "FYI")]
    [InlineData("Just text", "Just text")]
    [InlineData("", "")]
    public void Own_text_leaves_out_signature_quote_and_forwarded_message(string text, string expected) =>
        Assert.Equal(expected, ComposeRules.OwnText(text));

    [Theory]
    [InlineData("ada@gmial.com", "ada@gmail.com")]
    [InlineData("ada@gmail.con", "ada@gmail.com")]
    [InlineData("ada@gmal.com", "ada@gmail.com")]
    [InlineData("Ada.L@hotmial.fr", "Ada.L@hotmail.fr")]
    [InlineData("bob@outlok.com", "bob@outlook.com")]
    [InlineData("bob@yahooo.fr", "bob@yahoo.fr")]
    [InlineData("bob@orange.ft", "bob@orange.fr")]
    public void A_slip_in_a_common_domain_is_corrected(string typed, string expected) =>
        Assert.Equal(expected, ComposeRules.SuggestAddressFix(typed));

    [Theory]
    [InlineData("ada@gmail.com")]
    [InlineData("ada@ymail.com")]
    [InlineData("ada@gmx.de")]
    [InlineData("ada@atelier-nord.example")]
    [InlineData("ada@free.fr")]
    [InlineData("ada@example.org")]
    [InlineData("not-an-address")]
    [InlineData("ada@")]
    public void Common_unknown_or_short_domains_are_left_alone(string typed) =>
        Assert.Null(ComposeRules.SuggestAddressFix(typed));

    [Theory]
    [InlineData("Please find the report attached.")]
    [InlineData("See the attachment for details")]
    [InlineData("Vous trouverez ci-joint le devis.")]
    [InlineData("Le contrat est en pièce jointe")]
    [InlineData("voir PJ")]
    [InlineData("Te envío el archivo adjunto")]
    [InlineData("Siehe Anhang")]
    [InlineData("In allegato il documento")]
    [InlineData("Zie bijlage")]
    public void Attachment_words_are_recognized_in_several_languages(string text) =>
        Assert.True(ComposeRules.MentionsAttachment(text));

    [Theory]
    [InlineData("")]
    [InlineData("Let's detach this topic from the meeting.")]
    [InlineData("Merci, à demain")]
    [InlineData("Hello\n\n> Please find the file attached\n> Regards")]
    [InlineData("Thanks\n\n-- \nAda – files attached on request")]
    [InlineData("FYI\n\n---------- Forwarded message ----------\nSee attachment")]
    public void Quoted_text_signature_and_other_words_do_not_count(string text) =>
        Assert.False(ComposeRules.MentionsAttachment(text));

    [Fact]
    public void Recipients_are_parsed_with_names_separators_and_duplicates()
    {
        var result = ComposeRules.ParseRecipients("Ada Lovelace <ada@example.org>, bob@example.org; \"Doe, John\" <john@example.org>\nADA@example.org");
        Assert.True(result.IsValid);
        Assert.Equal(["ada@example.org", "bob@example.org", "john@example.org"], result.Addresses.Select(a => a.Address));
        Assert.Equal("Ada Lovelace", result.Addresses[0].Name);
        Assert.Equal("Doe, John", result.Addresses[2].Name);
    }

    [Fact]
    public void Invalid_recipients_are_reported_individually()
    {
        var result = ComposeRules.ParseRecipients("ok@example.org, not-an-address, Name <bad@>");
        Assert.False(result.IsValid);
        Assert.Equal(["not-an-address", "Name <bad@>"], result.Invalid);
        Assert.Single(result.Addresses);
    }

    [Fact]
    public void A_name_holding_a_comma_is_quoted_and_reads_back_as_one_recipient()
    {
        var nancy = new MailboxAddress("Muller-Klein, Anna - ACME", "anna.mk@acme.example");
        var odd = new MailboxAddress("Dr. \"Bob\" O'Neil", "bob@example.org");
        var text = ComposeRules.FormatRecipients([nancy, new MailboxAddress("Ada Lovelace", "ada@example.org"), odd]);

        Assert.Equal("\"Muller-Klein, Anna - ACME\" <anna.mk@acme.example>, Ada Lovelace <ada@example.org>, \"Dr. \\\"Bob\\\" O'Neil\" <bob@example.org>", text);
        var parsed = ComposeRules.ParseRecipients(text);
        Assert.True(parsed.IsValid);
        Assert.Equal([nancy, new MailboxAddress("Ada Lovelace", "ada@example.org"), odd], parsed.Addresses);
    }

    [Fact]
    public void A_name_pasted_without_quotes_but_with_a_comma_is_put_back_together()
    {
        var pieces = ComposeRules.SplitPastedRecipients("Muller-Klein, Anna - ACME <anna.mk@acme.example>; Bob <bob@example.org>, sam@example.org");

        Assert.Equal(["Muller-Klein, Anna - ACME <anna.mk@acme.example>", "Bob <bob@example.org>", "sam@example.org"], pieces);
        Assert.True(ComposeRules.TryParseRecipient(pieces[0], out var nancy));
        Assert.Equal(new MailboxAddress("Muller-Klein, Anna - ACME", "anna.mk@acme.example"), nancy);
        // Typed text is split as written: a word without address stays a recipient of its own (and is flagged).
        Assert.Equal(["not-an-address", "Name <bad@>"], ComposeRules.SplitPastedRecipients("not-an-address, Name <bad@>"));
    }

    [Theory]
    [InlineData("Hello", "Re: Hello")]
    [InlineData("Re: Hello", "Re: Hello")]
    [InlineData("RE: Hello", "RE: Hello")]
    [InlineData("AW: Hallo", "AW: Hallo")]
    [InlineData("RE : Bonjour", "RE : Bonjour")]
    [InlineData("Re[2]: Hello", "Re[2]: Hello")]
    [InlineData("Réf : Dossier", "Réf : Dossier")]
    [InlineData("Fwd: Hello", "Re: Fwd: Hello")]
    [InlineData("Remarks: soon", "Re: Remarks: soon")]
    [InlineData("", "Re: ")]
    public void Reply_subject_is_not_prefixed_twice(string subject, string expected) =>
        Assert.Equal(expected, ComposeRules.ReplySubject(subject));

    [Theory]
    [InlineData("Hello", "Fwd: Hello")]
    [InlineData("Fw: Hello", "Fw: Hello")]
    [InlineData("TR: Bonjour", "TR: Bonjour")]
    [InlineData("TR : Bonjour", "TR : Bonjour")]
    [InlineData("FWD : Hello", "FWD : Hello")]
    [InlineData("Re: Hello", "Fwd: Re: Hello")]
    public void Forward_subject_is_not_prefixed_twice(string subject, string expected) =>
        Assert.Equal(expected, ComposeRules.ForwardSubject(subject));

    [Fact]
    public void Reply_goes_to_the_sender_and_reply_all_excludes_ourselves()
    {
        var from = new MailboxAddress("Sophie", "sophie@example.org");
        MailboxAddress[] to = [new(null, "me@example.org"), new(null, "anne@example.org")];
        MailboxAddress[] cc = [new(null, "sophie@example.org"), new(null, "jean@example.org"), new(null, "ME@example.org")];

        var (replyTo, replyCc) = ComposeRules.ReplyRecipients(from, to, cc, "me@example.org", replyAll: false);
        Assert.Equal(["sophie@example.org"], replyTo.Select(a => a.Address));
        Assert.Empty(replyCc);

        var (allTo, allCc) = ComposeRules.ReplyRecipients(from, to, cc, "me@example.org", replyAll: true);
        Assert.Equal(["sophie@example.org"], allTo.Select(a => a.Address));
        Assert.Equal(["anne@example.org", "jean@example.org"], allCc.Select(a => a.Address));
    }

    [Fact]
    public void Replying_to_our_own_sent_message_targets_its_recipient()
    {
        var (to, _) = ComposeRules.ReplyRecipients(new MailboxAddress(null, "me@example.org"), [new(null, "client@example.org")], [], "me@example.org", replyAll: false);
        Assert.Equal(["client@example.org"], to.Select(a => a.Address));
    }

    [Fact]
    public void Quote_prefixes_every_line()
    {
        var quoted = ComposeRules.Quote("On Monday, Ada wrote:", "Hello\r\n> earlier\nBye");
        Assert.Equal("\n\nOn Monday, Ada wrote:\n> Hello\n>> earlier\n> Bye\n", quoted);
    }

    [Fact]
    public void References_chain_appends_the_parent_and_stays_bounded()
    {
        var parents = Enumerable.Range(0, 30).Select(i => $"<{i}@example.org>").ToList();
        var references = ComposeRules.ReplyReferences(parents, "<parent@example.org>");
        Assert.Equal(20, references.Count);
        Assert.Equal("<0@example.org>", references[0]);
        Assert.Equal("<parent@example.org>", references[^1]);
    }

    [Fact]
    public void References_are_written_with_angle_brackets_and_each_once()
    {
        var references = ComposeRules.ReplyReferences(["root@example.org", "<mid@example.org>", "<root@example.org>"], "mid@example.org");
        Assert.Equal(["<root@example.org>", "<mid@example.org>"], references);
    }

    [Fact]
    public void Message_ids_are_unique_and_use_the_sender_domain()
    {
        var first = ComposeRules.NewMessageId("ada@example.org");
        Assert.Matches("^<[0-9a-f]{32}@example\\.org>$", first);
        Assert.NotEqual(first, ComposeRules.NewMessageId("ada@example.org"));
    }

    [Fact]
    public void All_recipients_include_bcc_once()
    {
        var message = new OutgoingMessage(
            new MailboxAddress(null, "me@example.org"),
            [new(null, "a@example.org")],
            [new(null, "b@example.org")],
            [new(null, "c@example.org"), new(null, "A@example.org")],
            "S",
            "B",
            [],
            "<x@example.org>",
            null,
            [],
            DateTimeOffset.UtcNow);
        Assert.Equal(["a@example.org", "b@example.org", "c@example.org"], message.AllRecipients.Select(r => r.Address));
    }

    [Fact]
    public void Html_quote_escapes_the_header_and_quotes_html_or_text()
    {
        var html = ComposeRules.QuoteHtml("On Monday, <Ada> wrote:", "<p>Hi <b>there</b></p>", "Hi there");
        Assert.StartsWith("<p></p><div data-shirmail-quote=\"\"><p>On Monday, &lt;Ada&gt; wrote:</p><blockquote", html, StringComparison.Ordinal);
        Assert.EndsWith("><p>Hi <b>there</b></p></blockquote></div>", html, StringComparison.Ordinal);

        var fromText = ComposeRules.QuoteHtml("Header", null, "Line 1\nLine 2\n\n<script>x</script>");
        Assert.EndsWith("><p>Line 1<br>Line 2</p><p>&lt;script&gt;x&lt;/script&gt;</p></blockquote></div>", fromText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_signature_follows_the_rfc_3676_separator_and_is_escaped_in_html()
    {
        Assert.Equal("\n\n-- \nAda Lovelace\nAnalyst", ComposeRules.SignatureText("Ada Lovelace\r\nAnalyst\n"));
        Assert.Equal(
            "<p></p><div data-shirmail-signature=\"\"><p>-- <br>Ada &lt;b&gt;L.&lt;/b&gt;<br>Analyst</p></div>",
            ComposeRules.SignatureHtml("Ada <b>L.</b>\nAnalyst"));
        Assert.Empty(ComposeRules.SignatureText("  "));
        Assert.Empty(ComposeRules.SignatureHtml(null));
    }

    [Fact]
    public void A_new_sender_replaces_the_previous_signature_or_adds_its_own_once()
    {
        var ada = ComposeRules.SignatureText("Ada");
        var bob = ComposeRules.SignatureText("Bob");

        Assert.Equal("Hi" + bob, ComposeRules.SwapSignatureText("Hi" + ada, ada, bob, atEnd: true));
        Assert.Equal("Hi", ComposeRules.SwapSignatureText("Hi" + ada, ada, string.Empty, atEnd: true)); // the new account has none
        Assert.Equal("Hi" + bob, ComposeRules.SwapSignatureText("Hi  \n", ada, bob, atEnd: true)); // the previous one was removed
        Assert.Equal(bob + "\n\n> quoted", ComposeRules.SwapSignatureText("\n\n> quoted", ada, bob, atEnd: false)); // above a reply
        Assert.Equal("Hi" + bob, ComposeRules.SwapSignatureText("Hi" + bob, string.Empty, bob, atEnd: true)); // already there
    }

    [Fact]
    public void A_formatted_body_gets_the_same_signature_rules_and_stays_the_same_when_nothing_changes()
    {
        var ada = ComposeRules.SignatureHtml("Ada");
        var bob = ComposeRules.SignatureHtml("Bob");
        var body = "<p>Hi</p>" + bob;

        Assert.Equal("<p>Hi</p>" + bob, ComposeRules.SwapSignatureHtml("<p>Hi</p>" + ada, ada, bob, atEnd: true));
        Assert.Equal(bob + "<blockquote>q</blockquote>", ComposeRules.SwapSignatureHtml("<blockquote>q</blockquote>", ada, bob, atEnd: false));
        Assert.Same(body, ComposeRules.SwapSignatureHtml(body, ada, bob, atEnd: true));
        Assert.Same(body, ComposeRules.SwapSignatureHtml(body, ada, string.Empty, atEnd: true));
    }

    private const string Logo = "<img src=\"data:image/png;base64,iVBORw0KGgo=\" alt=\"Logo\">";

    [Fact]
    public void A_formatted_signature_is_used_in_formatted_bodies_cleaned_and_with_its_images_inside()
    {
        var html = "<p><strong>Ada</strong> <span style=\"color: #1a7f75\">Lovelace</span></p>" + Logo;

        Assert.Equal($"<p></p><div data-shirmail-signature=\"\">{html}</div>", ComposeRules.SignatureHtml("Ada Lovelace", html));
        Assert.Equal(ComposeRules.SignatureHtml("Ada"), ComposeRules.SignatureHtml("Ada", "  ")); // no formatted one: the text
        Assert.Equal(Logo, ComposeRules.CleanSignatureHtml(Logo)); // a logo alone is a signature

        var dirty = "<p onclick=\"steal()\">Ada</p><script>alert(1)</script><style>p{}</style><iframe src=\"https://x.example\"></iframe>"
            + "<img src=\"https://tracker.example/p.gif\"><img src='data:image/svg+xml;base64,PHN2Zz4='>"
            + "<a href=\"javascript:alert(1)\">x</a><a href=\"https://example.org\">site</a>" + Logo;
        var cleaned = ComposeRules.CleanSignatureHtml(dirty);
        Assert.Equal("<p>Ada</p><a href=\"#\">x</a><a href=\"https://example.org\">site</a>" + Logo, cleaned);
        Assert.Empty(ComposeRules.CleanSignatureHtml("<p> </p><img src=\"https://tracker.example/p.gif\">"));
    }

    [Fact]
    public void The_signature_block_is_replaced_even_once_the_editor_rewrote_it()
    {
        var ada = ComposeRules.SignatureHtml("Ada", "<p><strong>Ada</strong></p>");
        var bob = ComposeRules.SignatureHtml("Bob", "<p><em>Bob</em></p>");
        // As the editor gives the body back: its own attribute order, no empty paragraph.
        var rewritten = "<p>Hi</p><div class=\"sig\" data-shirmail-signature=\"\"><p><strong>Ada</strong></p><div><p>&nbsp;</p></div></div><p>after</p>";

        var swapped = ComposeRules.SwapSignatureHtml(rewritten, ada, bob, atEnd: true);

        Assert.Equal("<p>Hi</p><div data-shirmail-signature=\"\"><p><em>Bob</em></p></div><p>after</p>", swapped);
        Assert.Equal("<p>Hi</p><p>after</p>", ComposeRules.SwapSignatureHtml(rewritten, ada, string.Empty, atEnd: true));
        // A block that is not the previous signature (other words) is left alone.
        Assert.Same(rewritten, ComposeRules.SwapSignatureHtml(rewritten, ComposeRules.SignatureHtml("Carl"), string.Empty, atEnd: true));
    }

    [Theory]
    [InlineData("bob@gmial.com", "bob@gmail.com")]
    [InlineData("Bob <BOB@gmial.com>, ann@example.org", "Bob <bob@gmail.com>, ann@example.org")]
    [InlineData("jimbob@gmial.com; bob@gmial.com.au", "jimbob@gmial.com; bob@gmial.com.au")]
    [InlineData("", "")]
    public void A_corrected_address_replaces_only_the_whole_address_typed(string field, string expected) =>
        Assert.Equal(expected, ComposeRules.ReplaceAddress(field, "bob@gmial.com", "bob@gmail.com"));

    [Fact]
    public void A_corrected_address_is_written_as_it_is() =>
        Assert.Equal("a$1b@example.org", ComposeRules.ReplaceAddress("ab@exmaple.org", "ab@exmaple.org", "a$1b@example.org"));
}
