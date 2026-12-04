// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using Acornima;
using Jint;
using Jint.Runtime;
using Shirmail.Application.Mail;

namespace Shirmail.Infrastructure.Scripting;

/// <summary>
/// Runs the users' rule scripts with Jint, a JavaScript interpreter written in .NET, in a sandbox:
/// <list type="bullet">
/// <item>no .NET object is ever given to the script: the message goes in as JSON text and the actions come out as
/// JSON text, so the script sees plain JavaScript values only (no file, network, process or application object);</item>
/// <item>no <c>eval</c> nor <c>new Function</c>, strict mode;</item>
/// <item>limits of time (<see cref="Timeout"/>), memory, statements and recursion, and the caller's cancellation.</item>
/// </list>
/// The script is the body of a function: <c>message</c> describes the mail, <c>actions.move("Invoices")</c> and the
/// other actions of <see cref="ScriptActions.Names"/> ask for something, <c>log(...)</c> writes to the rules'
/// journal, and what it returns decides a condition (true or false). Each run has its own engine.
/// </summary>
public sealed class JintRuleScriptEngine : IRuleScriptEngine
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private const long MemoryLimit = 32L * 1024 * 1024;
    private const int StatementLimit = 1_000_000;
    private const int RecursionLimit = 100;
    private const int MaxRequests = 50;
    private const int MaxLogLines = 50;
    private const int MaxLogLength = 500;

    /// <summary>
    /// What every script gets: <c>message</c> (frozen), <c>actions</c> and <c>log</c>. The requests and the log are
    /// kept in closures the script cannot reach, and read back as JSON.
    /// </summary>
    private static readonly string Prelude = $$"""
        "use strict";
        const __shirmail = (() => {
          const requests = [];
          const lines = [];
          const deepFreeze = o => { Object.values(o).forEach(v => { if (v && typeof v === "object") deepFreeze(v); }); return Object.freeze(o); };
          const ask = name => (argument) => { if (requests.length < {{MaxRequests}}) requests.push([name, argument === undefined || argument === null ? "" : String(argument)]); };
          const actions = {};
          for (const name of {{JsonSerializer.Serialize(ScriptActions.Names)}}) actions[name] = ask(name);
          const log = (...values) => { if (lines.length < {{MaxLogLines}}) lines.push(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" ").slice(0, {{MaxLogLength}})); };
          return { message: deepFreeze(JSON.parse(__message)), actions: Object.freeze(actions), log, out: () => JSON.stringify({ requests, lines }) };
        })();
        """;

    public string? Check(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        try
        {
            Engine.PrepareScript(Wrap(script), strict: true);
            return null;
        }
        catch (ScriptPreparationException e)
        {
            return SyntaxMessage(e);
        }
    }

    public ScriptOutcome Run(string script, ScriptMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(message);
        Prepared<Acornima.Ast.Script> prepared;
        try
        {
            prepared = Engine.PrepareScript(Wrap(script), strict: true);
        }
        catch (ScriptPreparationException e)
        {
            return ScriptOutcome.Failed(ScriptProblem.Syntax, SyntaxMessage(e));
        }

        using var engine = new Engine(options => options
            .Strict()
            .DisableStringCompilation()
            .TimeoutInterval(Timeout)
            .LimitMemory(MemoryLimit)
            .MaxStatements(StatementLimit)
            .LimitRecursion(RecursionLimit)
            .CancellationToken(cancellationToken));

        engine.SetValue("__message", JsonSerializer.Serialize(ToJson(message)));
        bool result;
        try
        {
            engine.Execute(Prelude);
            var value = engine.Evaluate(prepared);
            result = TypeConverter.ToBoolean(value);
        }
        catch (ParseErrorException e)
        {
            return ScriptOutcome.Failed(ScriptProblem.Syntax, e.Message, Log(engine));
        }
        catch (JavaScriptException e)
        {
            return ScriptOutcome.Failed(ScriptProblem.Error, e.Message, Log(engine));
        }
        catch (TimeoutException)
        {
            return ScriptOutcome.Failed(ScriptProblem.Timeout, $"The script ran longer than {Timeout.TotalSeconds:0} s.", Log(engine));
        }
        catch (Exception e) when (e is MemoryLimitExceededException or StatementsCountOverflowException or RecursionDepthOverflowException)
        {
            return ScriptOutcome.Failed(ScriptProblem.Limit, e.Message, Log(engine));
        }
        catch (ExecutionCanceledException)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        var (requests, lines) = Output(engine);
        return new ScriptOutcome(result, requests, lines);
    }

    /// <summary>What the parser said ("Unexpected token '}' (&lt;anonymous&gt;:2:1)"), without the wrapping of the engine.</summary>
    private static string SyntaxMessage(ScriptPreparationException e) =>
        (e.InnerException?.Message ?? e.Message).Replace("<anonymous>:", "line ", StringComparison.Ordinal);

    /// <summary>The script as the body of a function, on the same first line, so that the engine's line numbers are the user's.</summary>
    private static string Wrap(string script) =>
        "((message, actions, log) => { " + script + "\n})(__shirmail.message, __shirmail.actions, __shirmail.log);";

    private static IReadOnlyList<string> Log(Engine engine)
    {
        try
        {
            return Output(engine).Lines;
        }
        catch (Exception e) when (e is JavaScriptException or JsonException or TimeoutException or MemoryLimitExceededException or StatementsCountOverflowException or ExecutionCanceledException)
        {
            return [];
        }
    }

    private static (IReadOnlyList<ScriptRequest> Requests, IReadOnlyList<string> Lines) Output(Engine engine)
    {
        var json = engine.Evaluate("typeof __shirmail === 'undefined' ? '{}' : __shirmail.out()").AsString();
        var output = JsonSerializer.Deserialize<OutputDto>(json, JsonOptions);
        var requests = (output?.Requests ?? []).Where(r => r.Count == 2).Select(r => new ScriptRequest(r[0], r[1])).ToList();
        return (requests, output?.Lines ?? []);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static Dictionary<string, object> ToJson(ScriptMessage m) => new()
    {
        ["subject"] = m.Subject,
        ["from"] = m.From,
        ["fromAddress"] = m.FromAddress,
        ["to"] = m.To,
        ["cc"] = m.Cc,
        ["date"] = m.Date,
        ["body"] = m.Body,
        ["hasAttachments"] = m.HasAttachments,
        ["attachments"] = m.Attachments.Select(a => new Dictionary<string, object> { ["name"] = a.Name, ["type"] = a.Type, ["size"] = a.Size }).ToList(),
        ["size"] = m.Size,
        ["isUnread"] = m.IsUnread,
        ["isFlagged"] = m.IsFlagged,
        ["headers"] = m.Headers,
        ["account"] = m.Account,
        ["folder"] = m.Folder,
    };

    private sealed record OutputDto(List<List<string>>? Requests, List<string>? Lines);
}
