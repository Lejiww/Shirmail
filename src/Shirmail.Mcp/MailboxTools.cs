// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Text.Json.Nodes;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Mcp;

/// <summary>The use cases the tools work with: the same ones the windows of Shirmail use.</summary>
public sealed record MailboxServices(
    AccountQueries Accounts,
    MailQueries Queries,
    MessageActions Actions,
    ManageFolders Folders,
    SearchMessages Search,
    SynchronizeAccount Sync,
    Composer Composer,
    SendMessage Send,
    IQuoteTexts Quotes,
    SnoozeMessages Snooze,
    SenderLists Senders,
    Unsubscriber Unsubscriber,
    AttachmentDownloads Attachments,
    MailRules Rules,
    IRuleScriptEngine? Scripts,
    IAssistantApprovals Approvals,
    IAssistantPolicy Policy,
    TimeProvider Time);

/// <summary>
/// The tools of the mailboxes: accounts, folders, messages, search, sorting, writing and sending, senders.
/// Every change goes through the same use cases as the windows (the queue of operations, the outbox), so the
/// windows show it at once and nothing reaches a server that the user could not have done by hand.
/// </summary>
public sealed partial class MailboxTools(MailboxServices services)
{
    /// <summary>The most messages one listing returns.</summary>
    public const int MaxListed = 200;

    /// <summary>
    /// The longest part of a text or HTML given back at once (characters): an assistant reads everything it receives
    /// into its working memory, so a long body comes in parts, asked for with <c>offset</c>.
    /// </summary>
    public const int MaxBodyLength = 100_000;

    /// <summary>The largest attachment given back (bytes, before base64).</summary>
    public const long MaxAttachmentBytes = 10L * 1024 * 1024;

    private const string MessageIdsText = "Message ids, from list_messages or search_messages.";

    public IReadOnlyList<McpTool> All() =>
    [
        new("list_accounts", "Lists the mail accounts configured in Shirmail: id, name and address.", AssistantAccess.Read,
            Schema.Shape(), (_, ct) => ListAccountsAsync(ct)),
        new("list_folders", "Lists the folders of an account with their role (inbox, sent, trash...), unread and total counts.", AssistantAccess.Read,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true)), ListFoldersAsync),
        new("list_messages", "Lists the messages of a folder, newest first, as stored on this device (sync first for the latest).", AssistantAccess.Read,
            Schema.Shape(
                ("folder_id", Schema.WholeNumber("Folder id from list_folders."), true),
                ("offset", Schema.WholeNumber("Messages to skip (default 0)."), false),
                ("limit", Schema.WholeNumber($"Messages to return (default 50, at most {MaxListed})."), false),
                ("unread_only", Schema.YesNo("Only unread messages."), false)),
            ListMessagesAsync),
        new("search_messages", "Searches the messages of an account. Query syntax: words (every one required, found by their start), \"exact phrase\", from:, to:, cc:, subject:, -word to leave out, * and ? as wildcards. Unread, starred and with attachments are the separate options below; a date or a size cannot be searched.", AssistantAccess.Read,
            Schema.Shape(
                ("account", Schema.Text("Account id or email address."), true),
                ("query", Schema.Text("What to look for. May be left out when one of the options below is set."), false),
                ("folder_id", Schema.WholeNumber("Only this folder."), false),
                ("unread_only", Schema.YesNo("Only unread messages."), false),
                ("starred_only", Schema.YesNo("Only starred messages."), false),
                ("with_attachments", Schema.YesNo("Only messages with attachments."), false),
                ("on_server", Schema.YesNo("Also search the server, for messages not downloaded yet (slower)."), false)),
            SearchAsync),
        new("get_message", $"Reads a message: headers, text, attachments, images in its body, unsubscribe options. Downloads it if needed. Does not mark it read. Text and HTML come {MaxBodyLength:N0} characters at a time: when text_next_offset or html_next_offset is set, call again with that offset for the rest. In the HTML, each image of the body is replaced by shirmail-inline-image:N; get_inline_image gives it.", AssistantAccess.Read,
            Schema.Shape(
                ("message_id", Schema.WholeNumber("Message id."), true),
                ("include_html", Schema.YesNo("Also the sanitized HTML."), false),
                ("offset", Schema.WholeNumber("Where to start in the text and the HTML, in characters (default 0)."), false)),
            GetMessageAsync),
        new("get_inline_image", "Gives an image carried inside the body of a message (not an attachment), as an image you can look at, with its base64 data.", AssistantAccess.Read,
            Schema.Shape(("message_id", Schema.WholeNumber("Message id."), true), ("index", Schema.WholeNumber("Position in the inline_images of get_message, from 0."), true)),
            GetInlineImageAsync),
        new("get_conversation", "Lists the messages of the conversation a message belongs to, oldest first.", AssistantAccess.Read,
            Schema.Shape(("message_id", Schema.WholeNumber("Any message of the conversation."), true)), GetConversationAsync),
        new("get_attachment", "Gives an attachment of a message: text as text, an image as an image you can look at, anything else in base64 (10 MB at most).", AssistantAccess.Read,
            Schema.Shape(("message_id", Schema.WholeNumber("Message id."), true), ("index", Schema.WholeNumber("Position in the attachments of get_message, from 0."), true)),
            GetAttachmentAsync),
        new("list_drafts", "Lists the drafts of an account.", AssistantAccess.Read,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true)), ListDraftsAsync),
        new("list_snoozed", "Lists the snoozed messages of an account and when they come back.", AssistantAccess.Read,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true)), ListSnoozedAsync),
        new("list_sender_lists", "Lists the blocked senders (their mail goes to Spam) and the allowed ones (never spam).", AssistantAccess.Read,
            Schema.Shape(), (_, ct) => ListSenderListsAsync(ct)),

        new("sync", "Fetches the latest mail of an account from its server (one folder, or the account).", AssistantAccess.Organize,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true), ("folder_id", Schema.WholeNumber("Only this folder."), false)), SyncAsync),
        new("mark_read", "Marks messages read or unread.", AssistantAccess.Organize,
            Schema.Shape(("message_ids", Schema.Ids(MessageIdsText), true), ("read", Schema.YesNo("true: read (default), false: unread."), false)),
            (a, ct) => ActAsync(a, (account, keys, c) => services.Actions.MarkReadAsync(account, keys, a.Flag("read", true), c), ct)),
        new("set_star", "Stars or unstars messages.", AssistantAccess.Organize,
            Schema.Shape(("message_ids", Schema.Ids(MessageIdsText), true), ("starred", Schema.YesNo("true: star (default), false: remove the star."), false)),
            (a, ct) => ActAsync(a, (account, keys, c) => services.Actions.SetFlaggedAsync(account, keys, a.Flag("starred", true), c), ct)),
        new("move_messages", "Moves messages to a folder of the same account.", AssistantAccess.Organize,
            Schema.Shape(("message_ids", Schema.Ids(MessageIdsText), true), ("folder_id", Schema.WholeNumber("Destination folder id."), true)),
            MoveAsync),
        new("archive_messages", "Archives messages (to the Archive folder of their account).", AssistantAccess.Organize,
            Schema.Shape(("message_ids", Schema.Ids(MessageIdsText), true)),
            (a, ct) => ActAsync(a, services.Actions.ArchiveAsync, ct)),
        new("trash_messages", "Moves messages to the Trash. Messages already in the Trash are deleted for good, only after the user approves it in Shirmail.", AssistantAccess.Organize,
            Schema.Shape(("message_ids", Schema.Ids(MessageIdsText), true)), TrashAsync) { Destructive = true },
        new("mark_spam", "Moves messages to Spam (true: spam, false: not spam, back to the inbox).", AssistantAccess.Organize,
            Schema.Shape(("message_ids", Schema.Ids(MessageIdsText), true), ("spam", Schema.YesNo("true (default) or false."), false)),
            (a, ct) => ActAsync(a, (account, keys, c) => a.Flag("spam", true) ? services.Actions.MarkSpamAsync(account, keys, c) : services.Actions.MarkNotSpamAsync(account, keys, c), ct)),
        new("snooze_messages", "Hides messages until a date, then brings them back unread to the inbox.", AssistantAccess.Organize,
            Schema.Shape(
                ("message_ids", Schema.Ids(MessageIdsText), true),
                ("until", Schema.Text("Date and time, ISO 8601 (2026-12-24T09:00:00+01:00)."), true),
                ("unless_replied", Schema.YesNo("Come back only if nobody replied in the meantime."), false)),
            SnoozeAsync),
        new("unsnooze_messages", "Brings snoozed messages back now.", AssistantAccess.Organize,
            Schema.Shape(("message_ids", Schema.Ids(MessageIdsText), true)), UnsnoozeAsync),
        new("create_folder", "Creates a folder (under another one, or at the top).", AssistantAccess.Organize,
            Schema.Shape(("account", Schema.Text("Account id or email address."), true), ("name", Schema.Text("Name of the new folder."), true), ("parent_id", Schema.WholeNumber("Parent folder id."), false)),
            CreateFolderAsync),
        new("rename_folder", "Renames a folder.", AssistantAccess.Organize,
            Schema.Shape(("folder_id", Schema.WholeNumber("Folder id."), true), ("name", Schema.Text("New name."), true)), RenameFolderAsync),
        new("move_folder", "Moves a folder under another one, or to the top.", AssistantAccess.Organize,
            Schema.Shape(("folder_id", Schema.WholeNumber("Folder id."), true), ("parent_id", Schema.WholeNumber("New parent folder id; leave out for the top."), false)), MoveFolderAsync),
        new("delete_folder", "Deletes a folder with its messages and subfolders, only after the user approves it in Shirmail.", AssistantAccess.Organize,
            Schema.Shape(("folder_id", Schema.WholeNumber("Folder id."), true)), DeleteFolderAsync) { Destructive = true },
        new("set_sender_list", "Blocks a sender or domain (their mail goes to Spam), allows one (never spam), or removes it from the lists.", AssistantAccess.Organize,
            Schema.Shape(("sender", Schema.Text("Address (news@example.org) or domain (@example.org)."), true), ("list", Schema.Choice("Where to put it.", "blocked", "allowed", "none"), true)),
            SetSenderListAsync),

        new("send_message", "Writes and sends a new message. Shirmail may ask the user to approve it first.", AssistantAccess.Full,
            ComposeSchema(("account", Schema.Text("Account id or email address to send from."), true)), SendNewAsync) { Destructive = true },
        new("reply", "Replies to a message (the original is quoted below). Shirmail may ask the user to approve it first.", AssistantAccess.Full,
            Schema.Shape(("message_id", Schema.WholeNumber("Message to answer."), true), ("body", Schema.Text("Text of the answer."), true), ("reply_all", Schema.YesNo("Answer every recipient."), false), ("draft_only", Schema.YesNo("Keep it as a draft instead of sending it."), false)),
            ReplyAsync) { Destructive = true },
        new("forward", "Forwards a message with its attachments. Shirmail may ask the user to approve it first.", AssistantAccess.Full,
            Schema.Shape(("message_id", Schema.WholeNumber("Message to forward."), true), ("to", Schema.Text("Recipients, separated by commas."), true), ("body", Schema.Text("Text above the forwarded message."), false), ("draft_only", Schema.YesNo("Keep it as a draft instead of sending it."), false)),
            ForwardAsync) { Destructive = true },
        new("save_draft", "Saves a new draft, or changes one (draft_id), without sending it.", AssistantAccess.Full,
            ComposeSchema(("account", Schema.Text("Account id or email address."), true), ("draft_id", Schema.WholeNumber("Draft to change."), false)), SaveDraftAsync),
        new("send_draft", "Sends a draft. Shirmail may ask the user to approve it first.", AssistantAccess.Full,
            Schema.Shape(("draft_id", Schema.WholeNumber("Draft id from list_drafts or save_draft."), true)), SendDraftAsync) { Destructive = true },
        new("delete_draft", "Deletes a draft.", AssistantAccess.Full,
            Schema.Shape(("draft_id", Schema.WholeNumber("Draft id."), true)), DeleteDraftAsync) { Destructive = true },
        new("unsubscribe", "Unsubscribes from the mailing list a message came from (one-click request, or an email to the list).", AssistantAccess.Full,
            Schema.Shape(("message_id", Schema.WholeNumber("A message of the list."), true)), UnsubscribeAsync) { Destructive = true },
    ];

    private static JsonObject ComposeSchema((string, JsonObject, bool) first, params (string, JsonObject, bool)[] more) => Schema.Shape(
    [
        first,
        .. more,
        ("to", Schema.Text("Recipients, separated by commas."), false),
        ("cc", Schema.Text("Copy, separated by commas."), false),
        ("bcc", Schema.Text("Hidden copy, separated by commas."), false),
        ("subject", Schema.Text("Subject."), false),
        ("body", Schema.Text("Text of the message (the account's signature is added below)."), false),
        ("html", Schema.Text("Formatted body in HTML, instead of the text (optional)."), false),
    ]);

    // ---- Accounts and folders ----

    private async Task<JsonNode?> ListAccountsAsync(CancellationToken cancellationToken)
    {
        var accounts = await OpenAccountsAsync(cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. accounts.Select(a => (JsonNode)new JsonObject
        {
            ["id"] = a.Id.Value.ToString(),
            ["name"] = a.DisplayName,
            ["address"] = a.EmailAddress,
            ["access"] = AccessName(services.Policy.AccessFor(a.Id.Value) ?? AssistantAccess.Read),
        })]);
    }

    /// <summary>The accounts open to assistants: one the user closed is not listed, as if it did not exist.</summary>
    internal async Task<IReadOnlyList<Account>> OpenAccountsAsync(CancellationToken cancellationToken) =>
        [.. (await services.Accounts.ListAsync(cancellationToken).ConfigureAwait(false)).Where(a => services.Policy.AccessFor(a.Id.Value) is not null)];

    internal static string AccessName(AssistantAccess access) => access switch
    {
        AssistantAccess.Read => "read",
        AssistantAccess.Organize => "organize",
        _ => "everything",
    };

    /// <summary>
    /// Refuses what the user does not allow with this account: a closed account answers like one that does not
    /// exist, a limited one says what it allows.
    /// </summary>
    internal void Guard(AccountId account, string missing)
    {
        if (services.Policy.AccessFor(account.Value) is not { } allowed)
        {
            throw new ToolException(missing);
        }

        if (ToolCall.Needed > allowed)
        {
            throw new ToolException($"The user allows assistants to {AccessName(allowed)} only with this account (Settings, Assistants).");
        }
    }

    internal async Task<Account> AccountAsync(string text, CancellationToken cancellationToken)
    {
        var missing = $"No account '{text}'. See list_accounts.";
        var accounts = await services.Accounts.ListAsync(cancellationToken).ConfigureAwait(false);
        var account = accounts.FirstOrDefault(a => Guid.TryParse(text, out var id) && a.Id.Value == id)
            ?? accounts.FirstOrDefault(a => string.Equals(a.EmailAddress, text.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolException(missing);
        Guard(account.Id, missing);
        return account;
    }

    internal async Task<MailFolder> FolderAsync(long id, CancellationToken cancellationToken)
    {
        var missing = $"No folder {id}. See list_folders.";
        var folder = (await services.Queries.GetAllFoldersAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => f.Id.Value == id)
            ?? throw new ToolException(missing);
        Guard(folder.AccountId, missing);
        return folder;
    }

    private async Task<JsonNode?> ListFoldersAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var folders = await services.Queries.GetFoldersAsync(account.Id, cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. folders.OrderBy(f => f.SortRank).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(f => (JsonNode)Json(f))]);
    }

    internal static JsonObject Json(MailFolder folder) => new()
    {
        ["id"] = folder.Id.Value,
        ["path"] = folder.Path,
        ["name"] = folder.Name,
        ["role"] = folder.Role == SpecialFolder.None ? null : folder.Role.ToString().ToLowerInvariant(),
        ["unread"] = folder.UnreadCount,
        ["total"] = folder.TotalCount,
    };

    // ---- Messages ----

    internal static JsonObject Json(MessageSummary message, MailFolder? folder = null)
    {
        var json = new JsonObject
        {
            ["id"] = message.Key.Value,
            ["folder_id"] = message.FolderId.Value,
            ["subject"] = message.Subject,
            ["from"] = Json(message.From),
            ["to"] = new JsonArray([.. message.To.Select(a => (JsonNode?)Json(a))]),
            ["date"] = message.Date.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["preview"] = message.Preview,
            ["unread"] = message.IsUnread,
            ["starred"] = message.IsFlagged,
            ["answered"] = message.IsAnswered,
            ["has_attachments"] = message.HasAttachments,
            ["size"] = message.Size,
            ["conversation_id"] = message.ThreadId,
        };
        if (folder is not null)
        {
            json["account_id"] = folder.AccountId.Value.ToString();
            json["folder"] = folder.Path;
        }

        return json;
    }

    private static JsonObject? Json(MailboxAddress? address) =>
        address is null ? null : new JsonObject { ["name"] = string.IsNullOrWhiteSpace(address.Name) ? null : address.Name, ["address"] = address.Address };

    private async Task<JsonNode?> ListMessagesAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var folder = await FolderAsync(arguments.Number("folder_id"), cancellationToken).ConfigureAwait(false);
        var offset = arguments.Clamped("offset", 0, 0, int.MaxValue);
        var limit = arguments.Clamped("limit", 50, 1, MaxListed);
        var messages = await services.Queries.GetMessagesAsync(folder.Id, offset, limit, arguments.Flag("unread_only", false), cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["folder"] = Json(folder),
            ["offset"] = offset,
            ["messages"] = new JsonArray([.. messages.Select(m => (JsonNode)Json(m))]),
            ["more"] = messages.Count == limit,
        };
    }

    private async Task<JsonNode?> SearchAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        FolderId? folder = arguments.OptionalNumber("folder_id") is { } folderId ? (await FolderAsync(folderId, cancellationToken).ConfigureAwait(false)).Id : null;
        var query = new SearchQuery(account.Id, arguments.OptionalText("query") ?? string.Empty, arguments.Flag("unread_only", false), arguments.Flag("starred_only", false), arguments.Flag("with_attachments", false), folder);
        if (query.IsEmpty)
        {
            throw new ToolException("'query' is required, unless unread_only, starred_only or with_attachments is set.");
        }

        if (arguments.Flag("on_server", false))
        {
            var (report, _, _) = await services.Sync.SearchServerAsync(account.Id, query, folder, cancellationToken).ConfigureAwait(false);
            if (!report.Succeeded)
            {
                throw new ToolException($"The server could not be searched ({report.Status}). The messages on this device were searched only.");
            }
        }

        var found = await services.Search.ExecuteAsync(query, cancellationToken).ConfigureAwait(false);
        var folders = (await services.Queries.GetAllFoldersAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.Id);
        return new JsonObject
        {
            ["messages"] = new JsonArray([.. found.Select(m => (JsonNode)Json(m, folders.GetValueOrDefault(m.FolderId)))]),
            ["limited"] = found.Count >= SearchQuery.MaxResults,
        };
    }

    /// <summary>A message of the cache with its folder (and so its account).</summary>
    internal async Task<(MessageSummary Message, MailFolder Folder)> MessageAsync(long id, CancellationToken cancellationToken)
    {
        var message = await services.Queries.GetMessageAsync(new MessageKey(id), cancellationToken).ConfigureAwait(false)
            ?? throw new ToolException($"No message {id}. Ids come from list_messages or search_messages.");
        return (message, await FolderAsync(message.FolderId.Value, cancellationToken).ConfigureAwait(false));
    }

    internal async Task<MessageContent> ContentAsync(MessageSummary message, MailFolder folder, CancellationToken cancellationToken)
    {
        var result = await services.Queries.GetContentAsync(folder.AccountId, message.Key, cancellationToken).ConfigureAwait(false);
        return result.Content ?? throw new ToolException(result.Status == ContentStatus.NotFound
            ? "The message is no longer on the server."
            : $"The message could not be downloaded ({result.Failure?.Status.ToString() ?? "offline"}).");
    }

    private async Task<JsonNode?> GetMessageAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var (message, folder) = await MessageAsync(arguments.Number("message_id"), cancellationToken).ConfigureAwait(false);
        var content = await ContentAsync(message, folder, cancellationToken).ConfigureAwait(false);
        var json = Json(message, folder);
        json["cc"] = new JsonArray([.. content.Cc.Select(a => (JsonNode?)Json(a))]);
        var offset = arguments.OptionalNumber("offset") ?? 0;
        if (offset < 0)
        {
            throw new ToolException("'offset' starts at 0.");
        }

        Part(json, "text", content.PlainText, offset);
        var (html, images) = content.Html is { } raw ? InlineImages.Extract(raw) : (null, []);
        if (arguments.Flag("include_html", false) && html is not null)
        {
            Part(json, "html", html, offset);
        }

        json["inline_images"] = new JsonArray([.. images.Select((image, i) => (JsonNode)new JsonObject { ["index"] = i, ["type"] = image.ContentType, ["size"] = image.Size })]);

        json["attachments"] = new JsonArray([.. content.Attachments.Select((a, i) => (JsonNode)new JsonObject { ["index"] = i, ["name"] = a.FileName, ["type"] = a.ContentType, ["size"] = a.Size })]);
        var unsubscribe = UnsubscribeOptions.Parse(content.ListUnsubscribe, content.OneClickUnsubscribe);
        json["unsubscribe"] = unsubscribe.Best switch
        {
            UnsubscribeWay.OneClick => "one_click",
            UnsubscribeWay.Mail => "email",
            UnsubscribeWay.Web => "web_page",
            _ => null,
        };
        json["blocked_remote_images"] = content.BlockedRemoteImages;
        return json;
    }

    /// <summary>One part of a long text: from the offset, at most <see cref="MaxBodyLength"/> characters, and where the rest starts.</summary>
    private static void Part(JsonObject json, string name, string text, long offset)
    {
        var start = (int)Math.Min(offset, text.Length);
        var length = Math.Min(MaxBodyLength, text.Length - start);
        json[name] = text.Substring(start, length);
        json[name + "_length"] = text.Length;
        json[name + "_next_offset"] = start + length < text.Length ? start + length : null;
    }

    private async Task<JsonNode?> GetInlineImageAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var (message, folder) = await MessageAsync(arguments.Number("message_id"), cancellationToken).ConfigureAwait(false);
        var content = await ContentAsync(message, folder, cancellationToken).ConfigureAwait(false);
        var images = content.Html is { } html ? InlineImages.Extract(html).Images : [];
        var index = arguments.Number("index");
        if (index < 0 || index >= images.Count)
        {
            throw new ToolException($"The message has {images.Count} image(s) in its body, from index 0.");
        }

        var image = images[(int)index];
        if (image.Size > MaxAttachmentBytes)
        {
            throw new ToolException($"The image is larger than {MaxAttachmentBytes / (1024 * 1024)} MB.");
        }

        var json = new JsonObject { ["index"] = index, ["type"] = image.ContentType, ["size"] = image.Size, ["base64"] = image.Base64 };
        return ToolImages.IsViewable(image.ContentType) ? ToolImages.With(json, image.ContentType, image.Base64) : json;
    }

    private async Task<JsonNode?> GetConversationAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var (message, folder) = await MessageAsync(arguments.Number("message_id"), cancellationToken).ConfigureAwait(false);
        var thread = await services.Queries.GetConversationAsync(folder.AccountId, message.ThreadId, cancellationToken).ConfigureAwait(false);
        var folders = (await services.Queries.GetAllFoldersAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.Id);
        return new JsonArray([.. (thread.Count == 0 ? [message] : thread).OrderBy(m => m.Date).Select(m => (JsonNode)Json(m, folders.GetValueOrDefault(m.FolderId)))]);
    }

    private async Task<JsonNode?> GetAttachmentAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var (message, folder) = await MessageAsync(arguments.Number("message_id"), cancellationToken).ConfigureAwait(false);
        var content = await ContentAsync(message, folder, cancellationToken).ConfigureAwait(false);
        var index = arguments.Number("index");
        if (index < 0 || index >= content.Attachments.Count)
        {
            throw new ToolException($"The message has {content.Attachments.Count} attachment(s), from index 0.");
        }

        var attachment = content.Attachments[(int)index];
        if (attachment.Size > MaxAttachmentBytes)
        {
            throw new ToolException($"The attachment is larger than {MaxAttachmentBytes / (1024 * 1024)} MB.");
        }

        using var buffer = new MemoryStream();
        var report = await services.Attachments.SaveAsync(folder.AccountId, message.Key, attachment, buffer, cancellationToken).ConfigureAwait(false);
        if (!report.Succeeded)
        {
            throw new ToolException($"The attachment could not be downloaded ({report.Status}).");
        }

        var bytes = buffer.ToArray();
        var json = new JsonObject { ["name"] = attachment.FileName, ["type"] = attachment.ContentType, ["size"] = bytes.Length };
        if (IsText(attachment.ContentType) && bytes.Length <= 1024 * 1024)
        {
            json["text"] = System.Text.Encoding.UTF8.GetString(bytes);
        }
        else
        {
            json["base64"] = Convert.ToBase64String(bytes);
            if (ToolImages.IsViewable(attachment.ContentType))
            {
                ToolImages.With(json, attachment.ContentType.ToLowerInvariant(), (string)json["base64"]!);
            }
        }

        return json;
    }

    private static bool IsText(string type) =>
        type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || type is "application/json" or "application/xml" or "text/calendar";

    private async Task<JsonNode?> ListDraftsAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var drafts = await services.Composer.ListAsync(account.Id, cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. drafts.Select(d => (JsonNode)Json(d))]);
    }

    private static JsonObject Json(Draft draft) => new()
    {
        ["id"] = draft.Id.Value,
        ["account_id"] = draft.AccountId.Value.ToString(),
        ["to"] = draft.To,
        ["cc"] = draft.Cc,
        ["bcc"] = draft.Bcc,
        ["subject"] = draft.Subject,
        ["body"] = draft.Body.Length > MaxBodyLength ? draft.Body[..MaxBodyLength] : draft.Body,
        ["attachments"] = new JsonArray([.. draft.Attachments.Select(a => (JsonNode)a.FileName)]),
        ["updated"] = draft.UpdatedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
    };

    private async Task<JsonNode?> ListSnoozedAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var snoozed = await services.Snooze.ListAsync(account.Id, cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. snoozed.Select(s =>
        {
            var json = Json(s.Message);
            json["until"] = s.Until.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            return (JsonNode)json;
        })]);
    }

    private async Task<JsonNode?> ListSenderListsAsync(CancellationToken cancellationToken)
    {
        var rules = await services.Senders.ListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["blocked"] = new JsonArray([.. rules.Where(r => r.Kind == SenderListKind.Blocked).Select(r => (JsonNode)r.Pattern)]),
            ["allowed"] = new JsonArray([.. rules.Where(r => r.Kind != SenderListKind.Blocked).Select(r => (JsonNode)r.Pattern)]),
        };
    }

    // ---- Sorting ----

    private async Task<JsonNode?> SyncAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        FolderId? folder = arguments.OptionalNumber("folder_id") is { } id ? (await FolderAsync(id, cancellationToken).ConfigureAwait(false)).Id : null;
        var report = await services.Sync.ExecuteAsync(account.Id, folder, cancellationToken).ConfigureAwait(false);
        return report.Succeeded
            ? new JsonObject { ["synced"] = true, ["new_messages"] = report.NewMessages }
            : throw new ToolException($"The server could not be reached ({report.Status}).");
    }

    /// <summary>Runs an action on messages grouped by their account; the result counts what was done and queued.</summary>
    private async Task<JsonNode?> ActAsync(ToolArguments arguments, Func<AccountId, IReadOnlyList<MessageKey>, CancellationToken, Task<ActionResult>> action, CancellationToken cancellationToken)
    {
        var groups = await ByAccountAsync(arguments.Numbers("message_ids"), cancellationToken).ConfigureAwait(false);
        var statuses = new JsonObject();
        foreach (var (account, keys) in groups)
        {
            var result = await action(account, keys, cancellationToken).ConfigureAwait(false);
            if (result.Status == ActionStatus.TargetFolderMissing)
            {
                throw new ToolException("The account has no folder for this action (Archive or Spam). Use move_messages.");
            }

            statuses[account.Value.ToString()] = Status(result.Status);
        }

        return new JsonObject { ["messages"] = groups.Sum(g => g.Keys.Count), ["result"] = statuses };
    }

    private static string Status(ActionStatus status) => status switch
    {
        ActionStatus.Applied => "done",
        ActionStatus.Queued => "queued (sent to the server as soon as it is reachable)",
        ActionStatus.NothingToDo => "nothing to do",
        _ => status.ToString(),
    };

    internal async Task<List<(AccountId Account, IReadOnlyList<MessageKey> Keys)>> ByAccountAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken)
    {
        var keys = ids.Distinct().Select(id => new MessageKey(id)).ToList();
        var messages = await services.Queries.GetMessagesAsync(keys, cancellationToken).ConfigureAwait(false);
        var missing = keys.Except(messages.Select(m => m.Key)).ToList();
        if (missing.Count > 0)
        {
            throw new ToolException($"Unknown message id(s): {string.Join(", ", missing.Select(k => k.Value))}.");
        }

        var folders = (await services.Queries.GetAllFoldersAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.Id, f => f.AccountId);
        var groups = messages.GroupBy(m => folders[m.FolderId]).ToList();
        foreach (var group in groups)
        {
            Guard(group.Key, $"Unknown message id(s): {string.Join(", ", group.Select(m => m.Key.Value))}.");
        }

        return [.. groups.Select(g => (g.Key, (IReadOnlyList<MessageKey>)[.. g.Select(m => m.Key)]))];
    }

    private async Task<JsonNode?> MoveAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var target = await FolderAsync(arguments.Number("folder_id"), cancellationToken).ConfigureAwait(false);
        var groups = await ByAccountAsync(arguments.Numbers("message_ids"), cancellationToken).ConfigureAwait(false);
        if (groups.Any(g => g.Account != target.AccountId))
        {
            throw new ToolException("Messages move only to a folder of their own account.");
        }

        return await ActAsync(arguments, (account, keys, c) => services.Actions.MoveAsync(account, keys, target.Id, c), cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonNode?> TrashAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var groups = await ByAccountAsync(arguments.Numbers("message_ids"), cancellationToken).ConfigureAwait(false);
        var statuses = new JsonObject();
        foreach (var (account, keys) in groups)
        {
            var result = await services.Actions.DeleteAsync(account, keys, permanentConfirmed: false, cancellationToken).ConfigureAwait(false);
            if (result.Status == ActionStatus.ConfirmationRequired)
            {
                if (!await services.Approvals.ApproveRemovalAsync(new RemovalApproval(RemovalKind.Messages, keys.Count, string.Empty), cancellationToken).ConfigureAwait(false))
                {
                    throw new ToolException("The user did not approve deleting these messages for good. Nothing was deleted.");
                }

                result = await services.Actions.DeleteAsync(account, keys, permanentConfirmed: true, cancellationToken).ConfigureAwait(false);
            }

            statuses[account.Value.ToString()] = Status(result.Status);
        }

        return new JsonObject { ["messages"] = groups.Sum(g => g.Keys.Count), ["result"] = statuses };
    }

    private async Task<JsonNode?> SnoozeAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var until = arguments.When("until");
        if (until <= services.Time.GetUtcNow())
        {
            throw new ToolException("'until' must be in the future.");
        }

        var groups = await ByAccountAsync(arguments.Numbers("message_ids"), cancellationToken).ConfigureAwait(false);
        var keys = groups.SelectMany(g => g.Keys).ToList();
        if (arguments.Flag("unless_replied", false))
        {
            await services.Snooze.SnoozeUnlessRepliedAsync(keys, until, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await services.Snooze.SnoozeAsync(keys, until, cancellationToken).ConfigureAwait(false);
        }

        return new JsonObject { ["snoozed"] = keys.Count, ["until"] = until.ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
    }

    private async Task<JsonNode?> UnsnoozeAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var total = 0;
        foreach (var (account, keys) in await ByAccountAsync(arguments.Numbers("message_ids"), cancellationToken).ConfigureAwait(false))
        {
            total += await services.Snooze.BringBackAsync(account, keys, cancellationToken).ConfigureAwait(false);
        }

        return new JsonObject { ["back"] = total };
    }

    private static JsonObject Folder(FolderChangeResult result) => result.Status == SyncStatus.Success && result.Problem == FolderProblem.None
        ? new JsonObject { ["done"] = true }
        : throw new ToolException(result.Problem != FolderProblem.None ? $"Refused: {result.Problem}." : $"The server refused or could not be reached ({result.Status}).");

    private async Task<JsonNode?> CreateFolderAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        FolderId? parent = null;
        if (arguments.OptionalNumber("parent_id") is { } parentId)
        {
            var folder = await FolderAsync(parentId, cancellationToken).ConfigureAwait(false);
            parent = folder.AccountId == account.Id ? folder.Id : throw new ToolException("The parent folder belongs to another account.");
        }

        var name = arguments.Text("name");
        Folder(await services.Folders.CreateAsync(account.Id, parent, name, cancellationToken).ConfigureAwait(false));
        var created = (await services.Queries.GetFoldersAsync(account.Id, cancellationToken).ConfigureAwait(false))
            .Where(f => string.Equals(f.Name, name.Trim(), StringComparison.Ordinal)).OrderByDescending(f => f.Id.Value).FirstOrDefault();
        return created is null ? new JsonObject { ["done"] = true } : Json(created);
    }

    private async Task<JsonNode?> RenameFolderAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var folder = await FolderAsync(arguments.Number("folder_id"), cancellationToken).ConfigureAwait(false);
        return Folder(await services.Folders.RenameAsync(folder.Id, arguments.Text("name"), cancellationToken).ConfigureAwait(false));
    }

    private async Task<JsonNode?> MoveFolderAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var folder = await FolderAsync(arguments.Number("folder_id"), cancellationToken).ConfigureAwait(false);
        FolderId? parent = arguments.OptionalNumber("parent_id") is { } id ? (await FolderAsync(id, cancellationToken).ConfigureAwait(false)).Id : null;
        return Folder(await services.Folders.MoveAsync(folder.Id, parent, cancellationToken).ConfigureAwait(false));
    }

    private async Task<JsonNode?> DeleteFolderAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var folder = await FolderAsync(arguments.Number("folder_id"), cancellationToken).ConfigureAwait(false);
        var (problem, plan) = await services.Folders.PlanDeleteAsync(folder.Id, cancellationToken).ConfigureAwait(false);
        if (problem != FolderProblem.None || plan is null)
        {
            throw new ToolException($"This folder cannot be deleted: {problem}.");
        }

        if (!await services.Approvals.ApproveRemovalAsync(new RemovalApproval(RemovalKind.Folder, folder.TotalCount, folder.Path), cancellationToken).ConfigureAwait(false))
        {
            throw new ToolException("The user did not approve deleting this folder. Nothing was deleted.");
        }

        return Folder(await services.Folders.DeleteAsync(folder.Id, null, cancellationToken).ConfigureAwait(false));
    }

    private async Task<JsonNode?> SetSenderListAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var sender = arguments.Text("sender");
        var normalized = SenderLists.Normalize(sender) ?? throw new ToolException("Not an address or a domain (@example.org).");
        var existing = (await services.Senders.ListAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(r => string.Equals(r.Pattern, normalized, StringComparison.OrdinalIgnoreCase));
        switch (arguments.Text("list"))
        {
            case "none":
                if (existing is not null)
                {
                    await services.Senders.RemoveAsync(existing.Id, cancellationToken).ConfigureAwait(false);
                }

                return new JsonObject { ["sender"] = normalized, ["list"] = "none" };
            case var list and ("blocked" or "allowed"):
                var kind = list == "blocked" ? SenderListKind.Blocked : SenderListKind.Allowed;
                if (existing is not null)
                {
                    await services.Senders.MoveAsync(existing, kind, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    var result = await services.Senders.AddAsync(normalized, kind, cancellationToken).ConfigureAwait(false);
                    if (result.Problem != SenderRuleProblem.None)
                    {
                        throw new ToolException($"Refused: {result.Problem}.");
                    }
                }

                return new JsonObject { ["sender"] = normalized, ["list"] = list };
            default:
                throw new ToolException("'list' is blocked, allowed or none.");
        }
    }

    // ---- Writing and sending ----

    private async Task<Draft> DraftAsync(ToolArguments arguments, Draft draft, Account account)
    {
        var text = arguments.OptionalText("body");
        var html = arguments.OptionalText("html");
        var updated = draft with
        {
            To = arguments.OptionalText("to") ?? draft.To,
            Cc = arguments.OptionalText("cc") ?? draft.Cc,
            Bcc = arguments.OptionalText("bcc") ?? draft.Bcc,
            Subject = arguments.OptionalText("subject") ?? draft.Subject,
        };
        if (text is null && html is null)
        {
            return updated;
        }

        var signature = draft.IsNew ? services.Composer.CreateNew(account) : null;
        var body = html is not null ? HtmlToText(html) : text!;
        return updated with
        {
            Body = signature is { Body.Length: > 0 } ? body + "\n\n" + signature.Body : body,
            HtmlBody = html is not null || signature?.HtmlBody is not null || draft.HtmlBody is not null
                ? (html ?? TextToHtml(body)) + (signature?.HtmlBody is { } signatureHtml ? "<br>" + signatureHtml : string.Empty)
                : null,
        };
    }

    internal static string TextToHtml(string text) =>
        string.Join(string.Empty, text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n").Select(p => "<p>" + WebUtility.HtmlEncode(p).Replace("\n", "<br>", StringComparison.Ordinal) + "</p>"));

    private static string HtmlToText(string html) =>
        WebUtility.HtmlDecode(TagPattern().Replace(BreakPattern().Replace(html, "\n"), string.Empty)).Trim();

    [System.Text.RegularExpressions.GeneratedRegex("<(br|/p|/div|/li|/h[1-6])[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex BreakPattern();

    [System.Text.RegularExpressions.GeneratedRegex("<[^>]+>")]
    private static partial System.Text.RegularExpressions.Regex TagPattern();

    private async Task<JsonNode?> SendNewAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var draft = await DraftAsync(arguments, services.Composer.CreateNew(account), account).ConfigureAwait(false);
        return await SendAsync(draft, account, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonNode?> SaveDraftAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var account = await AccountAsync(arguments.Text("account"), cancellationToken).ConfigureAwait(false);
        var draft = services.Composer.CreateNew(account);
        if (arguments.OptionalNumber("draft_id") is { } id)
        {
            draft = await services.Composer.GetAsync(new DraftId(id), cancellationToken).ConfigureAwait(false) ?? throw new ToolException($"No draft {id}.");
            if (draft.AccountId != account.Id)
            {
                throw new ToolException("The draft belongs to another account.");
            }
        }

        var saved = await services.Composer.SaveAsync(await DraftAsync(arguments, draft, account).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return Json(saved);
    }

    private async Task<JsonNode?> SendDraftAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var id = arguments.Number("draft_id");
        var draft = await services.Composer.GetAsync(new DraftId(id), cancellationToken).ConfigureAwait(false) ?? throw new ToolException($"No draft {id}.");
        Guard(draft.AccountId, $"No draft {id}.");
        var account = (await services.Accounts.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(a => a.Id == draft.AccountId)
            ?? throw new ToolException("The account of the draft no longer exists.");
        return await SendAsync(draft, account, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonNode?> DeleteDraftAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var id = new DraftId(arguments.Number("draft_id"));
        var draft = await services.Composer.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw new ToolException($"No draft {id.Value}.");
        Guard(draft.AccountId, $"No draft {id.Value}.");
        await services.Composer.DiscardAsync(id, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["deleted"] = true };
    }

    /// <summary>Validates, asks the user when the settings say so, then sends through the outbox.</summary>
    private async Task<JsonNode?> SendAsync(Draft draft, Account account, CancellationToken cancellationToken)
    {
        var (validation, invalid, _, _, _) = SendMessage.Validate(draft);
        if (validation != SendValidation.Valid)
        {
            throw new ToolException(validation == SendValidation.InvalidRecipient ? $"Invalid recipient(s): {string.Join(", ", invalid)}." : $"Not sent: {validation}.");
        }

        if (services.Policy.ConfirmsSending
            && !await services.Approvals.ApproveSendAsync(new SendApproval(account.EmailAddress, draft.To, draft.Cc, draft.Bcc, draft.Subject, draft.Body), cancellationToken).ConfigureAwait(false))
        {
            throw new ToolException("The user did not approve this message. It was not sent.");
        }

        var result = await services.Send.ExecuteAsync(draft, cancellationToken).ConfigureAwait(false);
        if (!result.Accepted)
        {
            throw new ToolException($"Not sent: {result.Validation}.");
        }

        return new JsonObject
        {
            ["sent"] = result.Delivery is { Sent: > 0 },
            ["waiting_in_outbox"] = result.Delivery is null || result.Delivery.Sent == 0,
        };
    }

    private async Task<JsonNode?> ReplyAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var (message, folder) = await MessageAsync(arguments.Number("message_id"), cancellationToken).ConfigureAwait(false);
        var account = (await services.Accounts.ListAsync(cancellationToken).ConfigureAwait(false)).First(a => a.Id == folder.AccountId);
        var content = await ContentAsync(message, folder, cancellationToken).ConfigureAwait(false);
        var draft = await services.Composer.CreateReplyAsync(account, message, content, arguments.Flag("reply_all", false), services.Quotes.Quote(message), cancellationToken).ConfigureAwait(false);
        return await FinishAsync(arguments, Prepend(draft, arguments.Text("body")), account, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonNode?> ForwardAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var (message, folder) = await MessageAsync(arguments.Number("message_id"), cancellationToken).ConfigureAwait(false);
        var account = (await services.Accounts.ListAsync(cancellationToken).ConfigureAwait(false)).First(a => a.Id == folder.AccountId);
        var content = await ContentAsync(message, folder, cancellationToken).ConfigureAwait(false);
        var forward = await services.Composer.PrepareForwardAsync(account, message, content, services.Quotes.Quote(message), cancellationToken).ConfigureAwait(false);
        var draft = Prepend(forward.Draft, arguments.OptionalText("body") ?? string.Empty) with { To = arguments.Text("to") };
        return await FinishAsync(arguments, draft, account, cancellationToken).ConfigureAwait(false);
    }

    private static Draft Prepend(Draft draft, string text) => text.Length == 0 ? draft : draft with
    {
        Body = text + "\n\n" + draft.Body,
        HtmlBody = draft.HtmlBody is null ? null : TextToHtml(text) + draft.HtmlBody,
    };

    private async Task<JsonNode?> FinishAsync(ToolArguments arguments, Draft draft, Account account, CancellationToken cancellationToken)
    {
        if (arguments.Flag("draft_only", false))
        {
            return Json(await services.Composer.SaveAsync(draft, cancellationToken).ConfigureAwait(false));
        }

        return await SendAsync(draft, account, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonNode?> UnsubscribeAsync(ToolArguments arguments, CancellationToken cancellationToken)
    {
        var (message, folder) = await MessageAsync(arguments.Number("message_id"), cancellationToken).ConfigureAwait(false);
        var content = await ContentAsync(message, folder, cancellationToken).ConfigureAwait(false);
        var options = UnsubscribeOptions.Parse(content.ListUnsubscribe, content.OneClickUnsubscribe);
        switch (options.Best)
        {
            case UnsubscribeWay.OneClick:
                var done = await services.Unsubscriber.OneClickAsync(options, cancellationToken).ConfigureAwait(false);
                return new JsonObject { ["way"] = "one_click", ["done"] = done.Done };
            case UnsubscribeWay.Mail:
                var account = (await services.Accounts.ListAsync(cancellationToken).ConfigureAwait(false)).First(a => a.Id == folder.AccountId);
                if (services.Policy.ConfirmsSending
                    && !await services.Approvals.ApproveSendAsync(new SendApproval(account.EmailAddress, options.MailTo!, string.Empty, string.Empty, options.MailSubject ?? "unsubscribe", string.Empty), cancellationToken).ConfigureAwait(false))
                {
                    throw new ToolException("The user did not approve the unsubscribe email. Nothing was sent.");
                }

                var mail = await services.Unsubscriber.SendMailAsync(account, options, "unsubscribe", cancellationToken).ConfigureAwait(false);
                return new JsonObject { ["way"] = "email", ["done"] = mail.Done };
            case UnsubscribeWay.Web:
                return new JsonObject { ["way"] = "web_page", ["done"] = false, ["page"] = options.Web!.AbsoluteUri, ["note"] = "This list is left on a web page: give the address to the user." };
            default:
                throw new ToolException("This message does not say how to unsubscribe.");
        }
    }
}
