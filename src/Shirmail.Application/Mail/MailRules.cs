// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Compose;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>
/// "Always do this": when a new message of the inbox matches the conditions (any combination of them, see
/// <see cref="RuleGroup"/>), do the actions, in their order. Kept on this computer, for one account (its folders),
/// applied after each synchronization, in the user's order.
/// </summary>
public sealed record MailRule(long Id, AccountId AccountId, string Name, RuleGroup Conditions, IReadOnlyList<RuleStep> Actions, bool Enabled, int Position)
{
    public bool IsNew => Id == 0;

    /// <summary>One condition, one action: what the first rules could say ("from contains billing@ → move to Invoices").</summary>
    public static MailRule Simple(AccountId accountId, string name, RuleField field, string text, RuleAction action, FolderId? folder = null, bool enabled = true) =>
        new(0, accountId, name, RuleGroup.Of(RuleMatch.All, new RuleCondition(field, RuleOperator.Contains, text)), [new RuleStep(action, folder)], enabled, 0);

    /// <summary>The rule sends mail (forward, answer with a template).</summary>
    public bool Sends => Actions.Any(a => a.Sends);

    /// <summary>The rule runs scripts (in a condition or an action).</summary>
    public bool UsesScripts => Actions.Any(a => a.Action == RuleAction.RunScript) || Conditions.AllConditions.Any(c => c.Field == RuleField.Script);

    /// <summary>The same rule (its lists compared item by item).</summary>
    public bool Same(MailRule? other) =>
        other is not null && Id == other.Id && AccountId == other.AccountId && Name == other.Name && Enabled == other.Enabled && Position == other.Position
        && Conditions.Equivalent(other.Conditions) && Actions.SequenceEqual(other.Actions);

    /// <summary>
    /// The rule as server search criteria, when the server can find its messages by itself: conditions "contains"
    /// on the sender, the subject or a recipient (one each, all of them required) and one action of the clean-up.
    /// Null otherwise: it is then applied to the messages of the inbox on this computer.
    /// </summary>
    public MailSearch? ToSearch()
    {
        if (Conditions.Match != RuleMatch.All || Conditions.Groups.Count > 0 || Conditions.Conditions.Count == 0 || Actions.Count != 1 || ToCleanup() is null
            || Conditions.Conditions.Any(c => c.Operator != RuleOperator.Contains || c.Field is not (RuleField.From or RuleField.Subject or RuleField.To)
                || RuleEvaluator.Values(c.Value).Count != 1)
            || Conditions.Conditions.GroupBy(c => c.Field).Any(g => g.Count() > 1))
        {
            return null;
        }

        string? Text(RuleField field) => Conditions.Conditions.FirstOrDefault(c => c.Field == field)?.Value.Trim();
        return new MailSearch { From = Text(RuleField.From), Subject = Text(RuleField.Subject), To = Text(RuleField.To), ExcludeFlagged = false };
    }

    /// <summary>The single action of the rule as a clean-up action, or null when it has another one.</summary>
    public CleanupAction? ToCleanup() => Actions.Count != 1 ? null : Actions[0].Action switch
    {
        RuleAction.Move => CleanupAction.Move,
        RuleAction.Archive => CleanupAction.Archive,
        RuleAction.Trash => CleanupAction.Trash,
        RuleAction.Spam => CleanupAction.Spam,
        RuleAction.MarkRead => CleanupAction.MarkRead,
        RuleAction.Flag => CleanupAction.Flag,
        _ => null,
    };
}

/// <summary>
/// Automatic clean-up of a folder (chosen by the user, off by default): messages older than a number of days are
/// moved to the Trash or Archive, or marked read, at most once a day. Starred messages are always spared.
/// </summary>
public sealed record CleanupPolicy(long Id, AccountId AccountId, FolderId Folder, int OlderThanDays, CleanupAction Action, bool Enabled, DateTimeOffset? LastRun)
{
    public bool IsNew => Id == 0;
}

/// <summary>The newest message (UID, under a UIDVALIDITY) of a folder the rules already looked at.</summary>
public sealed record RuleMark(uint UidValidity, uint LastUid);

/// <summary>A line of the automatic clean-up's journal: what was done, when.</summary>
public sealed record CleanupLogEntry(DateTimeOffset At, AccountId AccountId, FolderId Folder, CleanupAction Action, int Count);

/// <summary>How a rule's work on a message went, for its journal.</summary>
public enum RuleLogKind
{
    /// <summary>The actions were done (or queued for the server).</summary>
    Applied,

    /// <summary>A script failed: its condition was taken as false, or its actions as none.</summary>
    ScriptFailed,

    /// <summary>A message the rule wanted to send was not sent on purpose (safeguards).</summary>
    SendSkipped,

    /// <summary>An action could not be done (a folder gone, a server refusal...).</summary>
    Failed,
}

/// <summary>
/// A line of the rules' journal: when, which rule, which message (its subject and sender, kept on this computer
/// like the message itself), what was done, and what its scripts logged or why they failed.
/// </summary>
public sealed record RuleLogEntry(DateTimeOffset At, AccountId AccountId, string RuleName, string Subject, string Sender, RuleLogKind Kind, IReadOnlyList<RuleAction> Done, IReadOnlyList<string> Notes);

/// <summary>
/// A notification asked for by a rule: its text, already filled with the message's subject and sender, and where
/// the message went when a rule also took it out of the inbox (pressing the notification follows it there).
/// </summary>
public sealed record RuleNotice(AccountId AccountId, MessageKey Message, string Text)
{
    public RulePlacement? MovedTo { get; init; }
}

/// <summary>
/// A new message a rule took out of the inbox: the message as it was in the inbox (its key there is gone: the
/// folder it went to gives it another one once read), the folder it went to and the rule that sent it there.
/// <paramref name="Silenced"/>: sent to the Trash or to Spam, or silenced by a rule: never notified.
/// </summary>
public sealed record RulePlacement(MessageSummary Message, FolderId Folder, string Rule, bool Silenced)
{
    /// <summary>The user was not told about this message yet; a rule just made also moves older ones.</summary>
    public bool IsNew { get; init; }
}

/// <summary>Where a rule put a message, as remembered on this computer: why the message is in that folder.</summary>
public sealed record RulePlacementRecord(string MessageId, FolderId Folder, string Rule, DateTimeOffset At);

/// <summary>What the rules did after a synchronization.</summary>
public sealed record RulesPass(int Handled, IReadOnlyList<RuleNotice> Notices)
{
    public static RulesPass None { get; } = new(0, []);

    /// <summary>The new messages the rules moved out of the inbox, in the order they arrived.</summary>
    public IReadOnlyList<RulePlacement> Placements { get; init; } = [];
}

/// <summary>A message a rule matches, and what the rule would do to it (for "Test" and "Apply now").</summary>
public sealed record RuleMatchPreview(MessageSummary Message, IReadOnlyList<RuleStep> Steps, IReadOnlyList<string> Notes);

public interface IMailRuleStore
{
    Task<IReadOnlyList<MailRule>> ListRulesAsync(AccountId accountId, CancellationToken cancellationToken);

    Task<MailRule> SaveRuleAsync(MailRule rule, CancellationToken cancellationToken);

    Task DeleteRuleAsync(long id, CancellationToken cancellationToken);

    /// <summary>Gives the rules of an account the positions of <paramref name="order"/>.</summary>
    Task ReorderRulesAsync(AccountId accountId, IReadOnlyList<long> order, CancellationToken cancellationToken);

    Task<IReadOnlyList<CleanupPolicy>> ListPoliciesAsync(AccountId accountId, CancellationToken cancellationToken);

    Task<CleanupPolicy> SavePolicyAsync(CleanupPolicy policy, CancellationToken cancellationToken);

    Task DeletePolicyAsync(long id, CancellationToken cancellationToken);

    Task AddLogAsync(CleanupLogEntry entry, CancellationToken cancellationToken);

    Task<IReadOnlyList<CleanupLogEntry>> ListLogAsync(AccountId accountId, int limit, CancellationToken cancellationToken);

    /// <summary>The last message of a folder the rules looked at, or null when they never did.</summary>
    Task<RuleMark?> GetRuleMarkAsync(FolderId folderId, CancellationToken cancellationToken);

    Task SetRuleMarkAsync(FolderId folderId, RuleMark mark, CancellationToken cancellationToken);

    /// <summary>Adds lines to the rules' journal (the oldest ones beyond <see cref="MailRules.JournalSize"/> go).</summary>
    Task AddRuleLogAsync(IReadOnlyList<RuleLogEntry> entries, CancellationToken cancellationToken);

    Task<IReadOnlyList<RuleLogEntry>> ListRuleLogAsync(AccountId accountId, int limit, CancellationToken cancellationToken);

    Task ClearRuleLogAsync(AccountId accountId, CancellationToken cancellationToken);

    /// <summary>Remembers where rules put messages (the oldest ones beyond <see cref="MailRules.PlacementsKept"/> go).</summary>
    Task AddPlacementsAsync(AccountId accountId, IReadOnlyList<RulePlacementRecord> placements, CancellationToken cancellationToken);

    /// <summary>The last place a rule put the message of <paramref name="messageId"/> in, or null.</summary>
    Task<RulePlacementRecord?> FindPlacementAsync(AccountId accountId, string messageId, CancellationToken cancellationToken);
}

/// <summary>What keeps a rule from being saved or applied; the presentation says it in the user's language.</summary>
public enum RuleProblem
{
    None,
    NameMissing,

    /// <summary>A condition needs a text, a number or a script.</summary>
    TextMissing,
    FolderMissing,

    /// <summary>The rule does nothing.</summary>
    ActionMissing,

    /// <summary>A regular expression is not valid.</summary>
    PatternInvalid,

    /// <summary>A number (size, days, count, hours) is not a number.</summary>
    NumberInvalid,

    /// <summary>A header condition names no header.</summary>
    HeaderMissing,

    /// <summary>A script is not valid JavaScript.</summary>
    ScriptInvalid,

    /// <summary>Scripts cannot run in this build.</summary>
    ScriptsUnavailable,

    /// <summary>A forward has no valid address.</summary>
    AddressInvalid,

    /// <summary>An answer has no template.</summary>
    TemplateMissing,

    /// <summary>A notification has no text.</summary>
    NoticeMissing,
}

/// <summary>
/// Rules and automatic clean-up: kept, checked, applied after each synchronization (rules to the newest inbox
/// messages, policies once a day on the server), tried on the messages already there, and applied to them on
/// demand. Scripts run in the sandbox of <see cref="IRuleScriptEngine"/>; mail is sent through <see cref="RuleMail"/>.
/// </summary>
public sealed partial class MailRules
{
    /// <summary>How many of the newest inbox messages the rules look at after a synchronization.</summary>
    public const int RuleWindow = 500;

    /// <summary>How many of the newest inbox messages "Test" and "Apply now" look at on this computer.</summary>
    public const int ExistingWindow = 2000;

    /// <summary>How many of them have their headers read on the server for a rule that needs them.</summary>
    public const int HeaderWindow = 50;

    /// <summary>Lines kept in the rules' journal of an account.</summary>
    public const int JournalSize = 500;

    /// <summary>Messages of an account whose place, given by a rule, is remembered.</summary>
    public const int PlacementsKept = 5000;

    private static readonly TimeSpan PolicyEvery = TimeSpan.FromDays(1);

    private readonly IMailRuleStore _store;
    private readonly IMailStore _mail;
    private readonly MessageActions _actions;
    private readonly MailboxCleanup _cleanup;
    private readonly TimeProvider _time;
    private readonly ILogger<MailRules> _logger;
    private readonly MailQueries? _queries;
    private readonly MessageHeaders? _headers;
    private readonly IRuleScriptEngine? _scripts;
    private readonly RuleMail? _sender;
    private readonly SnoozeMessages? _snooze;
    private readonly Accounts.IAccountRepository? _accounts;

    public MailRules(
        IMailRuleStore store,
        IMailStore mail,
        MessageActions actions,
        MailboxCleanup cleanup,
        TimeProvider time,
        ILogger<MailRules> logger,
        MailQueries? queries = null,
        MessageHeaders? headers = null,
        IRuleScriptEngine? scripts = null,
        RuleMail? sender = null,
        SnoozeMessages? snooze = null,
        Accounts.IAccountRepository? accounts = null)
    {
        _store = store;
        _mail = mail;
        _actions = actions;
        _cleanup = cleanup;
        _time = time;
        _logger = logger;
        _queries = queries;
        _headers = headers;
        _scripts = scripts;
        _sender = sender;
        _snooze = snooze;
        _accounts = accounts;
    }

    /// <summary>Scripts can run (an engine is there).</summary>
    public bool CanRunScripts => _scripts is not null;

    /// <summary>Rules can send mail (forward, answer).</summary>
    public bool CanSend => _sender is not null;

    public Task<IReadOnlyList<MailRule>> ListAsync(AccountId accountId, CancellationToken cancellationToken) => _store.ListRulesAsync(accountId, cancellationToken);

    /// <summary>What keeps a rule from being saved: a name, then what <see cref="ValidateCriteria"/> checks.</summary>
    public RuleProblem Validate(MailRule rule) => Validate(rule, _scripts);

    /// <summary>What keeps a rule from being saved, its scripts checked by <paramref name="scripts"/> (null: scripts unavailable).</summary>
    public static RuleProblem Validate(MailRule rule, IRuleScriptEngine? scripts)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return string.IsNullOrWhiteSpace(rule.Name) ? RuleProblem.NameMissing : ValidateCriteria(rule, scripts);
    }

    /// <summary>
    /// What keeps a rule from being applied (saved or not): a condition without its value, a bad regular
    /// expression or number, a script that does not compile, an action without its folder, address or template.
    /// </summary>
    public RuleProblem ValidateCriteria(MailRule rule) => ValidateCriteria(rule, _scripts);

    /// <inheritdoc cref="ValidateCriteria(MailRule)"/>
    public static RuleProblem ValidateCriteria(MailRule rule, IRuleScriptEngine? scripts)
    {
        ArgumentNullException.ThrowIfNull(rule);
        foreach (var condition in rule.Conditions.AllConditions)
        {
            var problem = condition switch
            {
                { Field: RuleField.Script } when scripts is null => RuleProblem.ScriptsUnavailable,
                { Field: RuleField.Script } when string.IsNullOrWhiteSpace(condition.Value) => RuleProblem.TextMissing,
                { Field: RuleField.Script } when scripts!.Check(condition.Value) is not null => RuleProblem.ScriptInvalid,
                { Field: RuleField.Header } when string.IsNullOrWhiteSpace(condition.Name) => RuleProblem.HeaderMissing,
                { Operator: RuleOperator.Matches } when RuleEvaluator.TryRegex(condition.Value) is null => RuleProblem.PatternInvalid,
                _ when RuleCondition.IsNumber(condition.Field) && !double.TryParse(condition.Value.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out _) => RuleProblem.NumberInvalid,
                _ when condition.NeedsValue && RuleCondition.IsText(condition.Field) && RuleEvaluator.Values(condition.Value).Count == 0 => RuleProblem.TextMissing,
                _ => RuleProblem.None,
            };
            if (problem != RuleProblem.None)
            {
                return problem;
            }
        }

        if (rule.Actions.Count == 0)
        {
            return RuleProblem.ActionMissing;
        }

        foreach (var step in rule.Actions)
        {
            var problem = step.Action switch
            {
                RuleAction.Move when step.Folder is null => RuleProblem.FolderMissing,
                RuleAction.Snooze when !int.TryParse(step.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) || hours is < 1 or > 24 * 365 => RuleProblem.NumberInvalid,
                RuleAction.Notify when string.IsNullOrWhiteSpace(step.Value) => RuleProblem.NoticeMissing,
                RuleAction.Forward when !ComposeRules.TryParseRecipient(step.Value, out _) => RuleProblem.AddressInvalid,
                RuleAction.ReplyWithTemplate when !long.TryParse(step.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) => RuleProblem.TemplateMissing,
                RuleAction.RunScript when scripts is null => RuleProblem.ScriptsUnavailable,
                RuleAction.RunScript when string.IsNullOrWhiteSpace(step.Value) => RuleProblem.TextMissing,
                RuleAction.RunScript when scripts!.Check(step.Value) is not null => RuleProblem.ScriptInvalid,
                _ => RuleProblem.None,
            };
            if (problem != RuleProblem.None)
            {
                return problem;
            }
        }

        return RuleProblem.None;
    }

    /// <summary>The engine's message about a script that does not compile (technical, in English), or null.</summary>
    public string? CheckScript(string script) => _scripts?.Check(script);

    public async Task<(RuleProblem Problem, MailRule? Rule)> SaveAsync(MailRule rule, CancellationToken cancellationToken)
    {
        var problem = Validate(rule);
        return problem != RuleProblem.None
            ? (problem, null)
            : (RuleProblem.None, await _store.SaveRuleAsync(rule with { Name = rule.Name.Trim(), Conditions = Trimmed(rule.Conditions) }, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The values of the conditions without the spaces around them (scripts are kept as written).</summary>
    private static RuleGroup Trimmed(RuleGroup group) => group with
    {
        Conditions = [.. group.Conditions.Select(c => c.Field == RuleField.Script ? c : c with { Value = c.Value.Trim(), Name = c.Name?.Trim() })],
        Groups = [.. group.Groups.Select(Trimmed)],
    };

    public Task DeleteAsync(long id, CancellationToken cancellationToken) => _store.DeleteRuleAsync(id, cancellationToken);

    /// <summary>Moves a rule up (-1) or down (+1) in the order the rules are looked at.</summary>
    public async Task<bool> MoveAsync(AccountId accountId, long id, int offset, CancellationToken cancellationToken)
    {
        var order = (await _store.ListRulesAsync(accountId, cancellationToken).ConfigureAwait(false)).Select(r => r.Id).ToList();
        var index = order.IndexOf(id);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= order.Count)
        {
            return false;
        }

        (order[index], order[target]) = (order[target], order[index]);
        await _store.ReorderRulesAsync(accountId, order, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task<IReadOnlyList<CleanupPolicy>> ListPoliciesAsync(AccountId accountId, CancellationToken cancellationToken) => _store.ListPoliciesAsync(accountId, cancellationToken);

    public Task<CleanupPolicy> SavePolicyAsync(CleanupPolicy policy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return _store.SavePolicyAsync(policy with { OlderThanDays = Math.Clamp(policy.OlderThanDays, 1, 3650) }, cancellationToken);
    }

    public Task DeletePolicyAsync(long id, CancellationToken cancellationToken) => _store.DeletePolicyAsync(id, cancellationToken);

    public Task<IReadOnlyList<CleanupLogEntry>> ListLogAsync(AccountId accountId, CancellationToken cancellationToken) => _store.ListLogAsync(accountId, 50, cancellationToken);

    public Task<IReadOnlyList<RuleLogEntry>> ListJournalAsync(AccountId accountId, CancellationToken cancellationToken) => _store.ListRuleLogAsync(accountId, 200, cancellationToken);

    public Task ClearJournalAsync(AccountId accountId, CancellationToken cancellationToken) => _store.ClearRuleLogAsync(accountId, cancellationToken);

    /// <summary>
    /// After a synchronization: the enabled rules act on the inbox messages that arrived since they last looked
    /// (the newest <see cref="RuleWindow"/> the first time), in the user's order: every rule that matches adds its
    /// actions, until one says "stop". A message they looked at is never handled again (the user may mark it
    /// unread or unflag it), and a mailbox rebuilt on the server (other UIDVALIDITY) is not taken for new mail. A
    /// message moved back into the inbox gets a new UID from the server, so it counts as new.
    /// </summary>
    public async Task<RulesPass> ApplyRulesAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var rules = (await _store.ListRulesAsync(accountId, cancellationToken).ConfigureAwait(false)).Where(r => r.Enabled).ToList();
        if (rules.Count == 0 || await _mail.GetFolderByRoleAsync(accountId, SpecialFolder.Inbox, cancellationToken).ConfigureAwait(false) is not { } inbox)
        {
            return RulesPass.None;
        }

        var state = await _mail.GetSyncStateAsync(inbox.Id, cancellationToken).ConfigureAwait(false);
        var mark = await _store.GetRuleMarkAsync(inbox.Id, cancellationToken).ConfigureAwait(false);
        var seen = new RuleMark(state.UidValidity, Math.Max(state.MaxUid, mark is not null && mark.UidValidity == state.UidValidity ? mark.LastUid : 0));
        if (mark is not null && mark.UidValidity != state.UidValidity)
        {
            // Rebuilt on the server: every UID is new, none of the messages is.
            await _store.SetRuleMarkAsync(inbox.Id, seen, cancellationToken).ConfigureAwait(false);
            return RulesPass.None;
        }

        var after = mark?.LastUid ?? 0;
        var messages = (await _mail.GetMessagesAsync(inbox.Id, 0, RuleWindow, false, cancellationToken).ConfigureAwait(false))
            .Where(m => m.UidValidity == state.UidValidity && m.Uid > after && m.Uid <= state.MaxUid)
            .OrderBy(m => m.Uid)
            .ToList();

        // The mark moves first: a failure below never makes the rules act twice on the same messages.
        await _store.SetRuleMarkAsync(inbox.Id, seen, cancellationToken).ConfigureAwait(false);
        if (messages.Count == 0)
        {
            return RulesPass.None;
        }

        var context = await ContextAsync(accountId, inbox, cancellationToken).ConfigureAwait(false);
        var plans = new List<MessagePlan>();
        foreach (var message in messages)
        {
            var facts = await FactsAsync(accountId, message, rules, context, download: true, headers: true, cancellationToken).ConfigureAwait(false);
            if (Plan(rules, facts, context) is { } plan)
            {
                plans.Add(plan);
            }
        }

        var pass = await ExecuteAsync(accountId, plans, context, sendMail: true, cancellationToken).ConfigureAwait(false);
        if (pass.Handled > 0)
        {
            LogRules(accountId, pass.Handled);
        }

        return pass;
    }

    /// <summary>
    /// The messages of the inbox on this computer (the newest <see cref="ExistingWindow"/>) that a rule matches,
    /// with what it would do to each, without doing anything: the rule is tried as it is written, saved or not.
    /// </summary>
    public async Task<IReadOnlyList<RuleMatchPreview>> PreviewAsync(MailRule rule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (await _mail.GetFolderByRoleAsync(rule.AccountId, SpecialFolder.Inbox, cancellationToken).ConfigureAwait(false) is not { } inbox)
        {
            return [];
        }

        var context = await ContextAsync(rule.AccountId, inbox, cancellationToken).ConfigureAwait(false);
        var messages = await _mail.GetMessagesAsync(inbox.Id, 0, ExistingWindow, false, cancellationToken).ConfigureAwait(false);
        var matches = new List<RuleMatchPreview>();
        for (var i = 0; i < messages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var facts = await FactsAsync(rule.AccountId, messages[i], [rule], context, download: false, headers: i < HeaderWindow, cancellationToken).ConfigureAwait(false);
            if (Plan([rule], facts, context) is { } plan)
            {
                matches.Add(new RuleMatchPreview(messages[i], plan.Steps, plan.Notes));
            }
        }

        return matches;
    }

    /// <summary>
    /// A rule applied now to the messages already in the inbox. A rule the server can search for itself
    /// (<see cref="MailRule.ToSearch"/>) is applied there, to the whole inbox; the others to the messages
    /// <see cref="PreviewAsync"/> finds on this computer. Nothing is sent and no notification is shown: those
    /// actions are for new mail only. Returns how many messages were handled.
    /// </summary>
    public async Task<int> ApplyToExistingAsync(MailRule rule, IReadOnlyList<RuleMatchPreview> matches, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(matches);
        if (await _mail.GetFolderByRoleAsync(rule.AccountId, SpecialFolder.Inbox, cancellationToken).ConfigureAwait(false) is not { } inbox)
        {
            return 0;
        }

        var context = await ContextAsync(rule.AccountId, inbox, cancellationToken).ConfigureAwait(false);
        var plans = matches.Select(m => new MessagePlan(m.Message, [rule.Name], [.. m.Steps], [.. m.Notes], false)).ToList();
        return (await ExecuteAsync(rule.AccountId, plans, context, sendMail: false, cancellationToken).ConfigureAwait(false)).Handled;
    }

    /// <summary>The target of a rule applied to the messages already in the inbox, on the server (null: not a server search).</summary>
    public async Task<CleanupTarget?> ExistingTargetAsync(MailRule rule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.ToSearch() is { } search && await _mail.GetFolderByRoleAsync(rule.AccountId, SpecialFolder.Inbox, cancellationToken).ConfigureAwait(false) is { } inbox
            ? new CleanupTarget(rule.AccountId, [inbox.Id], search) { Destination = rule.Actions[0].Folder }
            : null;
    }

    /// <summary>
    /// The enabled policies whose last run is a day old: their folder is cleaned on the server (starred spared), and
    /// the journal says how many messages each one handled. Returns the total.
    /// </summary>
    public async Task<int> RunPoliciesAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var total = 0;
        foreach (var policy in (await _store.ListPoliciesAsync(accountId, cancellationToken).ConfigureAwait(false))
            .Where(p => p.Enabled && (p.LastRun is not { } last || now - last >= PolicyEvery)))
        {
            var target = new CleanupTarget(accountId, [policy.Folder], new MailSearch { Before = now.AddDays(-policy.OlderThanDays), ExcludeFlagged = true });
            var result = await _cleanup.ApplyAsync(target, policy.Action, null, cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                continue;
            }

            await _store.SavePolicyAsync(policy with { LastRun = now }, cancellationToken).ConfigureAwait(false);
            if (result.Done > 0)
            {
                await _store.AddLogAsync(new CleanupLogEntry(now, accountId, policy.Folder, policy.Action, result.Done), cancellationToken).ConfigureAwait(false);
                total += result.Done;
            }
        }

        return total;
    }

    // ---- How a message is looked at and what is done to it ----

    /// <summary>What the rules of a pass share: the account's address, its folders, the time.</summary>
    private sealed record RuleContext(string Account, MailFolder Inbox, IReadOnlyList<MailFolder> Folders, DateTimeOffset Now);

    /// <summary>What the matching rules want for one message, in their order, and what their scripts said.</summary>
    private sealed record MessagePlan(MessageSummary Message, List<string> Rules, List<RuleStep> Steps, List<string> Notes, bool ScriptFailed)
    {
        public IReadOnlyList<HeaderField>? Headers { get; init; }

        /// <summary>The rule that asked for each step, in the order of <see cref="Steps"/>.</summary>
        public List<string> StepRules { get; } = [];

        public void Add(RuleStep step, string rule)
        {
            Steps.Add(step);
            StepRules.Add(rule);
        }

        /// <summary>The rule that asked for <paramref name="step"/> (the first one that did).</summary>
        public string RuleOf(RuleStep step) => Steps.IndexOf(step) is var index and >= 0 && index < StepRules.Count ? StepRules[index] : string.Join(", ", Rules.Distinct());
    }

    private async Task<RuleContext> ContextAsync(AccountId accountId, MailFolder inbox, CancellationToken cancellationToken)
    {
        var account = _accounts is { } accounts ? await accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false) : null;
        var folders = await _mail.GetFoldersAsync(accountId, cancellationToken).ConfigureAwait(false);
        return new RuleContext(account?.EmailAddress ?? string.Empty, inbox, folders, _time.GetUtcNow());
    }

    /// <summary>
    /// What the rules need to know of a message: its text when a condition or a script reads it (downloaded once
    /// for new mail, from this computer only otherwise), its headers when a condition, a script or an answer needs
    /// them (read on the server).
    /// </summary>
    private async Task<RuleFacts> FactsAsync(AccountId accountId, MessageSummary message, IReadOnlyList<MailRule> rules, RuleContext context, bool download, bool headers, CancellationToken cancellationToken)
    {
        var facts = new RuleFacts(message, context.Now) { Account = context.Account, FolderPath = context.Inbox.Path };
        var scripts = rules.Any(r => r.Actions.Any(a => a.Action == RuleAction.RunScript));
        if (rules.Any(r => r.Conditions.NeedsContent) || scripts)
        {
            var content = download && _queries is { } queries
                ? (await queries.GetContentAsync(accountId, message.Key, cancellationToken).ConfigureAwait(false)).Content
                : await _mail.GetContentAsync(message.Key, cancellationToken).ConfigureAwait(false);
            facts = facts with { Content = content };
        }

        if (headers && _headers is { } reader && (rules.Any(r => r.Conditions.NeedsHeaders) || scripts || rules.Any(r => r.Actions.Any(a => a.Action == RuleAction.ReplyWithTemplate))))
        {
            var result = await reader.LoadAsync(accountId, message.Key, cancellationToken).ConfigureAwait(false);
            facts = facts with { Headers = result.Report.Succeeded ? result.Headers : null };
        }

        return facts;
    }

    /// <summary>The rules matching the message, in order, their actions (scripts run), until one says "stop".</summary>
    private MessagePlan? Plan(IReadOnlyList<MailRule> rules, RuleFacts facts, RuleContext context)
    {
        var plan = new MessagePlan(facts.Message, [], [], [], false) { Headers = facts.Headers };
        var failed = false;
        bool Condition(string script, RuleFacts f)
        {
            var outcome = RunScript(script, f);
            plan.Notes.AddRange(outcome.Log);
            if (!outcome.Succeeded)
            {
                failed = true;
                plan.Notes.Add($"{outcome.Problem}: {outcome.Detail}");
            }

            return outcome.Succeeded && outcome.Result;
        }

        foreach (var rule in rules)
        {
            if (!RuleEvaluator.Matches(rule.Conditions, facts, Condition))
            {
                continue;
            }

            plan.Rules.Add(rule.Name);
            var stop = false;
            foreach (var step in rule.Actions)
            {
                if (step.Action == RuleAction.RunScript)
                {
                    var outcome = RunScript(step.Value, facts);
                    plan.Notes.AddRange(outcome.Log);
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                        plan.Notes.Add($"{outcome.Problem}: {outcome.Detail}");
                        continue;
                    }

                    foreach (var request in outcome.Requests)
                    {
                        if (ScriptActions.ToStep(request, context.Folders) is { } asked)
                        {
                            plan.Add(asked, rule.Name);
                            stop |= asked.Action == RuleAction.StopRules;
                        }
                        else
                        {
                            plan.Notes.Add($"Unknown action or folder: {request.Action}({request.Argument})");
                        }
                    }
                }
                else
                {
                    plan.Add(step, rule.Name);
                    stop |= step.Action == RuleAction.StopRules;
                }
            }

            if (stop)
            {
                break;
            }
        }

        return plan.Rules.Count == 0 ? (failed ? plan with { ScriptFailed = true } : null) : plan with { ScriptFailed = failed };
    }

    private ScriptOutcome RunScript(string script, RuleFacts facts) =>
        _scripts is { } engine ? engine.Run(script, ScriptMessage.Of(facts), CancellationToken.None) : ScriptOutcome.Failed(ScriptProblem.Unavailable, null);

    /// <summary>
    /// Does what the plans say, grouped by action (one request per action and folder): read and star marks first,
    /// then the mail to send (while the message is still where it was), then the snoozes, then the moves (the first
    /// place asked for wins). Each message gets a line in the journal.
    /// </summary>
    private async Task<RulesPass> ExecuteAsync(AccountId accountId, IReadOnlyList<MessagePlan> plans, RuleContext context, bool sendMail, CancellationToken cancellationToken)
    {
        var markRead = new List<MessageKey>();
        var markUnread = new List<MessageKey>();
        var flag = new List<MessageKey>();
        var unflag = new List<MessageKey>();
        var moves = new Dictionary<RuleStep, List<MessageKey>>();
        var snoozes = new Dictionary<int, List<MessageKey>>();
        var notices = new List<RuleNotice>();
        // Before the moves: a message gone from the inbox is no longer listed there.
        var arrivals = (await _mail.GetArrivalsAsync(accountId, 0, cancellationToken).ConfigureAwait(false)).Keys.ToHashSet();
        var placed = new Dictionary<MessageKey, (MessageSummary Message, string Rule, bool Silenced)>();
        var journal = new List<RuleLogEntry>();
        var handled = 0;
        var silenced = new List<MessageKey>();
        foreach (var plan in plans)
        {
            var message = plan.Message;
            var done = new List<RuleAction>();
            var notes = new List<string>(plan.Notes);
            var kind = plan.ScriptFailed ? RuleLogKind.ScriptFailed : RuleLogKind.Applied;
            var read = plan.Steps.LastOrDefault(s => s.Action is RuleAction.MarkRead or RuleAction.MarkUnread);
            if (read is not null && (read.Action == RuleAction.MarkRead) == message.IsUnread)
            {
                (read.Action == RuleAction.MarkRead ? markRead : markUnread).Add(message.Key);
                done.Add(read.Action);
            }

            var star = plan.Steps.LastOrDefault(s => s.Action is RuleAction.Flag or RuleAction.Unflag);
            if (star is not null && (star.Action == RuleAction.Flag) != message.IsFlagged)
            {
                (star.Action == RuleAction.Flag ? flag : unflag).Add(message.Key);
                done.Add(star.Action);
            }

            if (sendMail)
            {
                foreach (var notice in plan.Steps.Where(s => s.Action == RuleAction.Notify).Select(s => s.Value).Distinct())
                {
                    notices.Add(new RuleNotice(accountId, message.Key, Fill(notice, message, context)));
                    done.Add(RuleAction.Notify);
                }

                if (plan.Steps.Any(s => s.Action == RuleAction.Silence))
                {
                    done.Add(RuleAction.Silence);
                }

                if (_sender is { } sender)
                {
                    foreach (var to in plan.Steps.Where(s => s.Action == RuleAction.Forward).Select(s => s.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var outcome = await sender.ForwardAsync(accountId, message, to, cancellationToken).ConfigureAwait(false);
                        Record(outcome, RuleAction.Forward, to);
                    }

                    if (plan.Steps.FirstOrDefault(s => s.Action == RuleAction.ReplyWithTemplate) is { } reply
                        && long.TryParse(reply.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var template))
                    {
                        var outcome = await sender.ReplyAsync(accountId, message, new TemplateId(template), plan.Headers, cancellationToken).ConfigureAwait(false);
                        Record(outcome, RuleAction.ReplyWithTemplate, message.From?.Address ?? string.Empty);
                    }
                }
            }

            var place = plan.Steps.FirstOrDefault(s => s.Moves);
            if (place is not null && !(place.Action == RuleAction.Move && place.Folder == message.FolderId))
            {
                if (place.Action == RuleAction.Move && !context.Folders.Any(f => f.Id == place.Folder))
                {
                    notes.Add("The folder of the rule no longer exists.");
                    kind = RuleLogKind.Failed;
                }
                else
                {
                    var key = place with { Value = string.Empty };
                    if (!moves.TryGetValue(key, out var list))
                    {
                        moves[key] = list = [];
                    }

                    list.Add(message.Key);
                    done.Add(place.Action);
                    placed[message.Key] = (message, plan.RuleOf(place), place.Action is RuleAction.Trash or RuleAction.Spam || plan.Steps.Any(s => s.Action == RuleAction.Silence));
                }
            }
            else if (plan.Steps.FirstOrDefault(s => s.Action == RuleAction.Snooze) is { } snooze
                && int.TryParse(snooze.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) && hours > 0 && _snooze is not null)
            {
                if (!snoozes.TryGetValue(hours, out var list))
                {
                    snoozes[hours] = list = [];
                }

                list.Add(message.Key);
                done.Add(RuleAction.Snooze);
            }

            if (done.Contains(RuleAction.Silence))
            {
                silenced.Add(message.Key);
            }

            if (done.Count > 0)
            {
                handled++;
            }

            if (done.Count > 0 || notes.Count > 0)
            {
                journal.Add(new RuleLogEntry(context.Now, accountId, string.Join(", ", plan.Rules.Distinct()), message.Subject, message.From?.Address ?? string.Empty, kind, done, notes));
            }

            void Record(RuleMailOutcome outcome, RuleAction action, string who)
            {
                switch (outcome)
                {
                    case RuleMailOutcome.Sent:
                        done.Add(action);
                        break;
                    case RuleMailOutcome.Skipped:
                        notes.Add($"{action} to {who} not sent (safeguard).");
                        kind = kind == RuleLogKind.Applied ? RuleLogKind.SendSkipped : kind;
                        break;
                    default:
                        notes.Add($"{action} to {who} failed.");
                        kind = RuleLogKind.Failed;
                        break;
                }
            }
        }

        if (silenced.Count > 0)
        {
            await _mail.ForgetArrivalsAsync(silenced, cancellationToken).ConfigureAwait(false);
        }

        if (markRead.Count > 0)
        {
            await _actions.MarkReadAsync(accountId, markRead, true, cancellationToken).ConfigureAwait(false);
        }

        if (markUnread.Count > 0)
        {
            await _actions.MarkReadAsync(accountId, markUnread, false, cancellationToken).ConfigureAwait(false);
        }

        if (flag.Count > 0)
        {
            await _actions.SetFlaggedAsync(accountId, flag, true, cancellationToken).ConfigureAwait(false);
        }

        if (unflag.Count > 0)
        {
            await _actions.SetFlaggedAsync(accountId, unflag, false, cancellationToken).ConfigureAwait(false);
        }

        foreach (var (hours, keys) in snoozes)
        {
            await _snooze!.SnoozeAsync(keys, context.Now.AddHours(hours), cancellationToken).ConfigureAwait(false);
        }

        var placements = new List<RulePlacement>();
        foreach (var (step, keys) in moves)
        {
            var result = step.Action switch
            {
                RuleAction.Move => await _actions.MoveAsync(accountId, keys, step.Folder!.Value, cancellationToken).ConfigureAwait(false),
                RuleAction.Archive => await _actions.ArchiveAsync(accountId, keys, cancellationToken).ConfigureAwait(false),
                RuleAction.Trash => await _actions.DeleteAsync(accountId, keys, permanentConfirmed: false, cancellationToken).ConfigureAwait(false),
                _ => await _actions.MarkSpamAsync(accountId, keys, cancellationToken).ConfigureAwait(false),
            };
            if (!result.Reached)
            {
                LogActionFailed(accountId, step.Action, result.Status);
            }
            else if (TargetOf(step, context) is { } target)
            {
                placements.AddRange(keys.Where(placed.ContainsKey).Select(k => new RulePlacement(placed[k].Message, target, placed[k].Rule, placed[k].Silenced) { IsNew = arrivals.Contains(k) }));
            }
        }

        if (journal.Count > 0)
        {
            await _store.AddRuleLogAsync(journal, cancellationToken).ConfigureAwait(false);
        }

        var remembered = placements.Where(p => !string.IsNullOrWhiteSpace(p.Message.MessageIdHeader))
            .Select(p => new RulePlacementRecord(p.Message.MessageIdHeader!, p.Folder, p.Rule, context.Now)).ToList();
        if (remembered.Count > 0)
        {
            await _store.AddPlacementsAsync(accountId, remembered, cancellationToken).ConfigureAwait(false);
        }

        // A notification of a message moved away follows it to its folder.
        placements.Sort((a, b) => a.Message.Uid.CompareTo(b.Message.Uid));
        var movedTo = placements.ToDictionary(p => p.Message.Key);
        return new RulesPass(handled, [.. notices.Select(n => movedTo.TryGetValue(n.Message, out var p) ? n with { MovedTo = p } : n)]) { Placements = placements };
    }

    /// <summary>The folder a moving step sends messages to: its own, or the account's folder of that role.</summary>
    private static FolderId? TargetOf(RuleStep step, RuleContext context) => step.Action switch
    {
        RuleAction.Move => step.Folder,
        RuleAction.Archive => context.Folders.FirstOrDefault(f => f.Role == SpecialFolder.Archive)?.Id,
        RuleAction.Trash => context.Folders.FirstOrDefault(f => f.Role == SpecialFolder.Trash)?.Id,
        RuleAction.Spam => context.Folders.FirstOrDefault(f => f.Role == SpecialFolder.Junk)?.Id,
        _ => null,
    };

    /// <summary>
    /// Why <paramref name="message"/> is in its folder when a rule put it there (and it has not been moved since),
    /// or null.
    /// </summary>
    public async Task<RulePlacementRecord?> PlacementOfAsync(AccountId accountId, MessageSummary message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(message.MessageIdHeader))
        {
            return null;
        }

        var placement = await _store.FindPlacementAsync(accountId, message.MessageIdHeader, cancellationToken).ConfigureAwait(false);
        return placement is not null && placement.Folder == message.FolderId ? placement : null;
    }

    /// <summary>The text of a notification of the user's, with {subject}, {from} and {account} filled in.</summary>
    private static string Fill(string text, MessageSummary message, RuleContext context) => text
        .Replace("{subject}", message.Subject, StringComparison.OrdinalIgnoreCase)
        .Replace("{from}", message.From?.Label ?? string.Empty, StringComparison.OrdinalIgnoreCase)
        .Replace("{account}", context.Account, StringComparison.OrdinalIgnoreCase);

    [LoggerMessage(Level = LogLevel.Information, Message = "Rules of account {AccountId} handled {Count} messages")]
    private partial void LogRules(AccountId accountId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A rule action {Action} of account {AccountId} was not done ({Status})")]
    private partial void LogActionFailed(AccountId accountId, RuleAction action, ActionStatus status);
}
