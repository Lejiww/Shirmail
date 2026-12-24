// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Scripting;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Rules on new inbox mail, a rule applied to the messages already there, the daily automatic clean-up and its journal.</summary>
public sealed class MailRulesTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private OperationProcessor _processor = null!;
    private SynchronizeAccount _sync = null!;
    private MailRules _rules = null!;
    private MailboxCleanup _cleanup = null!;
    private MailAccess _access = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server.AddFolder("Invoices", SpecialFolder.None);
        _server.AddFolder("Trash", SpecialFolder.Trash);
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var access = _access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        _processor = new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _sync = new SynchronizeAccount(access, _db.Mail, _processor, NullLogger<SynchronizeAccount>.Instance);
        _cleanup = new MailboxCleanup(access, _db.Mail, TimeProvider.System, NullLogger<MailboxCleanup>.Instance);
        _rules = new MailRules(new SqliteMailRuleStore(_db.Database), _db.Mail, new MessageActions(_db.Mail, _db.Operations, _processor), _cleanup, TimeProvider.System, NullLogger<MailRules>.Instance);
        _server["INBOX"].Add("Invoice 1", DateTimeOffset.UtcNow.AddDays(-2), from: "billing@power.test");
        _server["INBOX"].Add("Newsletter", DateTimeOffset.UtcNow.AddDays(-90), from: "news@letters.test");
        _server["INBOX"].Add("Old news", DateTimeOffset.UtcNow.AddDays(-120), from: "news@letters.test", flags: MessageMarks.Flagged);
        await _sync.ExecuteAsync(_account.Id, null, Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private async Task<MailFolder> FolderAsync(string name) => (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == name);

    [Fact]
    public async Task Rules_are_checked_then_move_new_inbox_mail_to_its_folder()
    {
        var invoices = await FolderAsync("Invoices");
        var draft = MailRule.Simple(_account.Id, "Invoices", RuleField.From, "billing@", RuleAction.Move, null, true);
        Assert.Equal(RuleProblem.FolderMissing, (await _rules.SaveAsync(draft, Ct)).Problem);
        var moving = draft with { Actions = [new RuleStep(RuleAction.Move, invoices.Id)] };
        Assert.Equal(RuleProblem.TextMissing, (await _rules.SaveAsync(moving with { Conditions = RuleGroup.Of(RuleMatch.All, new RuleCondition(RuleField.From, RuleOperator.Contains, " ")) }, Ct)).Problem);
        var (problem, rule) = await _rules.SaveAsync(moving, Ct);
        Assert.Equal(RuleProblem.None, problem);

        Assert.Equal(1, (await _rules.ApplyRulesAsync(_account.Id, Ct)).Handled);
        await _processor.WhenIdleAsync(_account.Id);
        Assert.Contains(_server["Invoices"].Messages.Values, m => m.Message.Subject == "Invoice 1");
        Assert.Equal(0, (await _rules.ApplyRulesAsync(_account.Id, Ct)).Handled); // done already

        await _rules.SaveAsync(rule! with { Enabled = false }, Ct);
        _server["INBOX"].Add("Invoice 2", DateTimeOffset.UtcNow, from: "billing@power.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(0, (await _rules.ApplyRulesAsync(_account.Id, Ct)).Handled); // disabled
    }

    [Fact]
    public async Task Rules_act_on_new_mail_only_and_leave_alone_what_the_user_changed_back()
    {
        await _rules.SaveAsync(MailRule.Simple(_account.Id, "Read news", RuleField.From, "news@letters.test", RuleAction.MarkRead, null, true), Ct);
        Assert.Equal(2, (await _rules.ApplyRulesAsync(_account.Id, Ct)).Handled);
        await _processor.WhenIdleAsync(_account.Id);

        // The user wants one of them unread again: the next pass leaves it so.
        var inbox = await FolderAsync("INBOX");
        var newsletter = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 10, false, Ct)).Single(m => m.Subject == "Newsletter");
        await new MessageActions(_db.Mail, _db.Operations, _processor).MarkReadAsync(_account.Id, [newsletter.Key], read: false, Ct);
        await _processor.WhenIdleAsync(_account.Id);
        Assert.Equal(0, (await _rules.ApplyRulesAsync(_account.Id, Ct)).Handled);
        Assert.True((await _db.Mail.GetMessageAsync(newsletter.Key, Ct))!.IsUnread);

        // New mail still follows the rule.
        _server["INBOX"].Add("Fresh news", DateTimeOffset.UtcNow, from: "news@letters.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(1, (await _rules.ApplyRulesAsync(_account.Id, Ct)).Handled);

        // A mailbox rebuilt on the server is not new mail.
        await _processor.WhenIdleAsync(_account.Id);
        foreach (var uid in _server["INBOX"].Messages.Keys.ToList())
        {
            _server["INBOX"].SetFlags(uid, MessageMarks.None);
        }

        _server["INBOX"].Reset(newValidity: 4242);
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(0, (await _rules.ApplyRulesAsync(_account.Id, Ct)).Handled);
    }

    [Fact]
    public async Task A_rule_applies_to_the_messages_already_there_on_the_server()
    {
        var (_, rule) = await _rules.SaveAsync(MailRule.Simple(_account.Id, "Read news", RuleField.From, "news@letters.test", RuleAction.MarkRead, null, true), Ct);
        var target = await _rules.ExistingTargetAsync(rule!, Ct);
        var result = await _cleanup.ApplyAsync(target!, rule!.ToCleanup()!.Value, null, Ct);
        Assert.Equal(2, result.Done); // starred too: the rule names its senders
        Assert.All(_server["INBOX"].Messages.Values.Where(m => m.Message.From?.Address == "news@letters.test"), m => Assert.True(m.Message.Flags.HasFlag(MessageMarks.Seen)));
    }

    [Fact]
    public async Task The_automatic_clean_up_runs_once_a_day_spares_starred_and_keeps_a_journal()
    {
        var inbox = await FolderAsync("INBOX");
        await _rules.SavePolicyAsync(new CleanupPolicy(0, _account.Id, inbox.Id, 30, CleanupAction.Trash, true, null), Ct);

        Assert.Equal(1, await _rules.RunPoliciesAsync(_account.Id, Ct));
        Assert.Equal(["Newsletter"], _server["Trash"].Messages.Values.Select(m => m.Message.Subject));
        Assert.Contains(_server["INBOX"].Messages.Values, m => m.Message.Subject == "Old news");
        Assert.Equal(0, await _rules.RunPoliciesAsync(_account.Id, Ct)); // not again today
        var log = Assert.Single(await _rules.ListLogAsync(_account.Id, Ct));
        Assert.Equal((CleanupAction.Trash, 1, inbox.Id), (log.Action, log.Count, log.Folder));
        Assert.NotNull(Assert.Single(await _rules.ListPoliciesAsync(_account.Id, Ct)).LastRun);
    }

    /// <summary>Rules with everything: the text of the messages downloaded, scripts, the account's address.</summary>
    private MailRules FullRules() => new(
        new SqliteMailRuleStore(_db.Database), _db.Mail, new MessageActions(_db.Mail, _db.Operations, _processor), _cleanup, TimeProvider.System,
        NullLogger<MailRules>.Instance, new MailQueries(_db.Mail, _access), scripts: new JintRuleScriptEngine(), accounts: _db.Accounts);

    private static RuleCondition C(RuleField field, RuleOperator op, string value = "") => new(field, op, value);

    private async Task<MailRule> SaveAsync(MailRules rules, string name, RuleGroup conditions, params RuleStep[] actions)
    {
        var (problem, rule) = await rules.SaveAsync(new MailRule(0, _account.Id, name, conditions, actions, true, 0), Ct);
        Assert.Equal(RuleProblem.None, problem);
        return rule!;
    }

    [Fact]
    public async Task Every_matching_rule_adds_its_actions_until_one_says_stop()
    {
        var rules = FullRules();
        var invoices = await FolderAsync("Invoices");
        _server["INBOX"].Add("Invoice 2", DateTimeOffset.UtcNow, body: "Amount due: 42 EUR", from: "billing@power.test");
        _server["INBOX"].Add("Invoice 3", DateTimeOffset.UtcNow, body: "Nothing due", from: "billing@power.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);

        // From the power company and (the body has an amount or the subject says "urgent"): starred, moved, stop.
        await SaveAsync(rules, "Bills", new RuleGroup(RuleMatch.All, [C(RuleField.SenderDomain, RuleOperator.Is, "power.test")], [RuleGroup.Of(RuleMatch.Any, C(RuleField.Body, RuleOperator.Matches, @"\d+ EUR"), C(RuleField.Subject, RuleOperator.Contains, "urgent"))]),
            new RuleStep(RuleAction.Flag), new RuleStep(RuleAction.Move, invoices.Id), new RuleStep(RuleAction.StopRules));
        // Everything from the power company is read: the stop above keeps the bill unread.
        await SaveAsync(rules, "Read", RuleGroup.Of(RuleMatch.All, C(RuleField.From, RuleOperator.Contains, "@power.test")), new RuleStep(RuleAction.MarkRead));

        var pass = await rules.ApplyRulesAsync(_account.Id, Ct);
        await _processor.WhenIdleAsync(_account.Id);

        Assert.Equal(3, pass.Handled); // invoices 1 and 3 read, invoice 2 starred and moved
        var bill = Assert.Single(_server["Invoices"].Messages.Values).Message;
        Assert.Equal("Invoice 2", bill.Subject);
        Assert.True(bill.Flags.HasFlag(MessageMarks.Flagged));
        Assert.False(bill.Flags.HasFlag(MessageMarks.Seen));
        Assert.True(_server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Invoice 3").Message.Flags.HasFlag(MessageMarks.Seen));

        var journal = await rules.ListJournalAsync(_account.Id, Ct);
        Assert.Equal(3, journal.Count);
        var line = journal.Single(l => l.Subject == "Invoice 2");
        Assert.Equal(("Bills", RuleLogKind.Applied), (line.RuleName, line.Kind));
        Assert.Equal([RuleAction.Flag, RuleAction.Move], line.Done);
    }

    [Fact]
    public async Task A_script_decides_and_acts_and_its_log_goes_to_the_journal()
    {
        var rules = FullRules();
        _server["INBOX"].Add("Order 77 shipped", DateTimeOffset.UtcNow, body: "Total: 120 EUR", from: "shop@store.test");
        _server["INBOX"].Add("Order 78 shipped", DateTimeOffset.UtcNow, body: "Total: 8 EUR", from: "shop@store.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);

        await SaveAsync(rules, "Big orders", RuleGroup.Of(RuleMatch.All, C(RuleField.From, RuleOperator.Contains, "shop@")), new RuleStep(RuleAction.RunScript, Value: """
            const total = Number((message.body.match(/Total: (\d+)/) || [])[1]);
            log(message.subject, total, message.account);
            if (total > 100) { actions.move("invoices"); actions.flag(); actions.notify("Big order: " + message.subject); }
            else actions.markRead();
            """));

        var pass = await rules.ApplyRulesAsync(_account.Id, Ct);
        await _processor.WhenIdleAsync(_account.Id);

        Assert.Equal(2, pass.Handled);
        Assert.Equal("Order 77 shipped", Assert.Single(_server["Invoices"].Messages.Values).Message.Subject);
        Assert.True(_server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Order 78 shipped").Message.Flags.HasFlag(MessageMarks.Seen));
        Assert.Equal("Big order: Order 77 shipped", Assert.Single(pass.Notices).Text);
        var line = (await rules.ListJournalAsync(_account.Id, Ct)).Single(l => l.Subject == "Order 77 shipped");
        Assert.Equal([$"Order 77 shipped 120 {_account.EmailAddress}"], line.Notes);
    }

    [Fact]
    public async Task A_failing_script_does_nothing_and_says_why()
    {
        var rules = FullRules();
        _server["INBOX"].Add("Loop", DateTimeOffset.UtcNow, from: "a@b.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        await SaveAsync(rules, "Broken", RuleGroup.Of(RuleMatch.All, new RuleCondition(RuleField.Script, RuleOperator.IsTrue, "return message.nothing.at.all;")), new RuleStep(RuleAction.Trash));

        var pass = await rules.ApplyRulesAsync(_account.Id, Ct);
        await _processor.WhenIdleAsync(_account.Id);

        Assert.Equal(0, pass.Handled);
        Assert.Empty(_server["Trash"].Messages);
        var journal = await rules.ListJournalAsync(_account.Id, Ct);
        Assert.Equal(4, journal.Count); // the three messages already there and the new one
        Assert.All(journal, line => Assert.Equal(RuleLogKind.ScriptFailed, line.Kind));
        Assert.Contains(journal.Single(l => l.Subject == "Loop").Notes, n => n.StartsWith("Error:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_message_a_rule_moved_says_where_it_went_and_why_it_is_there()
    {
        var rules = FullRules();
        var invoices = await FolderAsync("Invoices");
        _server["INBOX"].Add("Invoice 9", DateTimeOffset.UtcNow, from: "billing@power.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        await SaveAsync(rules, "Bills", RuleGroup.Of(RuleMatch.All, C(RuleField.Subject, RuleOperator.Contains, "Invoice 9")),
            new RuleStep(RuleAction.Notify, Value: "Bill: {subject}"), new RuleStep(RuleAction.Move, invoices.Id));
        await SaveAsync(rules, "Quiet", RuleGroup.Of(RuleMatch.All, C(RuleField.Subject, RuleOperator.Contains, "Invoice 9")), new RuleStep(RuleAction.MarkRead));

        var pass = await rules.ApplyRulesAsync(_account.Id, Ct);

        // Where it went, by which rule (the one that asked for the move, not the others that matched).
        var placement = Assert.Single(pass.Placements);
        Assert.Equal(invoices.Id, placement.Folder);
        Assert.Equal("Bills", placement.Rule);
        Assert.Equal("Invoice 9", placement.Message.Subject);
        Assert.False(placement.Silenced);
        Assert.Equal(invoices.Id, Assert.Single(pass.Notices).MovedTo?.Folder);

        // In its new folder (another key), the message says which rule put it there; elsewhere, nothing.
        await _processor.WhenIdleAsync(_account.Id);
        await _sync.SyncFolderNowAsync(_account.Id, invoices.Id, null, Ct);
        var moved = (await _db.Mail.GetMessagesAsync(invoices.Id, 0, 10, false, Ct)).Single(m => m.Subject == "Invoice 9");
        Assert.NotEqual(placement.Message.Key, moved.Key);
        var why = await rules.PlacementOfAsync(_account.Id, moved, Ct);
        Assert.Equal("Bills", why?.Rule);
        Assert.Null(await rules.PlacementOfAsync(_account.Id, moved with { FolderId = placement.Message.FolderId }, Ct));
    }

    [Fact]
    public async Task Silenced_and_trashed_mail_is_not_announced()
    {
        var rules = FullRules();
        _server["INBOX"].Add("Promo", DateTimeOffset.UtcNow, from: "deals@shop.test");
        _server["INBOX"].Add("Spam", DateTimeOffset.UtcNow, from: "win@lottery.test");
        _server["INBOX"].Add("Lunch", DateTimeOffset.UtcNow, from: "pierre@example.org");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        await SaveAsync(rules, "Quiet", RuleGroup.Of(RuleMatch.All, C(RuleField.From, RuleOperator.Contains, "deals@")), new RuleStep(RuleAction.Silence));
        await SaveAsync(rules, "Bin", RuleGroup.Of(RuleMatch.All, C(RuleField.From, RuleOperator.EndsWith, "lottery.test")), new RuleStep(RuleAction.Trash));

        var pass = await rules.ApplyRulesAsync(_account.Id, Ct);

        Assert.All(pass.Placements, p => Assert.True(p.Silenced));
        Assert.Equal("Lunch", Assert.Single((await _db.Mail.GetArrivalsAsync(_account.Id, 10, Ct)).Newest).Subject);
    }

    [Fact]
    public async Task Mail_read_while_a_pass_ends_waits_for_its_own_sorting_before_it_is_told()
    {
        var rules = FullRules();
        await SaveAsync(rules, "Quiet", RuleGroup.Of(RuleMatch.All, C(RuleField.From, RuleOperator.Contains, "deals@")), new RuleStep(RuleAction.Silence));
        var sorting = new SynchronizeAndSort(_sync, rules: rules);
        _server["INBOX"].Add("Lunch", DateTimeOffset.UtcNow, from: "pierre@example.org");
        var pass = await sorting.ExecuteAsync(_account.Id, Ct);

        // Read by the list just after the rules of that pass.
        _server["INBOX"].Add("Promo", DateTimeOffset.UtcNow, from: "deals@shop.test");
        await _sync.SyncFolderNowAsync(_account.Id, (await FolderAsync("INBOX")).Id, null, Ct);

        Assert.Equal("Lunch", Assert.Single((await _db.Mail.GetArrivalsAsync(_account.Id, 10, Ct, pass.Arrivals)).Newest).Subject);
        await sorting.ExecuteAsync(_account.Id, Ct);
        Assert.Equal("Lunch", Assert.Single((await _db.Mail.GetArrivalsAsync(_account.Id, 10, Ct)).Newest).Subject);
    }

    [Fact]
    public async Task A_rule_is_tried_on_the_inbox_then_applied_to_what_it_found()
    {
        var rules = FullRules();
        var rule = new MailRule(0, _account.Id, "Old news", RuleGroup.Of(RuleMatch.All, C(RuleField.From, RuleOperator.Is, "news@letters.test"), C(RuleField.AgeDays, RuleOperator.GreaterThan, "100")), [new RuleStep(RuleAction.Trash), new RuleStep(RuleAction.MarkRead)], true, 0);

        var preview = await rules.PreviewAsync(rule, Ct);
        Assert.Equal("Old news", Assert.Single(preview).Message.Subject);
        Assert.Empty(await rules.ListJournalAsync(_account.Id, Ct)); // nothing done by trying

        Assert.Equal(1, await rules.ApplyToExistingAsync(rule, preview, Ct));
        await _processor.WhenIdleAsync(_account.Id);
        Assert.DoesNotContain(_server["INBOX"].Messages.Values, m => m.Message.Subject == "Old news");
        Assert.Contains(_server["INBOX"].Messages.Values, m => m.Message.Subject == "Newsletter");
    }
}
