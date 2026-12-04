// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

public enum SenderListKind
{
    /// <summary>Their mail goes to Spam.</summary>
    Blocked,

    /// <summary>Their mail is never spam: taken out of Spam back to the inbox.</summary>
    Allowed,
}

/// <summary>
/// A sender in the blocked or allowed list: an address (<c>ada@example.org</c>) or a whole domain
/// (<c>@example.org</c>, its subdomains included). Kept on this computer, for every account.
/// </summary>
public sealed record SenderRule(long Id, string Pattern, SenderListKind Kind, DateTimeOffset AddedAt)
{
    public bool IsDomain => Pattern.StartsWith('@');
}

public interface ISenderListStore
{
    Task<IReadOnlyList<SenderRule>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Adds the pattern to a list, or moves it there when it is in the other one.</summary>
    Task<SenderRule> SaveAsync(string pattern, SenderListKind kind, DateTimeOffset addedAt, CancellationToken cancellationToken);

    Task RemoveAsync(long id, CancellationToken cancellationToken);
}

public enum SenderRuleProblem
{
    None,

    /// <summary>Neither an address nor a domain.</summary>
    Invalid,
}

public sealed record SenderRuleResult(SenderRuleProblem Problem, SenderRule? Rule);

/// <summary>
/// Blocked and allowed senders: the lists themselves, learning from "Report spam" and "Not spam", and
/// sorting the mail they receive (blocked senders to Spam, allowed ones out of Spam).
/// </summary>
public sealed partial class SenderLists
{
    /// <summary>How many of the latest messages of the inbox and of Spam are sorted after each synchronization.</summary>
    public const int SortWindow = 500;

    private readonly ISenderListStore _store;
    private readonly IMailStore _mail;
    private readonly MessageActions _actions;
    private readonly TimeProvider _time;
    private readonly ILogger<SenderLists> _logger;

    public SenderLists(ISenderListStore store, IMailStore mail, MessageActions actions, TimeProvider time, ILogger<SenderLists> logger)
    {
        _store = store;
        _mail = mail;
        _actions = actions;
        _time = time;
        _logger = logger;
    }

    public Task<IReadOnlyList<SenderRule>> ListAsync(CancellationToken cancellationToken) => _store.ListAsync(cancellationToken);

    /// <summary>
    /// The pattern as stored: an address in lower case, or a domain as <c>@domain</c> ("example.org",
    /// "@example.org" and "*@example.org" all name the domain). Null when it is neither.
    /// </summary>
    public static string? Normalize(string? input)
    {
        var text = (input ?? string.Empty).Trim().Trim('<', '>').ToLowerInvariant();
        if (text.StartsWith("*@", StringComparison.Ordinal))
        {
            text = text[1..];
        }

        if (text.Length == 0 || text.Any(char.IsWhiteSpace))
        {
            return null;
        }

        var at = text.LastIndexOf('@');
        var domain = at >= 0 ? text[(at + 1)..] : text;
        if (!IsDomain(domain))
        {
            return null;
        }

        if (at <= 0)
        {
            return "@" + domain;
        }

        var parsed = ComposeRules.ParseRecipients(text);
        return parsed.IsValid && parsed.Addresses.Count == 1 ? parsed.Addresses[0].Address.ToLowerInvariant() : null;
    }

    private static bool IsDomain(string domain) =>
        domain.Length is > 2 and <= 253
        && domain.Contains('.', StringComparison.Ordinal)
        && !domain.StartsWith('.') && !domain.EndsWith('.')
        && !domain.Contains("..", StringComparison.Ordinal)
        && domain.All(c => char.IsLetterOrDigit(c) || c is '.' or '-');

    /// <summary>
    /// Which list a sender falls under: an address rule wins over a domain rule, a closer domain over a wider
    /// one, and at the same level "allowed" wins (a sender is never lost to Spam by an overlap). Null: neither.
    /// </summary>
    public static SenderListKind? Classify(IReadOnlyList<SenderRule> rules, string? address)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (string.IsNullOrWhiteSpace(address) || rules.Count == 0)
        {
            return null;
        }

        var sender = address.Trim().ToLowerInvariant();
        var exact = rules.Where(r => !r.IsDomain && r.Pattern == sender).ToList();
        if (exact.Count > 0)
        {
            return exact.Any(r => r.Kind == SenderListKind.Allowed) ? SenderListKind.Allowed : SenderListKind.Blocked;
        }

        var at = sender.LastIndexOf('@');
        var host = at >= 0 ? sender[(at + 1)..] : sender;
        var domains = rules
            .Where(r => r.IsDomain && (host == r.Pattern[1..] || host.EndsWith("." + r.Pattern[1..], StringComparison.Ordinal)))
            .GroupBy(r => r.Pattern.Length)
            .OrderByDescending(g => g.Key)
            .FirstOrDefault();
        return domains is null ? null
            : domains.Any(r => r.Kind == SenderListKind.Allowed) ? SenderListKind.Allowed
            : SenderListKind.Blocked;
    }

    public async Task<SenderRuleResult> AddAsync(string input, SenderListKind kind, CancellationToken cancellationToken)
    {
        if (Normalize(input) is not { } pattern)
        {
            return new SenderRuleResult(SenderRuleProblem.Invalid, null);
        }

        var rule = await _store.SaveAsync(pattern, kind, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        LogAdded(kind, rule.IsDomain);
        return new SenderRuleResult(SenderRuleProblem.None, rule);
    }

    /// <summary>"Report spam" blocks the senders, "Not spam" allows them (each moves from the other list if needed).</summary>
    public async Task LearnAsync(IEnumerable<string?> addresses, SenderListKind kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        foreach (var pattern in addresses.Select(Normalize).OfType<string>().Where(p => !p.StartsWith('@')).Distinct(StringComparer.Ordinal))
        {
            await _store.SaveAsync(pattern, kind, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }
    }

    public Task MoveAsync(SenderRule rule, SenderListKind kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return _store.SaveAsync(rule.Pattern, kind, _time.GetUtcNow(), cancellationToken);
    }

    public Task RemoveAsync(long id, CancellationToken cancellationToken) => _store.RemoveAsync(id, cancellationToken);

    /// <summary>
    /// Sorts the latest mail of an account by the lists: blocked senders leave the inbox for Spam, allowed ones
    /// leave Spam for the inbox (through the usual actions: offline queue, server first). Returns how many moved.
    /// </summary>
    public async Task<int> SortAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var rules = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
        if (rules.Count == 0)
        {
            return 0;
        }

        var moved = 0;
        if (await _mail.GetFolderByRoleAsync(accountId, SpecialFolder.Inbox, cancellationToken).ConfigureAwait(false) is { } inbox
            && await _mail.GetFolderByRoleAsync(accountId, SpecialFolder.Junk, cancellationToken).ConfigureAwait(false) is { } junk)
        {
            var blocked = (await _mail.GetMessagesAsync(inbox.Id, 0, SortWindow, false, cancellationToken).ConfigureAwait(false))
                .Where(m => Classify(rules, m.From?.Address) == SenderListKind.Blocked)
                .Select(m => m.Key)
                .ToList();
            if (blocked.Count > 0 && (await _actions.MarkSpamAsync(accountId, blocked, cancellationToken).ConfigureAwait(false)).Succeeded)
            {
                moved += blocked.Count;
            }

            var allowed = (await _mail.GetMessagesAsync(junk.Id, 0, SortWindow, false, cancellationToken).ConfigureAwait(false))
                .Where(m => Classify(rules, m.From?.Address) == SenderListKind.Allowed)
                .Select(m => m.Key)
                .ToList();
            if (allowed.Count > 0 && (await _actions.MarkNotSpamAsync(accountId, allowed, cancellationToken).ConfigureAwait(false)).Succeeded)
            {
                moved += allowed.Count;
            }
        }

        if (moved > 0)
        {
            LogSorted(accountId, moved);
        }

        return moved;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sender added to the {Kind} list (domain: {IsDomain})")]
    private partial void LogAdded(SenderListKind kind, bool isDomain);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sender lists moved {Count} messages of account {AccountId}")]
    private partial void LogSorted(AccountId accountId, int count);
}
