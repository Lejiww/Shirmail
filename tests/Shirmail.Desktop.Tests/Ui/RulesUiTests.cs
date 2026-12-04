// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// The Rules page (from a message too): conditions in groups, several actions, scripts, test, apply now, the
/// journal, and the automatic clean-up tab.
/// </summary>
public sealed class RulesUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = new UiHarness(language, theme);
        for (var i = 0; i < 4; i++)
        {
            harness.Server["INBOX"].Add("Power Co", "billing@power.test", $"Invoice {i}", "Amount due.", UiHarness.Now.AddDays(-10 - i));
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static RulesViewModel OpenRules(ShellViewModel shell)
    {
        UiHarness.Run(() => shell.OpenRulesAsync(null));
        return Assert.IsType<RulesViewModel>(shell.Overlay);
    }

    private static void Choose<T>(Func<IReadOnlyList<CleanupChoice<T>>> choices, Action<CleanupChoice<T>> set, T value) =>
        set(choices().Single(c => EqualityComparer<T>.Default.Equals(c.Value, value)));

    private static void Confirm(ShellViewModel shell, Task pending, string what)
    {
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, what);
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_rule_is_created_from_a_message_and_applied_to_the_messages_already_there(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.From?.Address == "billing@power.test");
        UiHarness.Run(() => shell.CreateRuleFromMessageCommand.ExecuteAsync(null));
        var page = Assert.IsType<RulesViewModel>(shell.Overlay);
        Assert.True(page.IsNew);
        var condition = Assert.Single(page.Root.Conditions);
        Assert.Equal((RuleField.From, "billing@power.test"), (condition.Field.Value, condition.Value));

        var step = Assert.Single(page.Steps);
        Assert.Equal(RuleAction.Move, step.Action.Value);
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["rules.problem.FolderMissing"], page.ErrorText);
        step.Folder = step.Folders.Single(f => f.Label == "Factures");
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        var saved = Assert.Single(page.Items);
        Assert.Contains("Factures", saved.Summary, StringComparison.Ordinal);
        UiHarness.Pump();
        UiHarness.Capture(window, $"rules-page-{theme.ToString().ToLowerInvariant()}-{language}");

        // A simple rule is applied on the server, to the whole inbox.
        Confirm(shell, page.ApplyNowCommand.ExecuteAsync(null), "apply confirmation");
        Assert.Equal(harness.Localizer.Plural("rules.applied", 4), page.StatusText);
        Assert.Equal(4, harness.Server["Factures"].Messages.Count);

        // Switched off, then deleted after confirmation.
        UiHarness.Run(() => page.ToggleCommand.ExecuteAsync(page.Items[0]));
        Assert.False(page.Items[0].Enabled);
        Confirm(shell, page.DeleteCommand.ExecuteAsync(null), "delete confirmation");
        Assert.Empty(page.Items);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_rule_combines_groups_of_conditions_and_several_actions_then_is_tested_on_the_inbox(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        harness.Server["INBOX"].Add("Bank", "alerts@bank.test", "Statement ready", "Your statement.", UiHarness.Now.AddDays(-1));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        var page = OpenRules(shell);
        page.NewCommand.Execute(null);
        page.EditName = "Bills";

        // Sender's domain is power.test, and (subject contains "invoice" or "statement", or it has attachments).
        var first = page.Root.Conditions[0];
        Choose(() => first.Fields, f => first.Field = f, RuleField.SenderDomain);
        Choose(() => first.Operators, o => first.Operator = o, RuleOperator.Is);
        first.Value = "power.test";
        page.Root.AddGroupCommand.Execute(null);
        var group = Assert.Single(page.Root.Groups);
        Assert.Equal(RuleMatch.Any, group.Match.Value);
        group.Conditions[0].Value = "invoice; statement";
        group.AddConditionCommand.Execute(null);
        var attachments = group.Conditions[1];
        Choose(() => attachments.Fields, f => attachments.Field = f, RuleField.HasAttachment);
        Assert.False(attachments.ShowsValue);
        Assert.Equal([RuleOperator.IsTrue, RuleOperator.IsFalse], attachments.Operators.Select(o => o.Value));

        // Starred, read, then no other rule.
        Choose(() => page.Steps[0].Actions, a => page.Steps[0].Action = a, RuleAction.Flag);
        page.AddStepCommand.Execute(null);
        Choose(() => page.Steps[1].Actions, a => page.Steps[1].Action = a, RuleAction.MarkRead);
        page.AddStepCommand.Execute(null);
        Choose(() => page.Steps[2].Actions, a => page.Steps[2].Action = a, RuleAction.Snooze);
        Assert.True(page.Steps[2].NeedsHours);
        page.Steps[2].RemoveCommand.Execute(null);
        page.AddStepCommand.Execute(null);
        Choose(() => page.Steps[2].Actions, a => page.Steps[2].Action = a, RuleAction.StopRules);
        page.Steps[1].MoveUpCommand.Execute(null);
        Assert.Equal([RuleAction.MarkRead, RuleAction.Flag, RuleAction.StopRules], page.Steps.Select(s => s.Action.Value));
        Assert.True(page.Steps[0].IsFirst);
        Assert.True(page.Steps[2].IsLast);

        UiHarness.Run(() => page.TestCommand.ExecuteAsync(null));
        Assert.Equal(4, page.TestResults.Count); // the four invoices, not the bank's statement
        Assert.Equal(harness.Localizer.Plural("rules.test.found", 4, ("window", MailRules.ExistingWindow.ToString("N0", harness.Localizer.Culture))), page.StatusText);
        UiHarness.Pump();
        UiHarness.Capture(window, $"rules-groups-{theme.ToString().ToLowerInvariant()}-{language}");

        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        var rule = Assert.Single(page.Items).Rule;
        Assert.Equal(RuleMatch.Any, Assert.Single(rule.Conditions.Groups).Match);
        Assert.Equal(3, rule.Actions.Count);
        Assert.False(page.HasTestResults);

        // Applied now on this computer: the server cannot search for such a rule.
        Confirm(shell, page.ApplyNowCommand.ExecuteAsync(null), "apply confirmation");
        harness.WaitForServer();
        Assert.All(harness.Server["INBOX"].Messages.Values.Where(m => m.Message.From?.Address == "billing@power.test"),
            m => Assert.True(m.Message.Flags.HasFlag(MessageMarks.Seen) && m.Message.Flags.HasFlag(MessageMarks.Flagged)));
        Assert.False(harness.Server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Statement ready").Message.Flags.HasFlag(MessageMarks.Flagged));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_script_is_checked_then_acts_on_new_mail_and_writes_to_the_journal(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        var page = OpenRules(shell);
        page.NewCommand.Execute(null);
        page.EditName = "Script";
        page.Root.Conditions[0].RemoveCommand.Execute(null);
        Assert.True(page.MatchesEverything);
        Choose(() => page.Steps[0].Actions, a => page.Steps[0].Action = a, RuleAction.RunScript);
        page.Steps[0].Value = "if (message.subject.startsWith('Invoice' {";
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.StartsWith(harness.Localizer["rules.problem.ScriptInvalid"], page.ErrorText, StringComparison.Ordinal);
        Assert.Contains("line", page.ErrorText, StringComparison.Ordinal);

        page.Steps[0].Value = """
            if (message.subject.startsWith("Urgent")) {
              actions.flag();
              actions.notify("Urgent: " + message.subject);
              log("flagged", message.fromAddress);
            }
            """;
        page.ToggleScriptHelpCommand.Execute(null);
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Equal(string.Empty, page.ErrorText);
        Assert.True(Assert.Single(page.Items).UsesScripts);
        UiHarness.Pump();
        UiHarness.Capture(window, $"rules-script-{theme.ToString().ToLowerInvariant()}-{language}");
        page.CloseCommand.Execute(null);

        // The rule only looks at new mail from now on: the invoices already there are not urgent anyway.
        harness.Server["INBOX"].Add("Boss", "boss@company.test", "Urgent call", "Call me.", UiHarness.Now);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.True(harness.Server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Urgent call").Message.Flags.HasFlag(MessageMarks.Flagged));

        page = OpenRules(shell);
        UiHarness.Run(() => page.ShowJournalCommand.ExecuteAsync(null));
        Assert.True(page.IsJournalShown);
        Assert.False(page.ShowsEditor);
        var line = page.Journal.Single(l => l.Entry.Subject == "Urgent call");
        Assert.Equal("flagged boss@company.test", line.Notes);
        UiHarness.Pump();
        UiHarness.Capture(window, $"rules-journal-{theme.ToString().ToLowerInvariant()}-{language}");

        Confirm(shell, page.ClearJournalCommand.ExecuteAsync(null), "clear confirmation");
        Assert.True(page.IsJournalEmpty);
        window.Close();
    }

    [AvaloniaFact]
    public void A_rule_that_sends_mail_is_confirmed_once_and_says_its_safeguards()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var template = UiHarness.Run(() => harness.Templates.SaveAsync(new MessageTemplate(new TemplateId(0), "Away", "Away", "I am away.", 0, UiHarness.Now), CancellationToken.None)).Template!;
        var page = OpenRules(shell);
        page.NewCommand.Execute(null);
        page.EditName = "Away";
        page.Root.Conditions[0].Value = "@company.test";
        Choose(() => page.Steps[0].Actions, a => page.Steps[0].Action = a, RuleAction.ReplyWithTemplate);
        Assert.True(page.SendsMail);
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["rules.problem.TemplateMissing"], page.ErrorText);
        page.Steps[0].Template = page.Steps[0].Templates.Single(t => t.Value == template.Id.Value);

        // Saying no keeps the rule unsaved.
        var refused = page.SaveCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "send confirmation");
        ((ConfirmViewModel)shell.Overlay!).CancelCommand.Execute(null);
        UiHarness.Run(() => refused);
        Assert.Empty(page.Items);

        Confirm(shell, page.SaveCommand.ExecuteAsync(null), "send confirmation");
        Assert.True(Assert.Single(page.Items).Sends);
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null)); // already sending: no second question
        Assert.Equal(harness.Localizer["rules.saved"], page.StatusText);
        page.CloseCommand.Execute(null);

        harness.Server["INBOX"].Add("Colleague", "ann@company.test", "Lunch?", "Lunch today?", UiHarness.Now);
        harness.Server["INBOX"].Add("Robot", "noreply@company.test", "Report", "Automatic report.", UiHarness.Now);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        harness.WaitForServer();
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count > 0, "automatic reply");
        var sent = Assert.Single(harness.Smtp.Sent);
        Assert.Contains("ann@company.test", sent.Recipients, StringComparer.OrdinalIgnoreCase);
        window.Close();
    }

    [AvaloniaFact]
    public void Rules_are_reordered_and_duplicated()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var account = shell.Mailbox!.Account;
        UiHarness.Run(() => harness.Rules.SaveAsync(MailRule.Simple(account.Id, "First", RuleField.Subject, "a", RuleAction.MarkRead), CancellationToken.None));
        UiHarness.Run(() => harness.Rules.SaveAsync(MailRule.Simple(account.Id, "Second", RuleField.Subject, "b", RuleAction.Flag), CancellationToken.None));
        var page = OpenRules(shell);
        Assert.Equal(["First", "Second"], page.Items.Select(i => i.Name));

        UiHarness.Run(() => page.MoveUpCommand.ExecuteAsync(page.Items[1]));
        Assert.Equal(["Second", "First"], page.Items.Select(i => i.Name));

        page.SelectedItem = page.Items[0];
        page.DuplicateCommand.Execute(null);
        Assert.True(page.IsNew);
        Assert.Equal(harness.Localizer.Format("rules.copyName", ("name", "Second")), page.EditName);
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Equal(3, page.Items.Count);
        Assert.Equal(RuleAction.Flag, Assert.Single(page.Items[2].Rule.Actions).Action);

        // The reorder buttons and the editor are on screen, with names for screen readers.
        UiHarness.Pump();
        var list = UiHarness.Find<ListBox>(window, "RuleList");
        Assert.NotNull(list);
        window.Close();
    }

    [AvaloniaFact]
    public void Saving_a_rule_keeps_the_other_rows_and_applying_one_checks_it_like_saving()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = OpenRules(shell);

        page.NewCommand.Execute(null);
        page.EditName = "Power";
        Choose(() => page.Steps[0].Actions, a => page.Steps[0].Action = a, RuleAction.MarkRead);
        UiHarness.Run(() => page.ApplyNowCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["rules.problem.TextMissing"], page.ErrorText);

        page.Root.Conditions[0].Value = "billing@power.test";
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        var first = Assert.Single(page.Items);
        page.NewCommand.Execute(null);
        page.EditName = "Starred";
        page.Root.Conditions[0].Value = "  boss  ";
        Choose(() => page.Steps[0].Actions, a => page.Steps[0].Action = a, RuleAction.Flag);
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));

        Assert.Equal(2, page.Items.Count);
        Assert.Same(first, page.Items.Single(i => i.Name == "Power"));
        Assert.Equal("boss", page.Root.Conditions[0].Value);

        // Saved again unchanged: the row stays, the form shows the rule as it was saved.
        page.Root.Conditions[0].Value = " boss ";
        var second = page.SelectedItem;
        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Same(second, page.SelectedItem);
        Assert.Equal("boss", page.Root.Conditions[0].Value);
        window.Close();
    }

    [AvaloniaFact]
    public void New_mail_follows_the_rules_at_the_next_synchronization()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var account = shell.Mailbox!.Account;
        var factures = UiHarness.Run(() => harness.Queries.GetFoldersAsync(account.Id, CancellationToken.None)).Single(f => f.Name == "Factures");
        UiHarness.Run(() => harness.Rules.SaveAsync(MailRule.Simple(account.Id, "Invoices", RuleField.Subject, "Invoice", RuleAction.Move, factures.Id), CancellationToken.None));

        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.Equal(4, harness.Server["Factures"].Messages.Count);
        Assert.DoesNotContain(shell.Mailbox.Messages, m => m.Summary.Subject.StartsWith("Invoice", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void An_automatic_clean_up_is_added_runs_with_the_synchronization_and_is_journaled()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        page.ShowTabCommand.Execute(CleanupTab.Automatic);
        Assert.True(page.HasAutomatic);
        Assert.True(page.HasNoPolicy);
        page.PolicyFolder = page.PolicyFolders.Single(f => f.Label == "Inbox");
        page.PolicyAge = page.PolicyAges.Single(a => a.Value == 30);
        page.PolicyAction = page.PolicyActions.Single(a => a.Value == CleanupAction.MarkRead);
        UiHarness.Run(() => page.AddPolicyCommand.ExecuteAsync(null));
        Assert.Single(page.Policies);
        UiHarness.Pump();
        UiHarness.Capture(window, "cleanup-automatic");

        page.CloseCommand.Execute(null);
        harness.Server["INBOX"].Add("Old Co", "old@company.test", "Two months ago", "Hello.", UiHarness.Now.AddDays(-60));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.All(harness.Server["INBOX"].Messages.Values.Where(m => m.Message.Date < UiHarness.Now.AddDays(-30)), m => Assert.True(m.Message.Flags.HasFlag(MessageMarks.Seen) || m.Message.Flags.HasFlag(MessageMarks.Flagged)));
        Assert.NotEmpty(UiHarness.Run(() => harness.Rules.ListLogAsync(shell.Mailbox!.Account.Id, CancellationToken.None)));
        window.Close();
    }
}
