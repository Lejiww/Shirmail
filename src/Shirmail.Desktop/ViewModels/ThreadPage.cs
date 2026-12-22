// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Contacts;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>What a card of a conversation asks for.</summary>
public enum ThreadAction
{
    Reply,
    ReplyAll,
    Forward,
}

/// <summary>Reply, reply all or forward a message of the conversation, with its loaded content.</summary>
public sealed class ThreadActionEventArgs(MessageItemViewModel item, ReadingViewModel reading, ThreadAction action) : EventArgs
{
    public MessageItemViewModel Item { get; } = item;

    public ReadingViewModel Reading { get; } = reading;

    public ThreadAction Action { get; } = action;
}

/// <summary>An attachment of a card: its position in the message, never its content.</summary>
public sealed record ThreadPageFile(int Index, string Name, string Size, string Kind, string KindBrushKey, bool Risky, string Tip);

/// <summary>
/// A card of the conversation page (<c>reader.js</c>), or the line that stands for older messages
/// (<see cref="Kind"/> <c>older</c>). Texts are already translated; <see cref="Html"/> is the sanitized
/// markup, as for a single message.
/// </summary>
public sealed record ThreadPageItem(
    string Kind,
    string Id,
    string Sender,
    string Address,
    string Initial,
    string AvatarBrushKey,
    string Date,
    string FullDate,
    string Recipients,
    string Snippet,
    bool Expanded,
    bool Focused,
    bool Unread,
    string State,
    string? Html,
    string? Text,
    string? Error,
    string? ImagesNotice,
    IReadOnlyList<ThreadPageFile> Files)
{
    /// <summary>The S/MIME state of the message (encryption, signature, identity), one line each; empty when it has none.</summary>
    public IReadOnlyList<ThreadPageNote> Security { get; init; } = [];
}

/// <summary>A line of the S/MIME state of a card: its words and how it is shown (good, neutral, warning, danger).</summary>
public sealed record ThreadPageNote(string Text, string Severity);

/// <summary>Texts of the page around the cards, in the language of the interface.</summary>
public sealed record ThreadPageTexts(
    string Count,
    string ExpandAll,
    string CollapseAll,
    string Reply,
    string ReplyAll,
    string Forward,
    string LoadImages,
    string Loading,
    string Open,
    string Save,
    string Attachments,
    string ShowQuoted,
    string HideQuoted,
    string Toggle);

/// <summary>The conversation page: every message in order, oldest first.</summary>
public sealed record ThreadPageModel(string ConversationId, bool Actions, IReadOnlyList<ThreadPageItem> Items, ThreadPageTexts Texts);

/// <summary>
/// Builds the conversation shown in the reader page from the reading pane: the message selected in
/// the list (expanded unless the user folded it) and the others of the conversation, each with its
/// own state. Presentation only: what is loaded and how comes from <see cref="ReadingViewModel"/>.
/// </summary>
public static class ThreadPage
{
    /// <summary>Older collapsed messages are folded into one line from this many on (the first one stays).</summary>
    internal const int FoldFrom = 3;

    public static string IdOf(MessageKey key) => key.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static ThreadPageModel Build(ReadingViewModel reading, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(localizer);
        var account = reading.ShownAccount;
        var names = reading.ContactNames;
        var message = reading.Message ?? throw new InvalidOperationException("No message is shown.");
        var items = new List<ThreadPageItem>();

        var earlier = reading.Earlier.ToList();
        var folded = reading.OlderShown ? 0 : FoldedCount(earlier);
        for (var i = 0; i < earlier.Count; i++)
        {
            if (folded > 0 && i == 1)
            {
                items.Add(Older(folded, localizer));
                i += folded - 1;
                continue;
            }

            items.Add(Entry(earlier[i], account, localizer, names));
        }

        items.Add(Card(message, reading, account, localizer, names, reading.IsFocusExpanded, focused: true, DisplayFormat.FullDate(message.Summary.Date, localizer)));
        items.AddRange(reading.Later.Select(e => Entry(e, account, localizer, names)));

        var count = reading.Earlier.Count + reading.Later.Count + 1;
        var texts = new ThreadPageTexts(
            localizer.Plural("reading.thread.count", count),
            localizer["reading.thread.expandAll"],
            localizer["reading.thread.collapseAll"],
            localizer["reading.reply"],
            localizer["reading.replyAll"],
            localizer["reading.forward"],
            localizer["reading.remoteImages.load"],
            localizer["reading.loading"],
            localizer["attachment.open"],
            localizer["attachment.preview.save"],
            localizer["reading.thread.attachments"],
            localizer["reading.thread.showQuoted"],
            localizer["reading.thread.hideQuoted"],
            localizer["reading.conversation.toggle"]);
        return new ThreadPageModel(IdOf(message.Key), reading.HasActionHandler, items, texts);
    }

    /// <summary>Collapsed messages right after the first one, before the last two earlier messages.</summary>
    internal static int FoldedCount(IReadOnlyList<ConversationEntryViewModel> earlier)
    {
        var folded = 0;
        for (var i = 1; i < earlier.Count - 2 && !earlier[i].IsExpanded; i++)
        {
            folded++;
        }

        return folded >= FoldFrom ? folded : 0;
    }

    private static ThreadPageItem Older(int count, Localizer localizer) =>
        new("older", "older", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
            localizer.Plural("reading.thread.older", count), false, false, false, "loaded", null, null, null, null, []);

    private static ThreadPageItem Entry(ConversationEntryViewModel entry, Account account, Localizer localizer, ContactNames? names) =>
        entry.Reading is { } reading && entry.IsExpanded
            ? Card(entry.Item, reading, account, localizer, names, expanded: true, focused: false, entry.DateText)
            : Card(entry.Item, null, account, localizer, names, entry.IsExpanded, focused: false, entry.DateText);

    private static ThreadPageItem Card(MessageItemViewModel item, ReadingViewModel? reading, Account account, Localizer localizer, ContactNames? names, bool expanded, bool focused, string fullDate)
    {
        var summary = item.Summary;
        var state = reading?.State switch
        {
            ReadingState.Loaded => "loaded",
            ReadingState.Unavailable => "unavailable",
            _ => "loading",
        };
        var loaded = state == "loaded" && reading is not null;
        return new ThreadPageItem(
            "message",
            IdOf(item.Key),
            item.Sender,
            summary.From?.Address ?? string.Empty,
            item.Initial,
            item.AvatarBrushKey,
            item.TimeText,
            fullDate,
            Recipients(summary, account, localizer, names),
            item.Preview,
            expanded,
            focused,
            summary.IsUnread,
            state,
            loaded && reading!.ShowHtml ? reading.Html : null,
            loaded && !reading!.ShowHtml ? reading.Body : null,
            state == "unavailable" ? reading?.ErrorText : null,
            loaded && reading!.HasBlockedImages && !reading.IsLoadingImages ? reading.BlockedImagesText : null,
            loaded ? [.. reading!.Attachments.Select((a, i) => File(a, i, localizer))] : [])
        {
            Security = loaded && reading!.SmimeStatus is { } smime
                ? [.. smime.Lines.Select(l => new ThreadPageNote(l.Text, l.Severity.ToString().ToLowerInvariant()))]
                : [],
        };
    }

    private static ThreadPageFile File(AttachmentItemViewModel attachment, int index, Localizer localizer)
    {
        // The badge shows the extension of the file (PDF, JPG...), or a word for one without.
        var extension = Path.GetExtension(attachment.FileName).TrimStart('.');
        var kind = extension.Length is > 0 and <= 4 ? extension.ToUpperInvariant() : localizer["attachment.kind.file"];
        return new ThreadPageFile(index, attachment.FileName, attachment.SizeText, kind, attachment.IconBrushKey, attachment.IsRisky, attachment.ToolTip);
    }

    /// <summary>"to me", or the recipients by name, as in the header of a single message.</summary>
    internal static string Recipients(MessageSummary summary, Account account, Localizer localizer, ContactNames? names)
    {
        var toMe = summary.To.Any(a => a.Address.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase));
        return toMe || summary.To.Count == 0
            ? localizer["reading.toMe"]
            : localizer.Format("reading.to", ("recipients", DisplayText.List(localizer, summary.To.Select(a => names.LabelOf(a)))));
    }
}
