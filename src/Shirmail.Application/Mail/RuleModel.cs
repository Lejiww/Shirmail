// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.RegularExpressions;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>What a condition of a rule looks at in a message. The first three keep their stored values.</summary>
public enum RuleField
{
    From = 0,
    Subject = 1,
    To = 2,
    Cc = 3,

    /// <summary>To or Cc.</summary>
    AnyRecipient = 4,

    /// <summary>The domain of the sender's address ("example.org").</summary>
    SenderDomain = 5,

    /// <summary>The text of the message (downloaded when a rule needs it).</summary>
    Body = 6,

    HasAttachment = 7,

    /// <summary>The name of any attachment ("invoice.pdf").</summary>
    AttachmentName = 8,

    AttachmentCount = 9,

    /// <summary>The size of the message, in KB.</summary>
    Size = 10,

    /// <summary>How old the message is, in days.</summary>
    AgeDays = 11,

    /// <summary>A header named by the condition ("List-Id", "X-Priority"...).</summary>
    Header = 12,

    /// <summary>The message comes from a mailing list (it has a List-Id or List-Unsubscribe header).</summary>
    IsMailingList = 13,

    IsUnread = 14,
    IsFlagged = 15,

    /// <summary>The subject starts with a reply prefix (Re:, RE:, AW:, Réf...).</summary>
    IsReply = 16,

    /// <summary>A script decides: true when it returns a true value.</summary>
    Script = 17,
}

/// <summary>How a condition compares the field with its value.</summary>
public enum RuleOperator
{
    Contains,
    NotContains,
    Is,
    IsNot,
    StartsWith,
    EndsWith,

    /// <summary>A regular expression (case-insensitive, time-limited).</summary>
    Matches,
    IsEmpty,
    IsNotEmpty,
    GreaterThan,
    LessThan,
    IsTrue,
    IsFalse,
}

/// <summary>How the conditions of a group combine.</summary>
public enum RuleMatch
{
    /// <summary>Every condition (and).</summary>
    All,

    /// <summary>At least one (or).</summary>
    Any,

    /// <summary>None of them (not).</summary>
    None,
}

/// <summary>What a rule does to the messages it matches. The first six keep their stored values.</summary>
public enum RuleAction
{
    Move = 0,
    Archive = 1,
    Trash = 2,
    Spam = 3,
    MarkRead = 4,
    Flag = 5,
    MarkUnread = 6,
    Unflag = 7,

    /// <summary>Hidden until a number of hours later (the snooze of the list).</summary>
    Snooze = 8,

    /// <summary>A notification with a text of the user's ({subject}, {from} and {account} are replaced).</summary>
    Notify = 9,

    /// <summary>No new-mail notification for the message.</summary>
    Silence = 10,

    /// <summary>Forwarded to an address (sent mail, see the safeguards of <see cref="RuleMail"/>).</summary>
    Forward = 11,

    /// <summary>Answered with one of the user's templates (sent mail, see the safeguards of <see cref="RuleMail"/>).</summary>
    ReplyWithTemplate = 12,

    /// <summary>A script of the user's runs and asks for actions.</summary>
    RunScript = 13,

    /// <summary>The rules after this one are not looked at for the message.</summary>
    StopRules = 14,
}

/// <summary>
/// One condition: a field, an operator and a value (a text, a number, a regular expression, or a script).
/// <paramref name="Name"/> is the header looked at by <see cref="RuleField.Header"/>.
/// </summary>
public sealed record RuleCondition(RuleField Field, RuleOperator Operator, string Value = "", string? Name = null)
{
    public static bool IsText(RuleField field) => field is RuleField.From or RuleField.Subject or RuleField.To or RuleField.Cc
        or RuleField.AnyRecipient or RuleField.SenderDomain or RuleField.Body or RuleField.AttachmentName or RuleField.Header;

    public static bool IsNumber(RuleField field) => field is RuleField.Size or RuleField.AgeDays or RuleField.AttachmentCount;

    public static bool IsYesNo(RuleField field) => field is RuleField.HasAttachment or RuleField.IsMailingList or RuleField.IsUnread
        or RuleField.IsFlagged or RuleField.IsReply;

    /// <summary>The operators that make sense for a field.</summary>
    public static IReadOnlyList<RuleOperator> OperatorsFor(RuleField field) =>
        IsText(field) ? [RuleOperator.Contains, RuleOperator.NotContains, RuleOperator.Is, RuleOperator.IsNot, RuleOperator.StartsWith, RuleOperator.EndsWith, RuleOperator.Matches, RuleOperator.IsEmpty, RuleOperator.IsNotEmpty]
        : IsNumber(field) ? [RuleOperator.GreaterThan, RuleOperator.LessThan, RuleOperator.Is]
        : IsYesNo(field) ? [RuleOperator.IsTrue, RuleOperator.IsFalse]
        : [RuleOperator.IsTrue];

    /// <summary>The operator needs a value (a text, a number or a script).</summary>
    public bool NeedsValue => Operator is not (RuleOperator.IsEmpty or RuleOperator.IsNotEmpty or RuleOperator.IsTrue or RuleOperator.IsFalse) || Field == RuleField.Script;
}

/// <summary>
/// Conditions combined by <paramref name="Match"/>, with groups inside (each with its own way of combining): any
/// logic can be written, "from the bank and (subject contains invoice or has a PDF)". An empty group matches every
/// message.
/// </summary>
public sealed record RuleGroup(RuleMatch Match, IReadOnlyList<RuleCondition> Conditions, IReadOnlyList<RuleGroup> Groups)
{
    public static RuleGroup Empty { get; } = new(RuleMatch.All, [], []);

    public static RuleGroup Of(RuleMatch match, params RuleCondition[] conditions) => new(match, conditions, []);

    public bool IsEmpty => Conditions.Count == 0 && Groups.All(g => g.IsEmpty);

    /// <summary>Every condition, those of the groups inside included.</summary>
    public IEnumerable<RuleCondition> AllConditions => Conditions.Concat(Groups.SelectMany(g => g.AllConditions));

    /// <summary>A rule looking at these fields needs the text of the message (downloaded once).</summary>
    public bool NeedsContent => AllConditions.Any(c => c.Field is RuleField.Body or RuleField.Cc or RuleField.AnyRecipient or RuleField.AttachmentName or RuleField.AttachmentCount or RuleField.Script);

    /// <summary>A rule looking at these fields needs the headers of the message (read on the server).</summary>
    public bool NeedsHeaders => AllConditions.Any(c => c.Field is RuleField.Header or RuleField.IsMailingList or RuleField.Script);

    public bool Equivalent(RuleGroup other) =>
        other is not null && Match == other.Match && Conditions.SequenceEqual(other.Conditions)
        && Groups.Count == other.Groups.Count && Groups.Zip(other.Groups).All(p => p.First.Equivalent(p.Second));
}

/// <summary>
/// One action of a rule. <paramref name="Folder"/> is the target of <see cref="RuleAction.Move"/>;
/// <paramref name="Value"/> holds the hours of a snooze, the text of a notification, the address of a forward,
/// the template of a reply or the script to run.
/// </summary>
public sealed record RuleStep(RuleAction Action, FolderId? Folder = null, string Value = "")
{
    /// <summary>The action sends mail.</summary>
    public bool Sends => Action is RuleAction.Forward or RuleAction.ReplyWithTemplate;

    /// <summary>The action takes the message out of the inbox.</summary>
    public bool Moves => Action is RuleAction.Move or RuleAction.Archive or RuleAction.Trash or RuleAction.Spam;
}

/// <summary>What a rule knows of a message: its summary, and the rest when a condition asks for it.</summary>
public sealed record RuleFacts(MessageSummary Message, DateTimeOffset Now)
{
    /// <summary>The downloaded text, Cc and attachments (null: not needed, or not available).</summary>
    public MessageContent? Content { get; init; }

    /// <summary>The headers read on the server (null: not needed, or not available).</summary>
    public IReadOnlyList<HeaderField>? Headers { get; init; }

    /// <summary>The address of the account that received the message (for scripts).</summary>
    public string Account { get; init; } = string.Empty;

    /// <summary>The path of the folder the message is in (for scripts).</summary>
    public string FolderPath { get; init; } = string.Empty;
}

/// <summary>
/// Checks rule conditions against a message. Pure, apart from the scripts, which go to the port given. A
/// condition that cannot be checked (a field not available, a bad regular expression, a failing script) is false:
/// a rule never acts on a guess.
/// </summary>
public static class RuleEvaluator
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly string[] ReplyPrefixes = ["re:", "re :", "aw:", "sv:", "antw:", "réf:", "ref:", "rv:", "r:"];

    public static bool Matches(RuleGroup group, RuleFacts facts, Func<string, RuleFacts, bool>? script = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(facts);
        var results = group.Conditions.Select(c => Check(c, facts, script)).Concat(group.Groups.Select(g => Matches(g, facts, script)));
        return group.Match switch
        {
            RuleMatch.Any => group.IsEmpty || results.Any(r => r),
            RuleMatch.None => !results.Any(r => r),
            _ => results.All(r => r),
        };
    }

    public static bool Check(RuleCondition condition, RuleFacts facts, Func<string, RuleFacts, bool>? script = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(facts);
        var message = facts.Message;
        return condition.Field switch
        {
            RuleField.Script => script is not null && !string.IsNullOrWhiteSpace(condition.Value) && script(condition.Value, facts),
            RuleField.HasAttachment => YesNo(condition, message.HasAttachments || facts.Content?.Attachments.Count > 0),
            RuleField.IsUnread => YesNo(condition, message.IsUnread),
            RuleField.IsFlagged => YesNo(condition, message.IsFlagged),
            RuleField.IsReply => YesNo(condition, ReplyPrefixes.Any(p => message.Subject.TrimStart().StartsWith(p, StringComparison.OrdinalIgnoreCase))),
            RuleField.IsMailingList => facts.Headers is { } headers && YesNo(condition, headers.Any(h => h.Name.Equals("List-Id", StringComparison.OrdinalIgnoreCase) || h.Name.Equals("List-Unsubscribe", StringComparison.OrdinalIgnoreCase))),
            RuleField.Size => Number(condition, message.Size / 1024.0),
            RuleField.AgeDays => Number(condition, (facts.Now - message.Date).TotalDays),
            RuleField.AttachmentCount => facts.Content is { } content && Number(condition, content.Attachments.Count),
            _ => Texts(condition, facts) is { } texts && Text(condition, texts),
        };
    }

    /// <summary>The texts a text condition looks at (null: not available, the condition is false).</summary>
    private static IReadOnlyList<string>? Texts(RuleCondition condition, RuleFacts facts)
    {
        var message = facts.Message;
        static IEnumerable<string> Addresses(IEnumerable<MailboxAddress> list) => list.SelectMany(a => new[] { a.Address, a.Name ?? string.Empty });
        return condition.Field switch
        {
            RuleField.From => message.From is { } from ? [from.Address, from.Name ?? string.Empty] : [string.Empty],
            RuleField.Subject => [message.Subject],
            RuleField.To => [.. Addresses(message.To)],
            RuleField.Cc => facts.Content is { } content ? [.. Addresses(content.Cc)] : null,
            RuleField.AnyRecipient => facts.Content is { } content ? [.. Addresses(message.To.Concat(content.Cc))] : [.. Addresses(message.To)],
            RuleField.SenderDomain => [message.From?.Address is { } address && address.LastIndexOf('@') is var at and >= 0 ? address[(at + 1)..] : string.Empty],
            RuleField.Body => facts.Content is { } content ? [content.PlainText] : null,
            RuleField.AttachmentName => facts.Content is { } content ? [.. content.Attachments.Select(a => a.FileName)] : null,
            RuleField.Header => facts.Headers is { } headers && !string.IsNullOrWhiteSpace(condition.Name)
                ? [.. headers.Where(h => h.Name.Equals(condition.Name.Trim(), StringComparison.OrdinalIgnoreCase)).Select(h => h.Value)]
                : null,
            _ => null,
        };
    }

    private static bool YesNo(RuleCondition condition, bool value) => condition.Operator == RuleOperator.IsFalse ? !value : value;

    private static bool Number(RuleCondition condition, double value)
    {
        if (!double.TryParse(condition.Value.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var limit))
        {
            return false;
        }

        return condition.Operator switch
        {
            RuleOperator.GreaterThan => value > limit,
            RuleOperator.LessThan => value < limit,
            _ => Math.Abs(value - limit) < 0.5,
        };
    }

    /// <summary>
    /// Text operators over several texts (the addresses and names of the recipients, the names of the attachments):
    /// the positive ones hold when one text matches; "does not contain" and "is not" when none does. Several values
    /// can be given on separate lines or after semicolons ("a@x;b@y"): any of them will do.
    /// </summary>
    private static bool Text(RuleCondition condition, IReadOnlyList<string> texts)
    {
        var present = texts.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        switch (condition.Operator)
        {
            case RuleOperator.IsEmpty:
                return present.Count == 0;
            case RuleOperator.IsNotEmpty:
                return present.Count > 0;
            case RuleOperator.Matches:
                return TryRegex(condition.Value) is { } regex && present.Any(t => IsMatch(regex, t));
        }

        var values = Values(condition.Value);
        if (values.Count == 0)
        {
            return false;
        }

        bool One(string text, string value) => condition.Operator switch
        {
            RuleOperator.Contains or RuleOperator.NotContains => text.Contains(value, StringComparison.OrdinalIgnoreCase),
            RuleOperator.Is or RuleOperator.IsNot => text.Trim().Equals(value, StringComparison.OrdinalIgnoreCase),
            RuleOperator.StartsWith => text.TrimStart().StartsWith(value, StringComparison.OrdinalIgnoreCase),
            RuleOperator.EndsWith => text.TrimEnd().EndsWith(value, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

        var any = present.Any(t => values.Any(v => One(t, v)));
        return condition.Operator is RuleOperator.NotContains or RuleOperator.IsNot ? !any : any;
    }

    /// <summary>The values of a text condition: one per line or between semicolons, trimmed.</summary>
    public static IReadOnlyList<string> Values(string value) =>
        [.. (value ?? string.Empty).Split(['\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>A regular expression of the user's, or null when it is not valid.</summary>
    public static Regex? TryRegex(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        try
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool IsMatch(Regex regex, string text)
    {
        try
        {
            return regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
