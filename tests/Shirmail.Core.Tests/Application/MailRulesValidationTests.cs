// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class MailRulesValidationTests
{
    private static readonly AccountId Account = new(Guid.NewGuid());

    private static MailRule Rule(string name, string text, RuleAction action, FolderId? folder = null) =>
        MailRule.Simple(Account, name, RuleField.From, text, action, folder);

    private static MailRule With(RuleGroup conditions, params RuleStep[] actions) => new(0, Account, "Rule", conditions, actions, true, 0);

    private static MailRule When(RuleCondition condition) => With(RuleGroup.Of(RuleMatch.All, condition), new RuleStep(RuleAction.MarkRead));

    /// <summary>A script engine that knows one bad script.</summary>
    private sealed class Scripts : IRuleScriptEngine
    {
        public string? Check(string script) => script.Contains("syntax error", StringComparison.Ordinal) ? "Unexpected token" : null;

        public ScriptOutcome Run(string script, ScriptMessage message, CancellationToken cancellationToken) => new(true, [], []);
    }

    [Fact]
    public void A_rule_needs_a_name_a_text_and_a_folder_to_move_to()
    {
        Assert.Equal(RuleProblem.NameMissing, MailRules.Validate(Rule(" ", "a@b.test", RuleAction.Archive), null));
        Assert.Equal(RuleProblem.TextMissing, MailRules.Validate(Rule("A", "  ", RuleAction.Archive), null));
        Assert.Equal(RuleProblem.FolderMissing, MailRules.Validate(Rule("A", "a@b.test", RuleAction.Move), null));
        Assert.Equal(RuleProblem.None, MailRules.Validate(Rule("A", "a@b.test", RuleAction.Move, new FolderId(3)), null));
    }

    [Fact]
    public void A_rule_applied_without_saving_needs_no_name()
    {
        Assert.Equal(RuleProblem.None, MailRules.ValidateCriteria(Rule(string.Empty, "a@b.test", RuleAction.MarkRead), null));
        Assert.Equal(RuleProblem.TextMissing, MailRules.ValidateCriteria(Rule(string.Empty, string.Empty, RuleAction.MarkRead), null));
        Assert.Equal(RuleProblem.FolderMissing, MailRules.ValidateCriteria(Rule(string.Empty, "a@b.test", RuleAction.Move), null));
    }

    [Fact]
    public void Each_condition_and_action_is_checked()
    {
        Assert.Equal(RuleProblem.PatternInvalid, MailRules.ValidateCriteria(When(new RuleCondition(RuleField.Subject, RuleOperator.Matches, "inv(oice")), null));
        Assert.Equal(RuleProblem.NumberInvalid, MailRules.ValidateCriteria(When(new RuleCondition(RuleField.Size, RuleOperator.GreaterThan, "big")), null));
        Assert.Equal(RuleProblem.HeaderMissing, MailRules.ValidateCriteria(When(new RuleCondition(RuleField.Header, RuleOperator.Contains, "x")), null));
        Assert.Equal(RuleProblem.None, MailRules.ValidateCriteria(When(new RuleCondition(RuleField.Body, RuleOperator.IsEmpty)), null));
        Assert.Equal(RuleProblem.None, MailRules.ValidateCriteria(When(new RuleCondition(RuleField.HasAttachment, RuleOperator.IsTrue)), null));
        Assert.Equal(RuleProblem.None, MailRules.ValidateCriteria(With(RuleGroup.Empty, new RuleStep(RuleAction.Flag)), null));

        Assert.Equal(RuleProblem.ActionMissing, MailRules.ValidateCriteria(With(RuleGroup.Empty), null));
        Assert.Equal(RuleProblem.NumberInvalid, MailRules.ValidateCriteria(With(RuleGroup.Empty, new RuleStep(RuleAction.Snooze, Value: "0")), null));
        Assert.Equal(RuleProblem.NoticeMissing, MailRules.ValidateCriteria(With(RuleGroup.Empty, new RuleStep(RuleAction.Notify)), null));
        Assert.Equal(RuleProblem.AddressInvalid, MailRules.ValidateCriteria(With(RuleGroup.Empty, new RuleStep(RuleAction.Forward, Value: "nobody")), null));
        Assert.Equal(RuleProblem.TemplateMissing, MailRules.ValidateCriteria(With(RuleGroup.Empty, new RuleStep(RuleAction.ReplyWithTemplate)), null));
        Assert.Equal(RuleProblem.None, MailRules.ValidateCriteria(With(RuleGroup.Empty, new RuleStep(RuleAction.Forward, Value: "me@home.test"), new RuleStep(RuleAction.StopRules)), null));
    }

    [Fact]
    public void Scripts_need_an_engine_and_must_compile()
    {
        var condition = When(new RuleCondition(RuleField.Script, RuleOperator.IsTrue, "return true;"));
        Assert.Equal(RuleProblem.ScriptsUnavailable, MailRules.ValidateCriteria(condition, null));
        Assert.Equal(RuleProblem.None, MailRules.ValidateCriteria(condition, new Scripts()));
        Assert.Equal(RuleProblem.ScriptInvalid, MailRules.ValidateCriteria(With(RuleGroup.Empty, new RuleStep(RuleAction.RunScript, Value: "syntax error")), new Scripts()));
        Assert.Equal(RuleProblem.TextMissing, MailRules.ValidateCriteria(With(RuleGroup.Empty, new RuleStep(RuleAction.RunScript, Value: " ")), new Scripts()));
    }

    [Fact]
    public void Only_simple_rules_are_searched_for_on_the_server()
    {
        Assert.NotNull(Rule("A", "billing@", RuleAction.Archive).ToSearch());
        Assert.Null(Rule("A", "billing@", RuleAction.Snooze).ToSearch());
        Assert.Null(With(RuleGroup.Of(RuleMatch.Any, new RuleCondition(RuleField.From, RuleOperator.Contains, "a"), new RuleCondition(RuleField.Subject, RuleOperator.Contains, "b")), new RuleStep(RuleAction.Archive)).ToSearch());
        Assert.Null(With(RuleGroup.Of(RuleMatch.All, new RuleCondition(RuleField.Body, RuleOperator.Contains, "a")), new RuleStep(RuleAction.Archive)).ToSearch());
        var both = With(RuleGroup.Of(RuleMatch.All, new RuleCondition(RuleField.From, RuleOperator.Contains, "bank"), new RuleCondition(RuleField.Subject, RuleOperator.Contains, "statement")), new RuleStep(RuleAction.Archive)).ToSearch();
        Assert.Equal(("bank", "statement"), (both!.From, both.Subject));
    }
}
