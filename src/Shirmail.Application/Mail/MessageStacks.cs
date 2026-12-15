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
/// One stack: what the messages sharing a sender, a domain, a kind, an address, a list or an account add up to,
/// with the newest of them. The messages themselves are read when the stack is opened (<see cref="StackDetails"/>).
/// <see cref="Key"/> is stable for the same grouping (pinning).
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711", Justification = "A stack of messages, the name of the page; not a stack collection.")]
public sealed record MessageStack(string Key, StackGrouping Grouping, StackRow Latest)
{
    /// <summary>Weeks of the rhythm shown on a stack's card.</summary>
    public const int Weeks = 12;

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

    public int Count { get; init; }

    public int Unread { get; init; }

    /// <summary>Space on the server (bytes).</summary>
    public long Size { get; init; }

    /// <summary>Messages the user answered.</summary>
    public int Answered { get; init; }

    /// <summary>Date of the oldest message.</summary>
    public DateTimeOffset First { get; init; }

    /// <summary>Messages per week over the last <see cref="Weeks"/> weeks, oldest week first.</summary>
    public IReadOnlyList<int> Weekly { get; init; } = new int[Weeks];

    /// <summary>The stack holds newsletters or mailing-list mail.</summary>
    public bool HasBulkMail { get; init; }

    /// <summary>Grouped by address: the address looks passed on (see <see cref="MessageStacks.ExposureOf"/>).</summary>
    public AddressExposure? Exposure { get; init; }

    public string PinKey => $"{Grouping}:{Key}";
}

/// <summary>What a stack's card lists: its newest messages, and who wrote in it (the latest first) out of how many senders.</summary>
public sealed record StackDetails(IReadOnlyList<StackRow> Messages, IReadOnlyList<StackSender> Senders, int SenderCount)
{
    /// <summary>The accounts that received the messages of the stack.</summary>
    public IReadOnlyList<AccountId> Accounts { get; init; } = [];
}

/// <summary>A message of a stack as the group actions need it: where it is and its marks.</summary>
public sealed record StackTarget(AccountId AccountId, MessageKey Key, FolderId FolderId, MessageMarks Flags)
{
    /// <summary>The sender's address (normalized), when the message has one: "Report spam" blocks it.</summary>
    public string? Sender { get; init; }
}

/// <summary>How many messages the Stacks page reads on this device, and how many of them have no kind yet.</summary>
public sealed record StackCoverage(int Messages, int Unsorted);

/// <summary>
/// What the Stacks page asks the cache: the folders read, the grouping, the filters, each account's own address
/// (grouping by address) and the present time (the weeks of the rhythm).
/// </summary>
public sealed record StackQuery(IReadOnlyList<FolderId> Folders, StackGrouping Grouping, IReadOnlyDictionary<AccountId, string> AccountAddresses, DateTimeOffset Now)
{
    /// <summary>Only messages received since then.</summary>
    public DateTimeOffset? Since { get; init; }

    public bool UnreadOnly { get; init; }
}

/// <summary>
/// An address the user gave out that several senders now write to: the first sender, and how many others
/// first wrote after it (Stacks grouped by address).
/// </summary>
public sealed record AddressExposure(StackSender FirstSender, int LaterSenders);

/// <summary>
/// The rules of the Stacks page: which stack a message belongs to, what a stack is called, in what order stacks
/// come. Pure: the cache does the grouping with <see cref="KeyOf"/>, whatever the number of messages.
/// </summary>
public static class MessageStacks
{
    /// <summary>Senders that must have first written after the first one before an address looks passed on.</summary>
    public const int ExposureLaterSenders = 3;

    /// <summary>Key of the stack of messages that were not addressed to one of the user's addresses (lists, copies).</summary>
    public const string OtherAddressKey = "*";

    /// <summary>
    /// The stacks as the page lists them: named, pinned ones first, then in <paramref name="order"/>.
    /// </summary>
    public static IReadOnlyList<MessageStack> Arrange(
        IEnumerable<MessageStack> stacks,
        StackOrder order,
        IReadOnlySet<string> pinned,
        IReadOnlyDictionary<AccountId, string> accountAddresses)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        ArgumentNullException.ThrowIfNull(pinned);
        ArgumentNullException.ThrowIfNull(accountAddresses);
        var described = stacks.Select(s => Describe(s, accountAddresses)).Select(s => s with { IsPinned = pinned.Contains(s.PinKey) });
        IOrderedEnumerable<MessageStack> sorted = described.OrderByDescending(s => s.IsPinned);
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
    /// <see cref="ExposureLaterSenders"/> of its <paramref name="senders"/> only began more than a day afterwards
    /// (<paramref name="later"/>). Null otherwise.
    /// </summary>
    public static AddressExposure? ExposureOf(string key, StackSender first, int senders, int later)
    {
        ArgumentNullException.ThrowIfNull(first);
        return key != OtherAddressKey && senders > ExposureLaterSenders && later >= ExposureLaterSenders ? new AddressExposure(first, later) : null;
    }

    /// <summary>A sender's address as stacks compare it.</summary>
    public static string? SenderOf(string? address) => string.IsNullOrWhiteSpace(address) ? null : address.Trim().ToLowerInvariant();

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
        return RecipientOf(message.To.Select(t => t.Address), accountAddress);
    }

    /// <summary>The user's address among the recipients of a message (see the other overload).</summary>
    public static string? RecipientOf(IEnumerable<string> recipients, string? accountAddress)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        if (string.IsNullOrWhiteSpace(accountAddress) || accountAddress.LastIndexOf('@') is not (> 0 and var at))
        {
            return null;
        }

        var own = accountAddress.Trim().ToLowerInvariant();
        var domain = own[(at + 1)..];
        var local = own[..at];
        string? sameDomain = null;
        foreach (var to in recipients)
        {
            var address = to.Trim().ToLowerInvariant();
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

    /// <summary>
    /// The stack a message belongs to under a grouping, or null when it belongs to none (no sender, no list, no file).
    /// <paramref name="accountAddresses"/> gives each account's own address (grouping by address).
    /// </summary>
    public static string? KeyOf(
        StackGrouping grouping,
        string? from,
        IEnumerable<string> recipients,
        MailKind kind,
        string? listId,
        AccountId accountId,
        bool hasAttachments,
        IReadOnlyDictionary<AccountId, string> accountAddresses)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(accountAddresses);
        var sender = SenderOf(from);
        return grouping switch
        {
            StackGrouping.Sender => sender,
            StackGrouping.Organization => OrganizationOf(sender),
            StackGrouping.Kind => ((int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture),
            StackGrouping.Address => RecipientOf(recipients, accountAddresses.GetValueOrDefault(accountId)) ?? OtherAddressKey,
            StackGrouping.MailingList => MailingList.Parse(listId)?.Id,
            StackGrouping.Account => accountId.Value.ToString(),
            StackGrouping.Attachments => hasAttachments ? sender : null,
            _ => null,
        };
    }

    private static MessageStack Describe(MessageStack stack, IReadOnlyDictionary<AccountId, string> accountAddresses)
    {
        var latest = stack.Latest;
        return stack.Grouping switch
        {
            StackGrouping.Sender or StackGrouping.Attachments => stack with { Address = stack.Key },
            StackGrouping.Organization => stack with { Name = stack.Key, Address = stack.Key },
            StackGrouping.Kind => stack with { Name = null, Kind = latest.Kind },
            StackGrouping.Address => stack with { Name = null, Address = stack.Key == OtherAddressKey ? null : stack.Key },
            StackGrouping.MailingList => stack with { Name = MailingList.Parse(latest.ListId)?.Name ?? stack.Key, Address = stack.Key },
            StackGrouping.Account => stack with { Name = null, AccountId = latest.AccountId, Address = accountAddresses.GetValueOrDefault(latest.AccountId) },
            _ => stack,
        };
    }
}
