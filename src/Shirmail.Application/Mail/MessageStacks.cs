// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>What the messages of the Stacks page are grouped by.</summary>
public enum StackGrouping
{
    /// <summary>Each sender's address on its own.</summary>
    Sender,

    /// <summary>Everyone writing from the same domain.</summary>
    Organization,

    /// <summary>People, newsletters, notifications, mailing lists.</summary>
    Kind,

    /// <summary>Which of the user's addresses (or aliases) the message was sent to.</summary>
    Address,

    /// <summary>Each mailing list (List-Id), whoever posts.</summary>
    MailingList,

    /// <summary>One stack per mailbox.</summary>
    Account,

    /// <summary>Messages with files only, grouped by sender.</summary>
    Attachments,
}

/// <summary>Which stacks come first.</summary>
public enum StackOrder
{
    /// <summary>The stack that received the newest message first.</summary>
    Latest,

    /// <summary>The most unread messages first.</summary>
    Unread,

    /// <summary>The most messages first.</summary>
    Count,

    /// <summary>The most space on the server first.</summary>
    Size,
}

/// <summary>Which folders the Stacks page reads.</summary>
public enum StackScope
{
    /// <summary>The inbox of every account.</summary>
    Inboxes,

    /// <summary>Every folder but Sent, Drafts, Trash and Spam.</summary>
    AllMail,
}

/// <summary>How far back the Stacks page looks.</summary>
public enum StackPeriod
{
    Any,
    Week,
    Month,
    Year,
}

/// <summary>A cached message as the Stacks page reads it: its summary, its account and its kind of mail.</summary>
public sealed record StackRow(MessageSummary Message, AccountId AccountId, MailKind Kind, string? ListId);

/// <summary>One sender inside a stack (Stacks grouped by kind, address or organization).</summary>
public sealed record StackSender(string Address, string? Name, int Count, int Unread, DateTimeOffset First, DateTimeOffset Last)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Address : Name;
}

/// <summary>
/// One stack: the messages that share a sender, a domain, a kind, an address, a list or an account,
/// newest first. <see cref="Key"/> is stable for the same grouping (pinning).
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711", Justification = "A stack of messages, the name of the page; not a stack collection.")]
public sealed record MessageStack(string Key, StackGrouping Grouping, IReadOnlyList<StackRow> Messages)
{
    /// <summary>Name of the stack when it has one: the sender's name, the list's name, the domain.</summary>
    public string? Name { get; init; }

    /// <summary>The address, domain or list identifier the stack stands for (none for a kind or an account).</summary>
    public string? Address { get; init; }

    /// <summary>The kind of mail, when the stack is a kind.</summary>
    public MailKind Kind { get; init; }

    /// <summary>The account, when the stack is an account.</summary>
    public AccountId? AccountId { get; init; }

    /// <summary>Kept at the top of the list by the user.</summary>
    public bool IsPinned { get; init; }

    public StackRow Latest => Messages[0];

    public int Count => Messages.Count;

    public int Unread => Messages.Count(m => m.Message.IsUnread);

    public long Size => Messages.Sum(m => m.Message.Size);

    /// <summary>Messages the user answered.</summary>
    public int Answered => Messages.Count(m => m.Message.Flags.HasFlag(MessageMarks.Answered));

    public DateTimeOffset First => Messages[^1].Message.Date;

    public string PinKey => $"{Grouping}:{Key}";

    /// <summary>Everyone who wrote in this stack, the latest first.</summary>
    public IReadOnlyList<StackSender> Senders() =>
        [.. Messages.Where(m => m.Message.From is not null)
            .GroupBy(m => m.Message.From!.Address.Trim().ToLowerInvariant())
            .Select(g => new StackSender(
                g.Key,
                g.Select(m => m.Message.From!.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
                g.Count(),
                g.Count(m => m.Message.IsUnread),
                g.Min(m => m.Message.Date),
                g.Max(m => m.Message.Date)))
            .OrderByDescending(s => s.Last)];

    /// <summary>Messages per week over the last <paramref name="weeks"/> weeks, oldest week first.</summary>
    public IReadOnlyList<int> Weekly(DateTimeOffset now, int weeks = 12)
    {
        var counts = new int[weeks];
        foreach (var row in Messages)
        {
            var age = (int)Math.Floor((now - row.Message.Date).TotalDays / 7);
            if (age >= 0 && age < weeks)
            {
                counts[weeks - 1 - age]++;
            }
        }

        return counts;
    }
}

/// <summary>
/// An address the user gave out that many senders now write to: the first sender, and how many others
/// first wrote after it. The address was probably passed on (Stacks grouped by address).
/// </summary>
public sealed record AddressExposure(StackSender FirstSender, int LaterSenders);

/// <summary>Groups cached messages into stacks (the Stacks page). Pure: everything it needs is given.</summary>
public static class MessageStacks
{
    /// <summary>The most messages read for the Stacks page, newest first.</summary>
    public const int MaxRows = 50_000;

    /// <summary>Senders that must have first written after the first one before an address looks passed on.</summary>
    public const int ExposureLaterSenders = 3;

    /// <summary>Key of the stack of messages that were not addressed to one of the user's addresses (lists, copies).</summary>
    public const string OtherAddressKey = "*";

    /// <summary>
    /// The stacks of <paramref name="rows"/>: grouped by <paramref name="grouping"/>, pinned ones first, then in
    /// <paramref name="order"/>. <paramref name="accountAddresses"/> gives each account's own address (grouping by address).
    /// </summary>
    public static IReadOnlyList<MessageStack> Build(
        IEnumerable<StackRow> rows,
        StackGrouping grouping,
        StackOrder order,
        IReadOnlySet<string> pinned,
        IReadOnlyDictionary<AccountId, string> accountAddresses)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(pinned);
        ArgumentNullException.ThrowIfNull(accountAddresses);
        var stacks = new List<MessageStack>();
        foreach (var group in rows.Select(r => (Row: r, Key: KeyOf(r, grouping, accountAddresses)))
                     .Where(x => x.Key is not null)
                     .GroupBy(x => x.Key!, StringComparer.Ordinal))
        {
            var messages = group.Select(x => x.Row).OrderByDescending(r => r.Message.Date).ThenByDescending(r => r.Message.Key.Value).ToList();
            var stack = Describe(new MessageStack(group.Key, grouping, messages), accountAddresses);
            stacks.Add(stack with { IsPinned = pinned.Contains(stack.PinKey) });
        }

        IOrderedEnumerable<MessageStack> sorted = stacks.OrderByDescending(s => s.IsPinned);
        sorted = order switch
        {
            StackOrder.Unread => sorted.ThenByDescending(s => s.Unread).ThenByDescending(s => s.Latest.Message.Date),
            StackOrder.Count => sorted.ThenByDescending(s => s.Count).ThenByDescending(s => s.Latest.Message.Date),
            StackOrder.Size => sorted.ThenByDescending(s => s.Size).ThenByDescending(s => s.Latest.Message.Date),
            _ => sorted.ThenByDescending(s => s.Latest.Message.Date),
        };
        return [.. sorted.ThenBy(s => s.Key, StringComparer.Ordinal)];
    }

    /// <summary>
    /// For a stack of one of the user's addresses: the sender who first wrote to it, when at least
    /// <see cref="ExposureLaterSenders"/> other senders only began afterwards. Null otherwise.
    /// </summary>
    public static AddressExposure? Exposure(MessageStack stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        if (stack.Grouping != StackGrouping.Address || stack.Key == OtherAddressKey)
        {
            return null;
        }

        var senders = stack.Senders().OrderBy(s => s.First).ToList();
        if (senders.Count <= ExposureLaterSenders)
        {
            return null;
        }

        var first = senders[0];
        var later = senders.Count(s => s.First > first.First.AddDays(1));
        return later >= ExposureLaterSenders ? new AddressExposure(first, later) : null;
    }

    /// <summary>The domain people write from, without the mail servers' own prefixes (mail.example.org is example.org).</summary>
    public static string? OrganizationOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.LastIndexOf('@') is not (>= 0 and var at) || at == address.Length - 1)
        {
            return null;
        }

        var labels = address[(at + 1)..].Trim().TrimEnd('.').ToLowerInvariant().Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length <= 2)
        {
            return string.Join('.', labels);
        }

        // example.co.uk, example.com.au: a short second level under a country code keeps three labels.
        var keep = labels[^1].Length == 2 && labels[^2].Length <= 3 ? 3 : 2;
        return string.Join('.', labels[^Math.Min(keep, labels.Length)..]);
    }

    /// <summary>The user's address a message was sent to: the account's address, an alias of it (+tag), or one of its domain.</summary>
    public static string? RecipientOf(MessageSummary message, string? accountAddress)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(accountAddress) || accountAddress.LastIndexOf('@') is not (> 0 and var at))
        {
            return null;
        }

        var own = accountAddress.Trim().ToLowerInvariant();
        var domain = own[(at + 1)..];
        var local = own[..at];
        string? sameDomain = null;
        foreach (var to in message.To)
        {
            var address = to.Address.Trim().ToLowerInvariant();
            if (address == own)
            {
                return address;
            }

            if (address.EndsWith("@" + domain, StringComparison.Ordinal))
            {
                var toLocal = address[..address.LastIndexOf('@')];
                if (toLocal.StartsWith(local + "+", StringComparison.Ordinal))
                {
                    return address;
                }

                sameDomain ??= address;
            }
        }

        // A domain shared by many people (a big provider) says nothing about who received the message.
        return sameDomain is not null && !IsSharedDomain(domain) ? sameDomain : null;
    }

    private static readonly HashSet<string> SharedDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "gmail.com", "googlemail.com", "outlook.com", "hotmail.com", "live.com", "msn.com", "yahoo.com", "icloud.com", "me.com",
        "aol.com", "gmx.com", "gmx.de", "gmx.fr", "web.de", "orange.fr", "free.fr", "laposte.net", "sfr.fr", "proton.me", "protonmail.com",
    };

    private static bool IsSharedDomain(string domain) => SharedDomains.Contains(domain);

    private static string? KeyOf(StackRow row, StackGrouping grouping, IReadOnlyDictionary<AccountId, string> accountAddresses)
    {
        var from = row.Message.From?.Address.Trim().ToLowerInvariant();
        return grouping switch
        {
            StackGrouping.Sender => string.IsNullOrEmpty(from) ? null : from,
            StackGrouping.Organization => OrganizationOf(from),
            StackGrouping.Kind => ((int)row.Kind).ToString(System.Globalization.CultureInfo.InvariantCulture),
            StackGrouping.Address => RecipientOf(row.Message, accountAddresses.GetValueOrDefault(row.AccountId)) ?? OtherAddressKey,
            StackGrouping.MailingList => MailingList.Parse(row.ListId)?.Id,
            StackGrouping.Account => row.AccountId.Value.ToString(),
            StackGrouping.Attachments => row.Message.HasAttachments && !string.IsNullOrEmpty(from) ? from : null,
            _ => null,
        };
    }

    private static MessageStack Describe(MessageStack stack, IReadOnlyDictionary<AccountId, string> accountAddresses)
    {
        var latest = stack.Latest;
        var name = stack.Messages.Select(m => m.Message.From?.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        return stack.Grouping switch
        {
            StackGrouping.Sender or StackGrouping.Attachments => stack with { Name = name, Address = stack.Key },
            StackGrouping.Organization => stack with { Name = stack.Key, Address = stack.Key },
            StackGrouping.Kind => stack with { Kind = latest.Kind },
            StackGrouping.Address => stack with { Address = stack.Key == OtherAddressKey ? null : stack.Key },
            StackGrouping.MailingList => stack with
            {
                Name = stack.Messages.Select(m => MailingList.Parse(m.ListId)?.Name).FirstOrDefault(n => n is not null) ?? stack.Key,
                Address = stack.Key,
            },
            StackGrouping.Account => stack with { AccountId = latest.AccountId, Address = accountAddresses.GetValueOrDefault(latest.AccountId) },
            _ => stack,
        };
    }
}
