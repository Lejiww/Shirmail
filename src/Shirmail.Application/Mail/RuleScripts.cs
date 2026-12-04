// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>An action a script asked for: its name ("move", "flag"...) and its argument (a folder, a text, hours).</summary>
public sealed record ScriptRequest(string Action, string Argument);

/// <summary>Why a script did not give a result.</summary>
public enum ScriptProblem
{
    None,

    /// <summary>The script is not valid JavaScript.</summary>
    Syntax,

    /// <summary>The script threw an error.</summary>
    Error,

    /// <summary>The script ran longer than allowed.</summary>
    Timeout,

    /// <summary>The script used more memory, statements or recursion than allowed.</summary>
    Limit,

    /// <summary>Scripts are not available in this build.</summary>
    Unavailable,
}

/// <summary>
/// What a script did: what it returned (true or false, for a condition), the actions it asked for, the lines it
/// logged, and why it failed (with the engine's own message, technical and in English, shown as is).
/// </summary>
public sealed record ScriptOutcome(bool Result, IReadOnlyList<ScriptRequest> Requests, IReadOnlyList<string> Log, ScriptProblem Problem = ScriptProblem.None, string? Detail = null)
{
    public static ScriptOutcome Failed(ScriptProblem problem, string? detail, IReadOnlyList<string>? log = null) => new(false, [], log ?? [], problem, detail);

    public bool Succeeded => Problem == ScriptProblem.None;
}

/// <summary>
/// The message as a script sees it: plain values only (texts, numbers, lists), never an object of the
/// application. Addresses are "Name &lt;address&gt;" texts and lists of them; headers are by lower-case name.
/// </summary>
public sealed record ScriptMessage(
    string Subject,
    string From,
    string FromAddress,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    string Date,
    string Body,
    bool HasAttachments,
    IReadOnlyList<ScriptAttachment> Attachments,
    long Size,
    bool IsUnread,
    bool IsFlagged,
    IReadOnlyDictionary<string, string> Headers,
    string Account,
    string Folder)
{
    /// <summary>What the script sees of <paramref name="facts"/>.</summary>
    public static ScriptMessage Of(RuleFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var message = facts.Message;
        static string Label(MailboxAddress a) => string.IsNullOrWhiteSpace(a.Name) ? a.Address : $"{a.Name.Trim()} <{a.Address}>";
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var header in facts.Headers ?? [])
        {
            headers.TryAdd(header.Name.ToLowerInvariant(), header.Value);
        }

        return new ScriptMessage(
            message.Subject,
            message.From is { } from ? Label(from) : string.Empty,
            message.From?.Address ?? string.Empty,
            [.. message.To.Select(Label)],
            [.. (facts.Content?.Cc ?? []).Select(Label)],
            message.Date.ToString("O", CultureInfo.InvariantCulture),
            facts.Content?.PlainText ?? message.Preview,
            message.HasAttachments || facts.Content?.Attachments.Count > 0,
            [.. (facts.Content?.Attachments ?? []).Select(a => new ScriptAttachment(a.FileName, a.ContentType, a.Size))],
            message.Size,
            message.IsUnread,
            message.IsFlagged,
            headers,
            facts.Account,
            facts.FolderPath);
    }
}

public sealed record ScriptAttachment(string Name, string Type, long Size);

/// <summary>
/// Port to the engine that runs the users' scripts (JavaScript, in a sandbox: no file, network, process or
/// application object, and limits of time, memory and statements). Synchronous and thread-safe: each run has its
/// own engine.
/// </summary>
public interface IRuleScriptEngine
{
    /// <summary>Compiles the script without running it: null when it is valid, else the engine's message.</summary>
    string? Check(string script);

    /// <summary>Runs <paramref name="script"/> on <paramref name="message"/>.</summary>
    ScriptOutcome Run(string script, ScriptMessage message, CancellationToken cancellationToken);
}

/// <summary>The names of the actions a script can ask for, and how they become steps of a rule.</summary>
public static class ScriptActions
{
    public static IReadOnlyList<string> Names { get; } =
        ["move", "archive", "trash", "spam", "markRead", "markUnread", "flag", "unflag", "snooze", "notify", "silence", "forward", "stop"];

    /// <summary>
    /// The step a script asked for, with its folder found by path or name (case ignored), or null when it is not
    /// known or its folder does not exist.
    /// </summary>
    public static RuleStep? ToStep(ScriptRequest request, IReadOnlyList<MailFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(folders);
        var argument = request.Argument?.Trim() ?? string.Empty;
        return request.Action switch
        {
            "move" => FindFolder(argument, folders) is { } folder ? new RuleStep(RuleAction.Move, folder.Id) : null,
            "archive" => new RuleStep(RuleAction.Archive),
            "trash" => new RuleStep(RuleAction.Trash),
            "spam" => new RuleStep(RuleAction.Spam),
            "markRead" => new RuleStep(RuleAction.MarkRead),
            "markUnread" => new RuleStep(RuleAction.MarkUnread),
            "flag" => new RuleStep(RuleAction.Flag),
            "unflag" => new RuleStep(RuleAction.Unflag),
            "snooze" => new RuleStep(RuleAction.Snooze, Value: argument),
            "notify" => new RuleStep(RuleAction.Notify, Value: argument),
            "silence" => new RuleStep(RuleAction.Silence),
            "forward" => new RuleStep(RuleAction.Forward, Value: argument),
            "stop" => new RuleStep(RuleAction.StopRules),
            _ => null,
        };
    }

    private static MailFolder? FindFolder(string name, IReadOnlyList<MailFolder> folders) =>
        folders.FirstOrDefault(f => f.Path.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? folders.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
