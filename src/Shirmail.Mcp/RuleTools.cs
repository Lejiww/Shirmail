// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Json.Nodes;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Domain.Mail;

namespace Shirmail.Mcp;

/// <summary>
/// The tools of the mail rules and their scripts: read, write, check and try them, then apply them. A script is
/// tried on a real message without any effect: what it would ask for is only listed. A rule that sends mail
/// (forward, answer with a template) needs the full access.
/// </summary>
public sealed class RuleTools(MailboxServices services, MailboxTools mailbox)
{
    public IReadOnlyList<McpTool> All() =>
    [
        new("list_rules", "Lists the mail rules of an account in their order, with conditions, actions and scripts.", AssistantAccess.Read,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true)), ListAsync),
        new("get_script_reference", "Explains the JavaScript of rule scripts: the message object, the actions, the limits, with an example; and the fields, operators and actions of rules.", AssistantAccess.Read,
            Schema.Shape(), (_, _) => Task.FromResult<JsonNode?>(Reference())),
        new("check_script", "Checks that a rule script compiles, without running it.", AssistantAccess.Read,
            Schema.Shape(("script", Schema.Text("JavaScript of the script."), true)), CheckAsync),
        new("test_script", "Runs a script on a message, without any effect: gives its result (for a condition), the actions it asks for and its log.", AssistantAccess.Read,
            Schema.Shape(("script", Schema.Text("JavaScript of the script."), true), ("message_id", Schema.WholeNumber("Message to run it on."), true)), TestAsync),
        new("preview_rule", "Lists the messages already in the mailbox that a saved rule would act on, and what it would do (nothing is changed).", AssistantAccess.Read,
            Schema.Shape(("rule_id", Schema.WholeNumber("Rule id from list_rules."), true)), PreviewAsync),
        new("list_rule_journal", "Lists what the rules did lately (the journal), newest first.", AssistantAccess.Read,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true)), JournalAsync),

        new("save_rule", "Creates a rule, or changes one (rule.id). Conditions and actions as in list_rules; scripts in the 'script' field or a condition of field 'script'.", AssistantAccess.Organize,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true), ("rule", RuleSchema(), true)), SaveAsync),
        new("delete_rule", "Deletes a rule.", AssistantAccess.Organize,
            Schema.Shape(("rule_id", Schema.WholeNumber("Rule id."), true)), DeleteAsync) { Destructive = true },
        new("move_rule", "Moves a rule up (negative offset) or down in the order the rules run.", AssistantAccess.Organize,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true), ("rule_id", Schema.WholeNumber("Rule id."), true), ("offset", Schema.WholeNumber("-1: one place up, 1: one place down."), true)), MoveAsync),
        new("apply_rule", "Applies a saved rule to the messages already in the mailbox (see preview_rule first).", AssistantAccess.Organize,
            Schema.Shape(("rule_id", Schema.WholeNumber("Rule id."), true)), ApplyAsync),
        new("run_rules", "Runs every enabled rule of an account on its inbox now.", AssistantAccess.Organize,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true)), RunAsync),
    ];

    private static JsonObject RuleSchema()
    {
        var schema = Schema.Map("""
            The rule: { "id": 0 for a new rule, "name": "...", "enabled": true,
              "match": "all" | "any" | "none",
              "conditions": [ { "field": "from", "operator": "contains", "value": "billing@", "name": null } ],
              "groups": [ { "match": "any", "conditions": [...], "groups": [] } ],
              "actions": [ { "action": "move", "folder_id": 12 }, { "action": "run_script", "value": "actions.flag();" } ] }
            Fields, operators and actions: see get_script_reference.
            """);
        return schema;
    }

    private async Task<JsonNode?> ListAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await mailbox.AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var rules = await services.Rules.ListAsync(account.Id, cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. rules.OrderBy(r => r.Position).Select(r => (JsonNode)Json(r))]);
    }

    internal static JsonObject Json(MailRule rule) => new()
    {
        ["id"] = rule.Id,
        ["name"] = rule.Name,
        ["enabled"] = rule.Enabled,
        ["position"] = rule.Position,
        ["match"] = Snake(rule.Conditions.Match),
        ["conditions"] = new JsonArray([.. rule.Conditions.Conditions.Select(c => (JsonNode)Json(c))]),
        ["groups"] = new JsonArray([.. rule.Conditions.Groups.Select(g => (JsonNode)Json(g))]),
        ["actions"] = new JsonArray([.. rule.Actions.Select(a => (JsonNode)new JsonObject
        {
            ["action"] = Snake(a.Action),
            ["folder_id"] = a.Folder?.Value,
            ["value"] = a.Value.Length == 0 ? null : a.Value,
        })]),
    };

    private static JsonObject Json(RuleCondition condition) => new()
    {
        ["field"] = Snake(condition.Field),
        ["operator"] = Snake(condition.Operator),
        ["value"] = condition.Value,
        ["name"] = condition.Name,
    };

    private static JsonObject Json(RuleGroup group) => new()
    {
        ["match"] = Snake(group.Match),
        ["conditions"] = new JsonArray([.. group.Conditions.Select(c => (JsonNode)Json(c))]),
        ["groups"] = new JsonArray([.. group.Groups.Select(g => (JsonNode)Json(g))]),
    };

    /// <summary>An enumeration value as the tools write it: "AnyRecipient" becomes "any_recipient".</summary>
    internal static string Snake<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(name[i]));
        }

        return builder.ToString();
    }

    internal static T Parse<T>(string? text, string what)
        where T : struct, Enum
    {
        var plain = (text ?? string.Empty).Replace("_", string.Empty, StringComparison.Ordinal);
        return Enum.TryParse<T>(plain, ignoreCase: true, out var value) && Enum.IsDefined(value)
            ? value
            : throw new ToolException($"Unknown {what} '{text}'. Possible: {string.Join(", ", Enum.GetValues<T>().Select(Snake))}.");
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node?.ToJsonString();

    internal static RuleGroup ParseGroup(JsonObject json, int depth = 0)
    {
        if (depth > 5)
        {
            throw new ToolException("Groups are nested too deep (5 levels at most).");
        }

        var conditions = (json["conditions"] as JsonArray ?? []).Select(c => c is JsonObject condition
            ? new RuleCondition(
                Parse<RuleField>(Text(condition["field"]), "field"),
                Parse<RuleOperator>(Text(condition["operator"]) ?? "contains", "operator"),
                Text(condition["value"]) ?? string.Empty,
                Text(condition["name"]))
            : throw new ToolException("A condition is an object.")).ToList();
        var groups = (json["groups"] as JsonArray ?? []).Select(g => g is JsonObject group ? ParseGroup(group, depth + 1) : throw new ToolException("A group is an object.")).ToList();
        return new RuleGroup(Parse<RuleMatch>(Text(json["match"]) ?? "all", "match"), conditions, groups);
    }

    private async Task<MailRule> ParseRuleAsync(JsonObject json, Shirmail.Domain.Accounts.Account account, CancellationToken cancellationToken)
    {
        var actions = new List<RuleStep>();
        foreach (var node in json["actions"] as JsonArray ?? throw new ToolException("'actions' is required (a list)."))
        {
            if (node is not JsonObject step)
            {
                throw new ToolException("An action is an object.");
            }

            FolderId? folder = null;
            if (step["folder_id"] is { } folderNode)
            {
                var id = new ToolArguments(new JsonObject { ["v"] = folderNode.DeepClone() }).Number("v");
                var target = await mailbox.FolderAsync(id, cancellationToken).ConfigureAwait(false);
                folder = target.AccountId == account.Id ? target.Id : throw new ToolException("A rule moves only to a folder of its own account.");
            }

            actions.Add(new RuleStep(Parse<RuleAction>(Text(step["action"]), "action"), folder, Text(step["value"]) ?? string.Empty));
        }

        var id64 = json["id"] is { } idNode ? new ToolArguments(new JsonObject { ["v"] = idNode.DeepClone() }).Number("v") : 0;
        var position = 0;
        if (id64 != 0)
        {
            var existing = (await services.Rules.ListAsync(account.Id, cancellationToken).ConfigureAwait(false)).FirstOrDefault(r => r.Id == id64)
                ?? throw new ToolException($"No rule {id64} in this account.");
            position = existing.Position;
        }

        var name = Text(json["name"]);
        return new MailRule(
            id64,
            account.Id,
            string.IsNullOrWhiteSpace(name) ? throw new ToolException("The rule needs a 'name'.") : name.Trim(),
            ParseGroup(json),
            actions,
            json["enabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out var on) ? on : true,
            position);
    }

    private async Task<JsonNode?> SaveAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await mailbox.AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var rule = await ParseRuleAsync(arguments.Map("rule") ?? throw new ToolException("'rule' is required."), account, cancellationToken).ConfigureAwait(false);
        if (rule.Sends && services.Policy.Access < AssistantAccess.Full)
        {
            throw new ToolException("This rule sends mail (forward or answer): the user allows assistants to organize the mail only.");
        }

        var (problem, saved) = await services.Rules.SaveAsync(rule, cancellationToken).ConfigureAwait(false);
        return problem == RuleProblem.None && saved is not null
            ? Json(saved)
            : throw new ToolException($"The rule was not saved: {Snake(problem)}." + (FirstScriptError(rule) is { } error ? " " + error : string.Empty));
    }

    private string? FirstScriptError(MailRule rule)
    {
        var scripts = rule.Actions.Where(a => a.Action == RuleAction.RunScript).Select(a => a.Value)
            .Concat(rule.Conditions.AllConditions.Where(c => c.Field == RuleField.Script).Select(c => c.Value));
        return scripts.Select(services.Rules.CheckScript).FirstOrDefault(e => e is not null);
    }

    private async Task<MailRule> RuleAsync(long id, CancellationToken cancellationToken)
    {
        foreach (var account in await services.Accounts.ListAsync(cancellationToken).ConfigureAwait(false))
        {
            if ((await services.Rules.ListAsync(account.Id, cancellationToken).ConfigureAwait(false)).FirstOrDefault(r => r.Id == id) is { } rule)
            {
                mailbox.Guard(account.Id, $"No rule {id}. See list_rules.");
                return rule;
            }
        }

        throw new ToolException($"No rule {id}. See list_rules.");
    }

    private async Task<JsonNode?> DeleteAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var rule = await RuleAsync(arguments.Number("rule_id"), cancellationToken).ConfigureAwait(false);
        await services.Rules.DeleteAsync(rule.Id, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["deleted"] = rule.Name };
    }

    private async Task<JsonNode?> MoveAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await mailbox.AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var moved = await services.Rules.MoveAsync(account.Id, arguments.Number("rule_id"), arguments.Clamped("offset", 0, -1000, 1000), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["moved"] = moved };
    }

    private Task<JsonNode?> CheckAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        if (services.Scripts is null)
        {
            throw new ToolException("Scripts are not available in this build of Shirmail.");
        }

        var error = services.Rules.CheckScript(arguments.Text("script"));
        return Task.FromResult<JsonNode?>(new JsonObject { ["valid"] = error is null, ["error"] = error });
    }

    private async Task<JsonNode?> TestAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var engine = services.Scripts ?? throw new ToolException("Scripts are not available in this build of Shirmail.");
        var script = arguments.Text("script");
        var (message, folder) = await mailbox.MessageAsync(arguments.Number("message_id"), cancellationToken).ConfigureAwait(false);
        var content = await mailbox.ContentAsync(message, folder, cancellationToken).ConfigureAwait(false);
        var account = (await services.Accounts.ListAsync(cancellationToken).ConfigureAwait(false)).First(a => a.Id == folder.AccountId);
        var facts = new RuleFacts(message, services.Time.GetUtcNow()) { Content = content, Account = account.EmailAddress, FolderPath = folder.Path };
        var outcome = await Task.Run(() => engine.Run(script, ScriptMessage.Of(facts), cancellationToken), cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["ok"] = outcome.Succeeded,
            ["result"] = outcome.Result,
            ["actions"] = new JsonArray([.. outcome.Requests.Select(r => (JsonNode)new JsonObject { ["action"] = r.Action, ["argument"] = r.Argument.Length == 0 ? null : r.Argument })]),
            ["log"] = new JsonArray([.. outcome.Log.Select(l => (JsonNode)l)]),
            ["problem"] = outcome.Succeeded ? null : Snake(outcome.Problem),
            ["detail"] = outcome.Detail,
            ["note"] = "Nothing was done: this was a trial.",
        };
    }

    private async Task<JsonNode?> PreviewAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var rule = await RuleAsync(arguments.Number("rule_id"), cancellationToken).ConfigureAwait(false);
        var matches = await services.Rules.PreviewAsync(rule, cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["count"] = matches.Count,
            ["matches"] = new JsonArray([.. matches.Take(MailboxTools.MaxListed).Select(m =>
            {
                var json = MailboxTools.Json(m.Message);
                json["would_do"] = new JsonArray([.. m.Steps.Select(s => (JsonNode)Snake(s.Action))]);
                json["notes"] = new JsonArray([.. m.Notes.Select(n => (JsonNode)n)]);
                return (JsonNode)json;
            })]),
        };
    }

    private async Task<JsonNode?> ApplyAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var rule = await RuleAsync(arguments.Number("rule_id"), cancellationToken).ConfigureAwait(false);
        if (rule.Sends && services.Policy.Access < AssistantAccess.Full)
        {
            throw new ToolException("This rule sends mail: the user allows assistants to organize the mail only.");
        }

        var matches = await services.Rules.PreviewAsync(rule, cancellationToken).ConfigureAwait(false);
        var done = await services.Rules.ApplyToExistingAsync(rule, matches, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["messages"] = done };
    }

    private async Task<JsonNode?> RunAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await mailbox.AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var pass = await services.Rules.ApplyRulesAsync(account.Id, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["result"] = pass.ToString() };
    }

    private async Task<JsonNode?> JournalAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await mailbox.AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var entries = await services.Rules.ListJournalAsync(account.Id, cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. entries.Select(e => (JsonNode)new JsonObject
        {
            ["at"] = e.At.ToString("O", CultureInfo.InvariantCulture),
            ["rule"] = e.RuleName,
            ["subject"] = e.Subject,
            ["sender"] = e.Sender,
            ["kind"] = Snake(e.Kind),
            ["done"] = new JsonArray([.. e.Done.Select(a => (JsonNode)Snake(a))]),
            ["notes"] = new JsonArray([.. e.Notes.Select(n => (JsonNode)n)]),
        })]);
    }

    private static JsonObject Reference() => new()
    {
        ["scripts"] = """
            Rule scripts are JavaScript (ES2020). A script receives the message and asks for actions; used as a
            condition (field "script"), it returns true or false. It cannot reach files, the network or other messages.

            message.subject, message.from, message.fromAddress
            message.to, message.cc                      (lists of "Name <address>")
            message.body (plain text), message.date (ISO 8601), message.size (bytes)
            message.hasAttachments, message.attachments[i].name / .type / .size
            message.isUnread, message.isFlagged
            message.headers["list-id"]                  (lower-case names)
            message.account, message.folder

            actions.move("Folder/Path"), actions.archive(), actions.trash(), actions.spam()
            actions.markRead(), actions.markUnread(), actions.flag(), actions.unflag()
            actions.snooze(hours), actions.notify("text"), actions.silence()
            actions.forward("address"), actions.stop()
            log(...)                                    (written to the rule journal)

            Limits: 2 seconds, 32 MB of memory, 1,000,000 statements. A script that fails does nothing; the journal says why.
            """,
        ["example"] = """
            if (/invoice/i.test(message.subject)
                && message.attachments.some(a => a.name.endsWith(".pdf"))) {
              actions.move("Invoices");
              actions.flag();
              log("invoice from", message.fromAddress);
            }
            """,
        ["fields"] = new JsonArray([.. Enum.GetValues<RuleField>().Select(f => (JsonNode)Snake(f))]),
        ["operators"] = new JsonArray([.. Enum.GetValues<RuleOperator>().Select(o => (JsonNode)Snake(o))]),
        ["matches"] = new JsonArray([.. Enum.GetValues<RuleMatch>().Select(m => (JsonNode)Snake(m))]),
        ["actions"] = new JsonArray([.. Enum.GetValues<RuleAction>().Select(a => (JsonNode)Snake(a))]),
        ["notes"] = """
            Condition "header" uses "name" for the header name. Sizes are in KB, ages in days.
            Action "move" needs "folder_id"; "snooze" takes hours in "value"; "notify" and "forward" take text or an address in "value";
            "reply_with_template" takes a template name in "value"; "run_script" takes the script in "value".
            """,
    };
}
