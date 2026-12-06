// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A new message as a notification may show it: who sent it, its subject and the beginning of its text.</summary>
public sealed record NewMailSample(string Sender, string Subject, string Preview);

/// <summary>A new-mail notification ready to show, and what pressing it opens (the message, or the account's inbox).</summary>
public sealed record NewMailAlert(string Title, string Body, FolderId? Inbox, MessageKey? Opened);

/// <summary>
/// The text of a new-mail notification: the address of the account that received the mail is its title, and the
/// level of detail chosen in the settings says what its body adds (the same text for the examples of the settings).
/// </summary>
public static class NewMailNotification
{
    /// <summary>At most this many senders or messages are named, the others are counted.</summary>
    public const int Named = 3;

    /// <summary>How much of the beginning of a message is shown.</summary>
    public const int PreviewLength = 120;

    /// <summary>
    /// The notification of <paramref name="count"/> new messages of an account, read from the local copy just
    /// synchronized; null when none is due (notifications off for the application or for the account).
    /// </summary>
    public static async Task<NewMailAlert?> PrepareAsync(MailQueries mail, Account account, int count, UserPreferences preferences, Localizer localizer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(preferences);
        if (count <= 0 || !preferences.NotificationsEnabled || !account.NotifyNewMail)
        {
            return null;
        }

        var inbox = (await mail.GetFoldersAsync(account.Id, cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => f.Role == SpecialFolder.Inbox);
        IReadOnlyList<MessageSummary> newest = inbox is null ? []
            : [.. (await mail.GetMessagesAsync(inbox.Id, 0, Math.Min(count, Named), cancellationToken).ConfigureAwait(false)).Where(m => m.IsUnread)];
        var detail = preferences.NewMailDetail;
        var samples = detail == NotificationDetail.Account ? [] : newest.Select(m => new NewMailSample(m.From?.Label ?? string.Empty, m.Subject, m.Preview)).ToList();
        var (title, body) = Compose(account.EmailAddress, count, samples, detail, localizer);
        return new NewMailAlert(title, body, inbox?.Id, count == 1 && newest.Count == 1 ? newest[0].Key : null);
    }

    public static (string Title, string Body) Compose(string address, int count, IReadOnlyList<NewMailSample> newest, NotificationDetail detail, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(newest);
        ArgumentNullException.ThrowIfNull(localizer);
        var total = Math.Max(count, 1);
        var counted = localizer.Plural("notify.count", total);
        if (detail == NotificationDetail.Account || newest.Count == 0)
        {
            return (address, counted);
        }

        var unknown = localizer["message.sender.unknown"];
        string Sender(NewMailSample sample) => string.IsNullOrWhiteSpace(sample.Sender) ? unknown : sample.Sender.Trim();
        string Subject(NewMailSample sample) => string.IsNullOrWhiteSpace(sample.Subject) ? localizer["message.subject.empty"] : sample.Subject.Trim();

        if (detail == NotificationDetail.Sender)
        {
            var senders = newest.Select(Sender).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (total == 1)
            {
                return (address, localizer.Format("notify.from", ("sender", senders[0])));
            }

            var named = DisplayText.List(localizer, senders.Take(Named));
            var others = Math.Max(0, total - Math.Min(Named, newest.Count));
            return (address, others > 0
                ? localizer.Plural("notify.countFromMore", others, ("messages", counted), ("senders", named))
                : localizer.Format("notify.countFrom", ("messages", counted), ("senders", named)));
        }

        if (total == 1)
        {
            var only = newest[0];
            var lines = new List<string> { localizer.Format("notify.message", ("sender", Sender(only)), ("subject", Subject(only))) };
            var preview = Flatten(only.Preview);
            if (detail == NotificationDetail.Everything && preview.Length > 0)
            {
                lines.Add(DisplayText.Shorten(localizer, preview, PreviewLength));
            }

            return (address, string.Join('\n', lines));
        }

        var body = new List<string> { counted };
        body.AddRange(newest.Take(Named).Select(m => localizer.Format("notify.message", ("sender", Sender(m)), ("subject", Subject(m)))));
        if (total > Named && newest.Count >= Named)
        {
            body.Add(localizer.Plural("notify.andMore", total - Named));
        }

        return (address, string.Join('\n', body));
    }

    /// <summary>The text on one line, its runs of spaces and line breaks made single spaces.</summary>
    private static string Flatten(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
