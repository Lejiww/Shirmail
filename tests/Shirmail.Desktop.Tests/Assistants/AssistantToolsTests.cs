// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Tests.Ui;
using Shirmail.Domain.Accounts;
using Shirmail.Mcp;

namespace Shirmail.Desktop.Tests.Assistants;

/// <summary>
/// An assistant uses Shirmail through MCP: the protocol, what the access chosen by the user allows, and the tools over
/// a real mailbox (a test IMAP server and the SQLite store).
/// </summary>
public sealed class AssistantToolsTests
{
    [AvaloniaFact]
    public void The_handshake_names_Shirmail_and_answers_in_the_version_the_client_asked_for()
    {
        using var harness = new UiHarness();
        var (server, _, _) = Create(harness);

        var reply = Rpc(server, "initialize", new JsonObject { ["protocolVersion"] = "2025-03-26", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "test", ["version"] = "1" } });

        Assert.Equal("2025-03-26", (string?)reply["result"]!["protocolVersion"]);
        Assert.Equal("shirmail", (string?)reply["result"]!["serverInfo"]!["name"]);
        Assert.NotNull(reply["result"]!["capabilities"]!["tools"]);
        Assert.Contains("list_accounts", (string?)reply["result"]!["instructions"], StringComparison.Ordinal);

        var unknown = Rpc(server, "initialize", new JsonObject { ["protocolVersion"] = "1999-01-01" });
        Assert.Equal(McpServer.Versions[0], (string?)unknown["result"]!["protocolVersion"]);

        Assert.Null(UiHarness.Run(() => server.HandleLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", CancellationToken.None)));
        Assert.Equal(-32601, (int?)Rpc(server, "nothing/here", new JsonObject())["error"]!["code"]);
        Assert.Equal(-32700, (int?)UiHarness.Run(() => server.HandleLineAsync("{not json", CancellationToken.None))!["error"]!["code"]);
    }

    [AvaloniaFact]
    public void The_tools_listed_are_only_those_the_access_allows_and_a_forbidden_call_is_refused()
    {
        using var harness = new UiHarness();
        var (server, policy, _) = Create(harness);

        policy.Access = AssistantAccess.Read;
        var read = Names(server);
        Assert.Contains("get_message", read);
        Assert.Contains("test_script", read);
        Assert.DoesNotContain("mark_read", read);
        Assert.DoesNotContain("send_message", read);
        Assert.True(Tool(server, "list_accounts")["annotations"]!["readOnlyHint"]!.GetValue<bool>());

        policy.Access = AssistantAccess.Organize;
        var organize = Names(server);
        Assert.Contains("mark_read", organize);
        Assert.Contains("save_rule", organize);
        Assert.DoesNotContain("send_message", organize);
        Assert.True(Tool(server, "trash_messages")["annotations"]!["destructiveHint"]!.GetValue<bool>());

        policy.Access = AssistantAccess.Full;
        Assert.Contains("send_message", Names(server));

        policy.Access = AssistantAccess.Read;
        var refused = CallRaw(server, "send_message", new JsonObject { ["account"] = "x", ["to"] = "a@example.org", ["subject"] = "s", ["body"] = "b" });
        Assert.True(refused["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal(ActivityOutcome.Refused, harness.AssistantActivity.Entries[0].Outcome);

        policy.Enabled = false;
        Assert.Empty(Names(server));
        Assert.True(CallRaw(server, "list_accounts", [])["result"]!["isError"]!.GetValue<bool>());
    }

    [AvaloniaFact]
    public void An_assistant_reads_the_mailbox_and_sorts_it()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        var (server, _, _) = Create(harness);

        var accounts = Call(server, "list_accounts", []).AsArray();
        Assert.Equal(account.EmailAddress, (string?)accounts.Single()!["address"]);
        Call(server, "sync", new JsonObject { ["account"] = account.EmailAddress });

        var folders = Call(server, "list_folders", new JsonObject { ["account"] = account.Id.Value.ToString() }).AsArray();
        var inbox = folders.First(f => (string?)f!["role"] == "inbox")!;
        var listed = Call(server, "list_messages", new JsonObject { ["folder_id"] = inbox["id"]!.GetValue<long>(), ["limit"] = 5 });
        var messages = listed["messages"]!.AsArray();
        Assert.NotEmpty(messages);
        var first = messages[0]!;
        var id = first["id"]!.GetValue<long>();

        var message = Call(server, "get_message", new JsonObject { ["message_id"] = id });
        Assert.Equal((string?)first["subject"], (string?)message["subject"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)message["text"]));

        Call(server, "mark_read", new JsonObject { ["message_ids"] = new JsonArray(id), ["read"] = false });
        Call(server, "set_star", new JsonObject { ["message_ids"] = new JsonArray(id) });
        var after = Call(server, "list_messages", new JsonObject { ["folder_id"] = inbox["id"]!.GetValue<long>(), ["unread_only"] = true })["messages"]!.AsArray();
        var changed = after.Single(m => m!["id"]!.GetValue<long>() == id)!;
        Assert.True(changed["unread"]!.GetValue<bool>());
        Assert.True(changed["starred"]!.GetValue<bool>());

        var subjectWord = ((string?)first["subject"])!.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        var found = Call(server, "search_messages", new JsonObject { ["account"] = account.EmailAddress, ["query"] = subjectWord });
        Assert.Contains(found["messages"]!.AsArray(), m => m!["id"]!.GetValue<long>() == id);

        var missing = CallRaw(server, "get_message", new JsonObject { ["message_id"] = 987654321 });
        Assert.True(missing["result"]!["isError"]!.GetValue<bool>());
        var badArguments = CallRaw(server, "list_messages", []);
        Assert.True(badArguments["result"]!["isError"]!.GetValue<bool>());
    }

    [AvaloniaFact]
    public void The_search_announces_only_what_it_understands_and_takes_a_filter_alone()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        var (server, _, _) = Create(harness);
        var description = (string)Tool(server, "search_messages")["description"]!;

        var announced = System.Text.RegularExpressions.Regex.Matches(description, @"\b([a-z]+):(?=[\w,])").Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("from", announced);
        Assert.All(announced, name => Assert.NotEqual(
            Shirmail.Application.Mail.SearchField.Any,
            Assert.Single(Shirmail.Application.Mail.SearchSyntax.Parse(name + ":word")).Field));

        Call(server, "sync", new JsonObject { ["account"] = account.EmailAddress });
        var unread = Call(server, "search_messages", new JsonObject { ["account"] = account.EmailAddress, ["unread_only"] = true })["messages"]!.AsArray();
        Assert.NotEmpty(unread);
        Assert.All(unread, m => Assert.True(m!["unread"]!.GetValue<bool>()));
        Assert.True(CallRaw(server, "search_messages", new JsonObject { ["account"] = account.EmailAddress })["result"]!["isError"]!.GetValue<bool>());
    }

    [AvaloniaFact]
    public void An_account_closed_to_assistants_is_not_shown_and_a_limited_one_only_does_what_it_allows()
    {
        using var harness = new UiHarness();
        var personal = UiHarness.Run(harness.AddAccountAsync);
        var work = UiHarness.Run(() => harness.AddAccountAsync("Hélène (work)", "helene@work.example"));
        var (server, policy, _) = Create(harness);
        long Inbox(Account account) => Call(server, "list_folders", new JsonObject { ["account"] = account.EmailAddress }).AsArray()
            .First(f => (string?)f!["role"] == "inbox")!["id"]!.GetValue<long>();
        long First(long folder) => Call(server, "list_messages", new JsonObject { ["folder_id"] = folder, ["limit"] = 1 })["messages"]!.AsArray()[0]!["id"]!.GetValue<long>();
        static string Error(JsonNode reply)
        {
            Assert.True(reply["result"]!["isError"]!.GetValue<bool>());
            return (string)reply["result"]!["content"]![0]!["text"]!;
        }

        Call(server, "sync", new JsonObject { ["account"] = personal.EmailAddress });
        Call(server, "sync", new JsonObject { ["account"] = work.EmailAddress });
        var (workInbox, personalInbox) = (Inbox(work), Inbox(personal));
        var (workMessage, personalMessage) = (First(workInbox), First(personalInbox));
        Assert.Equal(2, Call(server, "list_accounts", []).AsArray().Count);

        // Closed: the account, its folders and its messages answer as if they did not exist.
        policy.Limits[work.Id.Value] = null;
        var listed = Assert.Single(Call(server, "list_accounts", []).AsArray())!;
        Assert.Equal(personal.EmailAddress, (string?)listed["address"]);
        Assert.Equal("everything", (string?)listed["access"]);
        Assert.StartsWith("No account", Error(CallRaw(server, "list_folders", new JsonObject { ["account"] = work.EmailAddress })), StringComparison.Ordinal);
        Assert.StartsWith("No account", Error(CallRaw(server, "search_messages", new JsonObject { ["account"] = work.Id.Value.ToString(), ["query"] = "a" })), StringComparison.Ordinal);
        Assert.StartsWith("No folder", Error(CallRaw(server, "list_messages", new JsonObject { ["folder_id"] = workInbox })), StringComparison.Ordinal);
        Assert.StartsWith("No folder", Error(CallRaw(server, "get_message", new JsonObject { ["message_id"] = workMessage })), StringComparison.Ordinal);
        Assert.StartsWith("No account", Error(CallRaw(server, "list_rules", new JsonObject { ["account"] = work.EmailAddress })), StringComparison.Ordinal);

        // One call naming a message of the closed account changes nothing, not even the message it may touch.
        Call(server, "mark_read", new JsonObject { ["message_ids"] = new JsonArray(personalMessage), ["read"] = true });
        Assert.StartsWith("Unknown message", Error(CallRaw(server, "mark_read", new JsonObject { ["message_ids"] = new JsonArray(personalMessage, workMessage), ["read"] = false })), StringComparison.Ordinal);
        var kept = Call(server, "list_messages", new JsonObject { ["folder_id"] = personalInbox })["messages"]!.AsArray().Single(m => m!["id"]!.GetValue<long>() == personalMessage)!;
        Assert.False(kept["unread"]!.GetValue<bool>());

        // Read only: it is read, and every change is refused with what the account allows.
        policy.Limits[work.Id.Value] = AssistantAccess.Read;
        Assert.Equal("read", (string?)Call(server, "list_accounts", []).AsArray().Single(a => (string?)a!["address"] == work.EmailAddress)!["access"]);
        Assert.False(string.IsNullOrEmpty((string?)Call(server, "get_message", new JsonObject { ["message_id"] = workMessage })["subject"]));
        Assert.Contains("read only with this account", Error(CallRaw(server, "set_star", new JsonObject { ["message_ids"] = new JsonArray(workMessage) })), StringComparison.Ordinal);
        Assert.Contains("read only with this account", Error(CallRaw(server, "sync", new JsonObject { ["account"] = work.EmailAddress })), StringComparison.Ordinal);
        Assert.Contains("read only with this account", Error(CallRaw(server, "save_draft", new JsonObject { ["account"] = work.EmailAddress, ["subject"] = "Hello" })), StringComparison.Ordinal);
        Assert.Contains("read only with this account", Error(CallRaw(server, "reply", new JsonObject { ["message_id"] = workMessage, ["body"] = "Yes." })), StringComparison.Ordinal);
        Call(server, "set_star", new JsonObject { ["message_ids"] = new JsonArray(personalMessage) });

        // A limit never gives more than the general access.
        policy.Access = AssistantAccess.Read;
        policy.Limits[work.Id.Value] = AssistantAccess.Organize;
        Assert.Equal("read", (string?)Call(server, "list_accounts", []).AsArray().Single(a => (string?)a!["address"] == work.EmailAddress)!["access"]);
    }

    [AvaloniaFact]
    public void A_long_message_is_read_in_parts_and_the_images_of_its_body_are_given_as_images()
    {
        using var harness = new UiHarness();
        const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
        var body = string.Concat(Enumerable.Repeat("Floor plan, version 3. ", 11_000));
        harness.Server["INBOX"].Add("Architect", "plans@studio.example", "Floor plan", body, UiHarness.Now.AddMinutes(5),
            html: $"<p>Here is the plan:</p><img alt=\"plan\" src=\"data:image/png;base64,{Png}\"><p>{body}</p>");
        var account = UiHarness.Run(harness.AddAccountAsync);
        var (server, _, _) = Create(harness);
        Call(server, "sync", new JsonObject { ["account"] = account.EmailAddress });
        var found = Call(server, "search_messages", new JsonObject { ["account"] = account.EmailAddress, ["query"] = "subject:\"Floor plan\"" });
        var id = found["messages"]!.AsArray().Single()!["id"]!.GetValue<long>();

        // The text comes in parts, each saying where the next one starts.
        var first = Call(server, "get_message", new JsonObject { ["message_id"] = id, ["include_html"] = true });
        Assert.Equal(body.Length, first["text_length"]!.GetValue<int>());
        Assert.Equal(MailboxTools.MaxBodyLength, ((string)first["text"]!).Length);
        Assert.Equal(MailboxTools.MaxBodyLength, first["text_next_offset"]!.GetValue<int>());
        var last = Call(server, "get_message", new JsonObject { ["message_id"] = id, ["offset"] = 2 * MailboxTools.MaxBodyLength });
        Assert.Equal(body.Length - 2 * MailboxTools.MaxBodyLength, ((string)last["text"]!).Length);
        Assert.Null(last["text_next_offset"]);

        // The image is out of the HTML, listed, and given as an image.
        var html = (string)first["html"]!;
        Assert.Contains("src=\"shirmail-inline-image:0\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("base64", html, StringComparison.Ordinal);
        var image = Assert.Single(first["inline_images"]!.AsArray())!;
        Assert.Equal("image/png", (string?)image["type"]);
        Assert.Equal(Convert.FromBase64String(Png).Length, image["size"]!.GetValue<long>());

        var reply = CallRaw(server, "get_inline_image", new JsonObject { ["message_id"] = id, ["index"] = 0 });
        var content = reply["result"]!["content"]!.AsArray();
        Assert.False(reply["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("image", (string?)content[1]!["type"]);
        Assert.Equal("image/png", (string?)content[1]!["mimeType"]);
        Assert.Equal(Png, (string?)content[1]!["data"]);
        Assert.True(JsonNode.Parse((string)content[0]!["text"]!)!["base64_in_image"]!.GetValue<bool>());
        Assert.True(CallRaw(server, "get_inline_image", new JsonObject { ["message_id"] = id, ["index"] = 1 })["result"]!["isError"]!.GetValue<bool>());
    }

    [AvaloniaFact]
    public void A_message_is_sent_only_once_the_user_approves_it()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        var (server, policy, approvals) = Create(harness);
        var message = new JsonObject { ["account"] = account.EmailAddress, ["to"] = "lea@example.org", ["subject"] = "Lunch", ["body"] = "Tomorrow at noon?" };

        approvals.Answer = false;
        var refused = CallRaw(server, "send_message", message.DeepClone().AsObject());
        Assert.True(refused["result"]!["isError"]!.GetValue<bool>());
        Assert.Empty(harness.Smtp.Sent);
        var asked = Assert.Single(approvals.Sends);
        Assert.Equal("lea@example.org", asked.To);
        Assert.Equal("Tomorrow at noon?", asked.Body);

        approvals.Answer = true;
        var sent = Call(server, "send_message", message.DeepClone().AsObject());
        Assert.True(sent["sent"]!.GetValue<bool>() || sent["waiting_in_outbox"]!.GetValue<bool>());
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count == 1, "message sent");
        Assert.Contains("lea@example.org", harness.Smtp.Sent[0].Recipients);

        policy.ConfirmsSending = false;
        Call(server, "send_message", message.DeepClone().AsObject());
        Assert.Equal(2, approvals.Sends.Count);
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count == 2, "second message sent without a question");

        var invalid = CallRaw(server, "send_message", new JsonObject { ["account"] = account.EmailAddress, ["to"] = "not an address", ["subject"] = "s", ["body"] = "b" });
        Assert.True(invalid["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal(2, harness.Smtp.Sent.Count);
    }

    [AvaloniaFact]
    public void An_assistant_writes_checks_tries_and_saves_a_rule_script()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        var (server, policy, _) = Create(harness);
        Call(server, "sync", new JsonObject { ["account"] = account.EmailAddress });

        var reference = Call(server, "get_script_reference", []);
        Assert.Contains("actions.", reference.ToJsonString(), StringComparison.Ordinal);

        var broken = Call(server, "check_script", new JsonObject { ["script"] = "if (message.subject" });
        Assert.False(broken["valid"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace((string?)broken["error"]));

        const string script = "log('from ' + message.from); actions.flag();";
        Assert.True(Call(server, "check_script", new JsonObject { ["script"] = script })["valid"]!.GetValue<bool>());

        var inbox = Call(server, "list_folders", new JsonObject { ["account"] = account.EmailAddress }).AsArray().First(f => (string?)f!["role"] == "inbox")!;
        var id = Call(server, "list_messages", new JsonObject { ["folder_id"] = inbox["id"]!.GetValue<long>() })["messages"]![0]!["id"]!.GetValue<long>();
        var trial = Call(server, "test_script", new JsonObject { ["script"] = script, ["message_id"] = id });
        Assert.True(trial["ok"]!.GetValue<bool>());
        Assert.Equal("flag", (string?)trial["actions"]![0]!["action"]);
        Assert.StartsWith("from ", (string?)trial["log"]![0], StringComparison.Ordinal);
        var unchanged = Call(server, "get_message", new JsonObject { ["message_id"] = id });
        Assert.False(unchanged["starred"]!.GetValue<bool>());

        var rule = new JsonObject
        {
            ["name"] = "Star everything",
            ["enabled"] = true,
            ["match"] = "all",
            ["conditions"] = new JsonArray(),
            ["actions"] = new JsonArray(new JsonObject { ["action"] = "run_script", ["value"] = script }),
        };
        var saved = Call(server, "save_rule", new JsonObject { ["account"] = account.EmailAddress, ["rule"] = rule });
        var ruleId = saved["id"]!.GetValue<long>();
        var listed = Call(server, "list_rules", new JsonObject { ["account"] = account.EmailAddress }).AsArray();
        Assert.Equal("Star everything", (string?)listed.Single()!["name"]);

        policy.Access = AssistantAccess.Read;
        Assert.True(CallRaw(server, "delete_rule", new JsonObject { ["rule_id"] = ruleId })["result"]!["isError"]!.GetValue<bool>());
        policy.Access = AssistantAccess.Organize;
        Call(server, "delete_rule", new JsonObject { ["rule_id"] = ruleId });
        Assert.Empty(Call(server, "list_rules", new JsonObject { ["account"] = account.EmailAddress }).AsArray());

        var badScript = rule.DeepClone().AsObject();
        badScript["actions"] = new JsonArray(new JsonObject { ["action"] = "run_script", ["value"] = "while (" });
        Assert.True(CallRaw(server, "save_rule", new JsonObject { ["account"] = account.EmailAddress, ["rule"] = badScript })["result"]!["isError"]!.GetValue<bool>());
    }

    [AvaloniaFact]
    public void A_connection_is_served_line_by_line_and_a_line_too_long_is_answered_without_being_kept()
    {
        using var harness = new UiHarness();
        var (server, _, _) = Create(harness);
        var huge = new string('a', McpServer.MaxLineLength + 10);
        var input = new MemoryStream(Encoding.UTF8.GetBytes(
            """{"jsonrpc":"2.0","id":1,"method":"ping"}""" + "\r\n" +
            "\n" +
            "\"" + huge + "\"\n" +
            """[{"jsonrpc":"2.0","id":2,"method":"ping"},{"jsonrpc":"2.0","method":"notifications/initialized"}]""" + "\n" +
            """{"jsonrpc":"2.0","id":3,"method":"tools/list"}"""));
        var output = new MemoryStream();

        UiHarness.Run(() => server.RunAsync(input, output, CancellationToken.None));

        var replies = Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).ToList();
        Assert.Equal(4, replies.Count);
        Assert.Equal(1, (int?)replies[0]["id"]);
        Assert.Equal(-32700, (int?)replies[1]["error"]!["code"]);
        Assert.Equal(2, (int?)Assert.Single(replies[2].AsArray())!["id"]);
        Assert.Equal(3, (int?)replies[3]["id"]);
        Assert.Equal(0, harness.AssistantActivity.Connections);
    }

    // ---- Helpers --------------------------------------------------------------------------------

    internal sealed class Policy : IAssistantPolicy
    {
        public bool Enabled { get; set; } = true;

        public AssistantAccess Access { get; set; } = AssistantAccess.Full;

        /// <summary>The accounts with less than the general access (null: closed).</summary>
        public Dictionary<Guid, AssistantAccess?> Limits { get; } = [];

        public AssistantAccess? AccessFor(Guid account) =>
            Limits.TryGetValue(account, out var limit) ? (limit is { } access ? (AssistantAccess)Math.Min((int)access, (int)Access) : null) : Access;

        public bool ConfirmsSending { get; set; } = true;
    }

    internal sealed class Approvals : IAssistantApprovals
    {
        public bool Answer { get; set; }

        public List<SendApproval> Sends { get; } = [];

        public List<RemovalApproval> Removals { get; } = [];

        public Task<bool> ApproveSendAsync(SendApproval message, CancellationToken cancellationToken)
        {
            Sends.Add(message);
            return Task.FromResult(Answer);
        }

        public Task<bool> ApproveRemovalAsync(RemovalApproval removal, CancellationToken cancellationToken)
        {
            Removals.Add(removal);
            return Task.FromResult(Answer);
        }
    }

    internal static (McpServer Server, Policy Policy, Approvals Approvals) Create(UiHarness harness)
    {
        var policy = new Policy();
        var approvals = new Approvals();
        var services = new MailboxServices(
            new AccountQueries(harness.Accounts),
            harness.Queries,
            harness.Actions,
            harness.Folders,
            harness.Search,
            harness.Sync,
            harness.Composer,
            harness.Send,
            harness.QuoteTexts,
            harness.Snooze,
            harness.Senders,
            harness.Unsubscriber,
            harness.Downloads,
            harness.Rules,
            new Shirmail.Infrastructure.Scripting.JintRuleScriptEngine(),
            approvals,
            policy,
            harness.Time);
        var mailbox = new MailboxTools(services);
        var server = new McpServer([.. mailbox.All(), .. new RuleTools(services, mailbox).All()], policy, harness.AssistantActivity, "1.0.0", NullLogger<McpServer>.Instance);
        return (server, policy, approvals);
    }

    private static int _id;

    internal static JsonNode Rpc(McpServer server, string method, JsonObject parameters)
    {
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = Interlocked.Increment(ref _id), ["method"] = method, ["params"] = parameters };
        return UiHarness.Run(() => server.HandleLineAsync(request.ToJsonString(), CancellationToken.None))!;
    }

    internal static JsonNode CallRaw(McpServer server, string tool, JsonObject arguments) =>
        Rpc(server, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

    /// <summary>The result of a tool that must succeed.</summary>
    internal static JsonNode Call(McpServer server, string tool, JsonObject arguments)
    {
        var reply = CallRaw(server, tool, arguments);
        var text = (string?)reply["result"]!["content"]![0]!["text"];
        Assert.False(reply["result"]!["isError"]!.GetValue<bool>(), $"{tool}: {text}");
        return JsonNode.Parse(text!)!;
    }

    private static List<string> Names(McpServer server) =>
        [.. Rpc(server, "tools/list", [])["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!)];

    private static JsonNode Tool(McpServer server, string name) =>
        Rpc(server, "tools/list", [])["result"]!["tools"]!.AsArray().Single(t => (string?)t!["name"] == name)!;
}
