// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A new message as a notification may show it: who sent it, its subject and the beginning of its text, and, when a
/// rule took it out of the inbox, the folder it went to and that rule.
/// </summary>
public sealed record NewMailSample(string Sender, string Subject, string Preview)
{
    public string? Folder { get; init; }

    public string? Rule { get; init; }
}

/// <summary>
/// What pressing a notification opens: a folder of the account and, in it, a message. A message a rule moved has no
/// key in its new folder until that folder is read: it is then found by its Message-ID.
/// </summary>
public sealed record NotifiedMail(FolderId? Folder, MessageKey? Key = null, string? MessageId = null)
{
    private const string RouteKind = "mail";

    /// <summary>
    /// The Message-ID of the message of <see cref="Key"/>: moved to another folder since, the message has another
    /// key there and is found again by this.
    /// </summary>
    public string? KnownAs { get; init; }

    /// <summary>
    /// This target of <paramref name="account"/> as a text, kept with the notification where the application may
    /// have stopped before it is pressed.
    /// </summary>
    public string ToRoute(AccountId account) => string.Join(
        '|',
        RouteKind,
        account.Value.ToString("N"),
        Folder?.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        Key?.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        MessageId ?? KnownAs ?? string.Empty);

    /// <summary>Reads back a text written by <see cref="ToRoute"/>; false for anything else.</summary>
    public static bool TryParseRoute(string? route, out AccountId account, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out NotifiedMail? target)
    {
        account = default;
        target = null;
        var parts = (route ?? string.Empty).Split('|', 5);
        if (parts.Length != 5 || parts[0] != RouteKind || !Guid.TryParseExact(parts[1], "N", out var id)
            || !TryNumber(parts[2], out var folder) || !TryNumber(parts[3], out var key))
        {
            return false;
        }

        account = new AccountId(id);
        var header = parts[4].Length > 0 ? parts[4] : null;
        target = key is { } k
            ? new NotifiedMail(folder is { } inFolder ? new FolderId(inFolder) : null, new MessageKey(k)) { KnownAs = header }
            : new NotifiedMail(folder is { } f ? new FolderId(f) : null, null, header);
        return true;
    }

    private static bool TryNumber(string text, out long? value)
    {
        value = null;
        if (text.Length == 0)
        {
            return true;
        }

        if (!long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return false;
        }

        value = number;
        return true;
    }
}

/// <summary>A new-mail notification ready to show, and what pressing it opens (the message, or the account's inbox).</summary>
public sealed record NewMailAlert(string Title, string Body, NotifiedMail Target)
{
    /// <summary>The message is still where it arrived: the notification's buttons can act on it.</summary>
    public MessageKey? ActsOn => Target.MessageId is null ? Target.Key : null;
}

/// <summary>
/// The text of a new-mail notification: the account that received the mail (<see cref="Account.NameOrAddress"/>)
/// is its title, and the level of detail chosen in the settings says what its body adds (the same text for the examples of the settings).
/// A message a rule moved says where it went, and pressing its notification opens it there.
/// </summary>
public static class NewMailNotification
{
    /// <summary>At most this many senders or messages are named, the others are counted.</summary>
    public const int Named = 3;

    /// <summary>How much of the beginning of a message is shown.</summary>
    public const int PreviewLength = 120;

    /// <summary>
    /// The notification of the new messages of an account: those that stayed in the inbox (<paramref name="arrivals"/>)
    /// and those the rules moved (<paramref name="placed"/>); null when none is due (notifications off for the
    /// account, by its own settings or by those of all accounts). Senders saved in the contacts of the device
    /// (<paramref name="names"/>) are named as they are there.
    /// </summary>
    public static async Task<NewMailAlert?> PrepareAsync(MailQueries mail, Account account, Arrivals arrivals, IReadOnlyList<RulePlacement> placed, UserPreferences preferences, Localizer localizer, CancellationToken cancellationToken, ContactNames? names = null)
    {
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(arrivals);
        ArgumentNullException.ThrowIfNull(placed);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(localizer);
        preferences = preferences.ForAccount(account);
        var moved = placed.Where(p => p.IsNew && !p.Silenced).ToList();
        var count = arrivals.Count + moved.Count;
        if (count == 0 || !preferences.Notifies(NotificationKind.NewMail))
        {
            return null;
        }

        // Shirmail may have just been started by Android to check the mail: the contacts are still being read.
        if (names is not null)
        {
            await names.WhenLoadedAsync(cancellationToken).ConfigureAwait(false);
        }

        var folders = await mail.GetFoldersAsync(account.Id, cancellationToken).ConfigureAwait(false);
        var inbox = folders.FirstOrDefault(f => f.Role == SpecialFolder.Inbox);
        var newest = arrivals.Newest.Select(m => (Message: m, Placement: (RulePlacement?)null))
            .Concat(moved.Select(p => (p.Message, Placement: (RulePlacement?)p)))
            .OrderByDescending(n => n.Message.Date)
            .Take(Math.Min(count, Named))
            .ToList();

        string FolderName(FolderId id) => folders.FirstOrDefault(f => f.Id == id) is { } folder
            ? folder.IsSystem ? localizer[$"folder.role.{folder.Role}"] : folder.Name
            : string.Empty;

        var detail = preferences.NewMailDetail;
        var samples = detail == NotificationDetail.Account ? [] : newest.Select(n => new NewMailSample(n.Message.From is { } from ? names.LabelOf(from) : string.Empty, n.Message.Subject, n.Message.Preview)
        {
            Folder = n.Placement is { } p ? FolderName(p.Folder) : null,
            Rule = n.Placement?.Rule,
        }).ToList();
        var (title, body) = Compose(account.NameOrAddress, count, samples, detail, localizer, Math.Min(moved.Count, count));
        NotifiedMail target = count == 1 && newest.Count == 1
            ? newest[0].Placement is { } only
                ? new NotifiedMail(only.Folder, null, only.Message.MessageIdHeader)
                : new NotifiedMail(inbox?.Id, newest[0].Message.Key) { KnownAs = newest[0].Message.MessageIdHeader }
            : new NotifiedMail(inbox?.Id);
        return new NewMailAlert(title, body, target);
    }

    /// <summary>
    /// The notification of the snoozed messages of an account that are back, <paramref name="back"/> the newest first;
    /// null when none is due. It follows the settings of new mail: for who snoozed it, the message arrives now.
    /// </summary>
    public static async Task<NewMailAlert?> PrepareBackAsync(Account account, IReadOnlyList<MessageSummary> back, UserPreferences preferences, Localizer localizer, CancellationToken cancellationToken, ContactNames? names = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(back);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(localizer);
        preferences = preferences.ForAccount(account);
        if (back.Count == 0 || !preferences.Notifies(NotificationKind.NewMail))
        {
            return null;
        }

        if (names is not null)
        {
            await names.WhenLoadedAsync(cancellationToken).ConfigureAwait(false);
        }

        var samples = back.Take(Named).Select(m => new NewMailSample(m.From is { } from ? names.LabelOf(from) : string.Empty, m.Subject, m.Preview)).ToList();
        var (title, body) = Compose(account.NameOrAddress, back.Count, samples, preferences.NewMailDetail, localizer, snoozed: true);
        var folder = back.All(m => m.FolderId == back[0].FolderId) ? back[0].FolderId : (FolderId?)null;
        return new NewMailAlert(title, body, back.Count == 1 ? new NotifiedMail(folder, back[0].Key) { KnownAs = back[0].MessageIdHeader } : new NotifiedMail(folder));
    }

    /// <summary>What pressing the notification a rule asked for opens: the message, where it is now.</summary>
    public static NotifiedMail TargetOf(RuleNotice notice, FolderId? inbox)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return notice.MovedTo is { } moved
            ? new NotifiedMail(moved.Folder, null, moved.Message.MessageIdHeader)
            : new NotifiedMail(inbox, notice.Message);
    }

    /// <summary>
    /// The title and body of a notification of <paramref name="count"/> new messages, <paramref name="sorted"/> of
    /// them moved out of the inbox by the rules, or of messages that were <paramref name="snoozed"/> and are back.
    /// </summary>
    public static (string Title, string Body) Compose(string account, int count, IReadOnlyList<NewMailSample> newest, NotificationDetail detail, Localizer localizer, int sorted = 0, bool snoozed = false)
    {
        ArgumentNullException.ThrowIfNull(newest);
        ArgumentNullException.ThrowIfNull(localizer);
        var total = Math.Max(count, 1);
        var counted = localizer.Plural(snoozed ? "snooze.back" : "notify.count", total);
        string WithSorted(string text) => sorted > 0 ? text + "\n" + localizer.Plural("notify.sorted", Math.Min(sorted, total)) : text;
        if (detail == NotificationDetail.Account || newest.Count == 0)
        {
            return (account, WithSorted(counted));
        }

        var unknown = localizer["message.sender.unknown"];
        string Sender(NewMailSample sample) => string.IsNullOrWhiteSpace(sample.Sender) ? unknown : sample.Sender.Trim();
        string Subject(NewMailSample sample) => string.IsNullOrWhiteSpace(sample.Subject) ? localizer["message.subject.empty"] : sample.Subject.Trim();
        string? MovedTo(NewMailSample sample) => snoozed ? counted : sample.Folder is { Length: > 0 } folder
            ? string.IsNullOrWhiteSpace(sample.Rule)
                ? localizer.Format("notify.movedTo", ("folder", folder))
                : localizer.Format("notify.movedToByRule", ("folder", folder), ("rule", sample.Rule.Trim()))
            : null;

        if (detail == NotificationDetail.Sender)
        {
            var senders = newest.Select(Sender).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (total == 1)
            {
                var from = localizer.Format("notify.from", ("sender", senders[0]));
                return (account, MovedTo(newest[0]) is { } line ? from + "\n" + line : from);
            }

            var named = DisplayText.List(localizer, senders.Take(Named));
            if (snoozed)
            {
                return (account, counted + "\n" + localizer.Format("notify.from", ("sender", named)));
            }

            var others = Math.Max(0, total - Math.Min(Named, newest.Count));
            return (account, WithSorted(others > 0
                ? localizer.Plural("notify.countFromMore", others, ("messages", counted), ("senders", named))
                : localizer.Format("notify.countFrom", ("messages", counted), ("senders", named))));
        }

        if (total == 1)
        {
            var only = newest[0];
            var lines = new List<string> { localizer.Format("notify.message", ("sender", Sender(only)), ("subject", Subject(only))) };
            if (MovedTo(only) is { } movedTo)
            {
                lines.Add(movedTo);
            }

            var preview = Flatten(only.Preview);
            if (detail == NotificationDetail.Everything && preview.Length > 0)
            {
                lines.Add(DisplayText.Shorten(localizer, preview, PreviewLength));
            }

            return (account, string.Join('\n', lines));
        }

        var body = new List<string> { counted };
        body.AddRange(newest.Take(Named).Select(m => m.Folder is { Length: > 0 } folder
            ? localizer.Format("notify.messageIn", ("sender", Sender(m)), ("subject", Subject(m)), ("folder", folder))
            : localizer.Format("notify.message", ("sender", Sender(m)), ("subject", Subject(m)))));
        if (total > Named && newest.Count >= Named)
        {
            body.Add(localizer.Plural("notify.andMore", total - Named));
        }

        return (account, string.Join('\n', body));
    }

    /// <summary>The text on one line, its runs of spaces and line breaks made single spaces.</summary>
    private static string Flatten(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
