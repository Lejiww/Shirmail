// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class RuleEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static RuleFacts Facts(string subject = "Your invoice for November", string from = "billing@power.test", long size = 300_000, bool attachments = true, int ageDays = 3, MessageMarks flags = MessageMarks.None) =>
        new(new MessageSummary(
            new MessageKey(1), new FolderId(1), 10, 1, subject, new MailboxAddress("Power Co", from),
            [new MailboxAddress("Me", "me@home.test")], Now.AddDays(-ageDays), "Please find attached", flags, attachments, size), Now);

    private static RuleFacts WithContent(RuleFacts facts) => facts with
    {
        Content = new MessageContent(new MessageKey(1), "Amount due: 42 EUR\nThank you", false, [new MailboxAddress(null, "accounting@home.test")], [new AttachmentInfo("invoice-11.pdf", "application/pdf", 12_000, "2")]),
        Headers = [new HeaderField("List-Id", "<news.power.test>", "List-Id: <news.power.test>"), new HeaderField("X-Priority", "1", "X-Priority: 1")],
    };

    private static bool Check(RuleField field, RuleOperator op, string value = "", RuleFacts? facts = null, string? name = null) =>
        RuleEvaluator.Check(new RuleCondition(field, op, value, name), facts ?? WithContent(Facts()));

    [Theory]
    [InlineData(RuleField.From, RuleOperator.Contains, "billing@", true)]
    [InlineData(RuleField.From, RuleOperator.Contains, "power co", true)]
    [InlineData(RuleField.From, RuleOperator.Is, "BILLING@power.test", true)]
    [InlineData(RuleField.From, RuleOperator.IsNot, "billing@power.test", false)]
    [InlineData(RuleField.SenderDomain, RuleOperator.Is, "power.test", true)]
    [InlineData(RuleField.Subject, RuleOperator.StartsWith, "your", true)]
    [InlineData(RuleField.Subject, RuleOperator.EndsWith, "november", true)]
    [InlineData(RuleField.Subject, RuleOperator.NotContains, "invoice", false)]
    [InlineData(RuleField.Subject, RuleOperator.Contains, "receipt;invoice", true)]
    [InlineData(RuleField.Subject, RuleOperator.Matches, @"invoice\s+for\s+\w+", true)]
    [InlineData(RuleField.Subject, RuleOperator.Matches, "(bad", false)]
    [InlineData(RuleField.To, RuleOperator.Contains, "me@home", true)]
    [InlineData(RuleField.Cc, RuleOperator.Contains, "accounting@", true)]
    [InlineData(RuleField.AnyRecipient, RuleOperator.Contains, "accounting@", true)]
    [InlineData(RuleField.Body, RuleOperator.Contains, "amount due", true)]
    [InlineData(RuleField.Body, RuleOperator.Matches, @"\d+ EUR", true)]
    [InlineData(RuleField.AttachmentName, RuleOperator.EndsWith, ".pdf", true)]
    [InlineData(RuleField.AttachmentName, RuleOperator.Contains, ".exe", false)]
    [InlineData(RuleField.AttachmentCount, RuleOperator.GreaterThan, "0", true)]
    [InlineData(RuleField.HasAttachment, RuleOperator.IsTrue, "", true)]
    [InlineData(RuleField.Size, RuleOperator.GreaterThan, "200", true)]
    [InlineData(RuleField.Size, RuleOperator.LessThan, "200", false)]
    [InlineData(RuleField.AgeDays, RuleOperator.GreaterThan, "2", true)]
    [InlineData(RuleField.IsMailingList, RuleOperator.IsTrue, "", true)]
    [InlineData(RuleField.IsUnread, RuleOperator.IsTrue, "", true)]
    [InlineData(RuleField.IsFlagged, RuleOperator.IsFalse, "", true)]
    [InlineData(RuleField.IsReply, RuleOperator.IsTrue, "", false)]
    [InlineData(RuleField.Body, RuleOperator.IsNotEmpty, "", true)]
    public void Each_field_and_operator(RuleField field, RuleOperator op, string value, bool expected) =>
        Assert.Equal(expected, Check(field, op, value));

    [Fact]
    public void A_header_is_looked_at_by_its_name()
    {
        Assert.True(Check(RuleField.Header, RuleOperator.Is, "1", name: "x-priority"));
        Assert.False(Check(RuleField.Header, RuleOperator.Is, "1", name: "X-Other"));
        Assert.False(Check(RuleField.Header, RuleOperator.Is, "1", name: " "));
    }

    [Fact]
    public void What_was_not_downloaded_never_matches()
    {
        var bare = Facts();
        Assert.False(Check(RuleField.Body, RuleOperator.Contains, "amount", bare));
        Assert.False(Check(RuleField.Body, RuleOperator.NotContains, "amount", bare));
        Assert.False(Check(RuleField.AttachmentName, RuleOperator.Contains, "pdf", bare));
        Assert.False(Check(RuleField.IsMailingList, RuleOperator.IsFalse, "", bare));
        Assert.True(Check(RuleField.AnyRecipient, RuleOperator.Contains, "me@", bare));
    }

    [Fact]
    public void Groups_combine_all_any_and_none_and_nest()
    {
        var facts = WithContent(Facts());
        var fromBank = new RuleCondition(RuleField.From, RuleOperator.Contains, "bank");
        var fromPower = new RuleCondition(RuleField.From, RuleOperator.Contains, "power");
        var invoice = new RuleCondition(RuleField.Subject, RuleOperator.Contains, "invoice");
        var pdf = new RuleCondition(RuleField.AttachmentName, RuleOperator.EndsWith, ".pdf");

        Assert.True(RuleEvaluator.Matches(RuleGroup.Of(RuleMatch.All, fromPower, invoice), facts));
        Assert.False(RuleEvaluator.Matches(RuleGroup.Of(RuleMatch.All, fromBank, invoice), facts));
        Assert.True(RuleEvaluator.Matches(RuleGroup.Of(RuleMatch.Any, fromBank, invoice), facts));
        Assert.True(RuleEvaluator.Matches(RuleGroup.Of(RuleMatch.None, fromBank), facts));
        Assert.False(RuleEvaluator.Matches(RuleGroup.Of(RuleMatch.None, fromBank, pdf), facts));

        // From the power company and (an invoice or a PDF) and not from the bank.
        var nested = new RuleGroup(RuleMatch.All, [fromPower], [RuleGroup.Of(RuleMatch.Any, invoice, pdf), RuleGroup.Of(RuleMatch.None, fromBank)]);
        Assert.True(RuleEvaluator.Matches(nested, facts));
        Assert.False(RuleEvaluator.Matches(nested, WithContent(Facts(from: "billing@bank.test"))));
        Assert.True(RuleEvaluator.Matches(RuleGroup.Empty, facts));
        Assert.True(RuleEvaluator.Matches(RuleGroup.Empty with { Match = RuleMatch.Any }, facts));
    }

    [Fact]
    public void A_script_condition_asks_the_engine_and_is_false_without_one()
    {
        var script = RuleGroup.Of(RuleMatch.All, new RuleCondition(RuleField.Script, RuleOperator.IsTrue, "return message.size > 1;"));
        Assert.False(RuleEvaluator.Matches(script, Facts()));
        Assert.True(RuleEvaluator.Matches(script, Facts(), (code, f) => code.Contains("size", StringComparison.Ordinal) && f.Message.Size > 1));
    }

    [Fact]
    public void Content_and_headers_are_fetched_only_when_a_condition_needs_them()
    {
        Assert.False(RuleGroup.Of(RuleMatch.All, new RuleCondition(RuleField.Subject, RuleOperator.Contains, "a")).NeedsContent);
        Assert.True(new RuleGroup(RuleMatch.All, [], [RuleGroup.Of(RuleMatch.Any, new RuleCondition(RuleField.Body, RuleOperator.Contains, "a"))]).NeedsContent);
        Assert.True(RuleGroup.Of(RuleMatch.All, new RuleCondition(RuleField.Header, RuleOperator.Contains, "a", "List-Id")).NeedsHeaders);
    }

    [Fact]
    public void The_script_sees_plain_values_of_the_message()
    {
        var message = ScriptMessage.Of(WithContent(Facts()) with { Account = "me@home.test", FolderPath = "INBOX" });
        Assert.Equal("Power Co <billing@power.test>", message.From);
        Assert.Equal(["accounting@home.test"], message.Cc);
        Assert.Equal("<news.power.test>", message.Headers["list-id"]);
        Assert.Equal("invoice-11.pdf", Assert.Single(message.Attachments).Name);
        Assert.Equal(("me@home.test", "INBOX"), (message.Account, message.Folder));
    }

    [Fact]
    public void Script_requests_become_steps_with_their_folder()
    {
        var folders = new[] { new MailFolder(new FolderId(7), new AccountId(Guid.NewGuid()), "Work/Invoices", "Invoices", '/', SpecialFolder.None, 0, 0, true) };
        Assert.Equal(new RuleStep(RuleAction.Move, new FolderId(7)), ScriptActions.ToStep(new ScriptRequest("move", "invoices"), folders));
        Assert.Equal(new RuleStep(RuleAction.Move, new FolderId(7)), ScriptActions.ToStep(new ScriptRequest("move", "Work/Invoices"), folders));
        Assert.Null(ScriptActions.ToStep(new ScriptRequest("move", "Nowhere"), folders));
        Assert.Null(ScriptActions.ToStep(new ScriptRequest("format", "c:"), folders));
        Assert.Equal(new RuleStep(RuleAction.Snooze, Value: "4"), ScriptActions.ToStep(new ScriptRequest("snooze", " 4 "), folders));
    }
}
