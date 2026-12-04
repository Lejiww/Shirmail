// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Shirmail.Application.Mail;
using Shirmail.Infrastructure.Scripting;

namespace Shirmail.Infrastructure.Tests.Scripting;

/// <summary>The rule scripts: what they see, what they can ask for, and the sandbox around them.</summary>
public sealed class JintRuleScriptEngineTests
{
    private static readonly JintRuleScriptEngine Engine = new();

    private static ScriptMessage Message(string subject = "Invoice 11", string body = "Amount due: 42 EUR") => new(
        subject,
        "Power Co <billing@power.test>",
        "billing@power.test",
        ["Me <me@home.test>"],
        [],
        "2026-12-02T10:00:00.0000000+00:00",
        body,
        true,
        [new ScriptAttachment("invoice-11.pdf", "application/pdf", 12_000)],
        300_000,
        true,
        false,
        new Dictionary<string, string> { ["list-id"] = "<news.power.test>" },
        "me@home.test",
        "INBOX");

    private static ScriptOutcome Run(string script, ScriptMessage? message = null) =>
        Engine.Run(script, message ?? Message(), TestContext.Current.CancellationToken);

    [Fact]
    public void A_script_reads_the_message_and_returns_its_verdict()
    {
        Assert.True(Run("return message.subject.startsWith('Invoice') && message.attachments[0].name.endsWith('.pdf');").Result);
        Assert.True(Run("return /\\d+ EUR/.test(message.body) && message.headers['list-id'] !== undefined;").Result);
        Assert.False(Run("return message.size < 1000;").Result);
        Assert.False(Run("actions.flag();").Result); // nothing returned: false
    }

    [Fact]
    public void A_script_asks_for_actions_and_writes_to_the_journal()
    {
        var outcome = Run("""
            const amount = Number(message.body.match(/(\d+) EUR/)[1]);
            if (amount > 10) { actions.move("Invoices"); actions.flag(); actions.snooze(4); }
            log("amount", amount, { from: message.fromAddress });
            """);
        Assert.True(outcome.Succeeded);
        Assert.Equal([new ScriptRequest("move", "Invoices"), new ScriptRequest("flag", ""), new ScriptRequest("snooze", "4")], outcome.Requests);
        Assert.Equal(["amount 42 {\"from\":\"billing@power.test\"}"], outcome.Log);
    }

    [Fact]
    public void A_script_cannot_change_the_message_nor_the_actions()
    {
        var outcome = Run("message.subject = 'changed';");
        Assert.Equal(ScriptProblem.Error, outcome.Problem);
        Assert.Equal(ScriptProblem.Error, Run("actions.move = () => {};").Problem);
    }

    [Theory]
    [InlineData("return typeof System === 'undefined' && typeof importNamespace === 'undefined' && typeof require === 'undefined' && typeof fetch === 'undefined' && typeof XMLHttpRequest === 'undefined';")]
    [InlineData("return typeof __message === 'string' && typeof __shirmail === 'object';")]
    public void A_script_reaches_nothing_but_plain_javascript(string script) => Assert.True(Run(script).Result);

    [Theory]
    [InlineData("return eval('1 + 1') === 2;")]
    [InlineData("return new Function('return 1')() === 1;")]
    [InlineData("return log.constructor('return 1')() === 1;")]
    public void Code_built_from_text_is_refused(string script) => Assert.Equal(ScriptProblem.Error, Run(script).Problem);

    [Fact]
    public void A_script_that_runs_forever_is_stopped()
    {
        var watch = Stopwatch.StartNew();
        var outcome = Run("log('start'); while (true) {}");
        Assert.True(outcome.Problem is ScriptProblem.Timeout or ScriptProblem.Limit, outcome.Problem.ToString());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15));
        Assert.Equal(["start"], outcome.Log);
    }

    [Fact]
    public void Memory_and_recursion_are_limited()
    {
        Assert.Equal(ScriptProblem.Limit, Run("const a = []; while (true) a.push('x'.repeat(10000));").Problem);
        Assert.NotEqual(ScriptProblem.None, Run("const f = n => f(n + 1); f(0);").Problem);
    }

    [Fact]
    public void Errors_say_what_went_wrong()
    {
        var thrown = Run("throw new Error('no amount');");
        Assert.Equal(ScriptProblem.Error, thrown.Problem);
        Assert.Contains("no amount", thrown.Detail, StringComparison.Ordinal);
        Assert.Equal(ScriptProblem.Syntax, Run("if (").Problem);
        Assert.Null(Engine.Check("return message.subject.includes('a');"));
        Assert.NotNull(Engine.Check("return (;"));
    }

    [Fact]
    public void Requests_and_log_lines_are_limited()
    {
        var outcome = Run("for (let i = 0; i < 500; i++) { actions.flag(); log('x'.repeat(2000)); }");
        Assert.Equal(50, outcome.Requests.Count);
        Assert.Equal(50, outcome.Log.Count);
        Assert.All(outcome.Log, line => Assert.Equal(500, line.Length));
    }

    [Fact]
    public void A_cancelled_run_throws()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Engine.Run("while (true) {}", Message(), cancel.Token));
    }
}
