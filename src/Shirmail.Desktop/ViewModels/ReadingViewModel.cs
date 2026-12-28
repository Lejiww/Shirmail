// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

public enum ReadingState
{
    Empty,
    Loading,
    Loaded,
    Unavailable,
}

/// <summary>Reading pane: headers immediately from the list, body as safe plain text.</summary>
public sealed partial class ReadingViewModel : ObservableObject, IDisposable
{
    private readonly Account _mailboxAccount;

    // Account of the message shown: the mailbox's or, in the unified inbox, the account that received the message.
    private Account _account;
    private readonly MailQueries _queries;
    private readonly AttachmentDownloads _downloads;
    private readonly MessageImages _images;
    private readonly PreferencesSession _preferences;
    private readonly IFileDialogs _files;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;

    // Remote images of the shown message: stored HTML and what the user asked for this message only.
    private string? _storedHtml;
    private bool _imagesRequested;
    private bool _trackersRequested;
    private CancellationTokenSource? _imagesCts;

    /// <summary>Account of the message shown (in the unified inbox, the one that received it).</summary>
    public Account ShownAccount => _account;

    /// <summary>The system web view, when it can show HTML messages; otherwise the built-in renderer.</summary>
    public HtmlEditorSupport? WebView { get; init; }

    /// <summary>Meetings by e-mail (none: invitations are shown as ordinary messages).</summary>
    public Application.Calendar.MeetingInvitations? Meetings { get; init; }

    /// <summary>Time zone of the calendar, in which invitations say when a meeting is.</summary>
    public TimeZoneInfo CalendarZone { get; init; } = TimeZoneInfo.Local;

    /// <summary>Rules, to say why a message is in the folder a rule put it in (none when not provided).</summary>
    public MailRules? Rules { get; init; }

    /// <summary>The names saved in the contacts of the device, shown in place of those of the messages (null: none).</summary>
    public ContactNames? ContactNames { get; init; }

    /// <summary>The contacts changed: the people of the message shown, and of its conversation, are named again.</summary>
    public void RefreshNames()
    {
        if (Message is not { } message)
        {
            return;
        }

        // The message shown may have left the list since: it is named again here too.
        message.RefreshSender();
        foreach (var entry in Earlier.Concat(Later))
        {
            entry.RefreshSender();
        }

        ShowRecipientNames(message.Summary);
        RaiseThreadChanged();
    }

    /// <summary>Reads signed and encrypted messages (null: shown as received).</summary>
    public Application.Smime.ISmimeReader? Smime { get; init; }

    /// <summary>Keeps a signer's certificate to encrypt answers (null: not offered).</summary>
    public Application.Smime.ISmimeKeyStore? SmimeKeys { get; init; }

    /// <summary>What S/MIME checked on the message shown, or null when it is neither signed nor encrypted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSmimeStatus))]
    [NotifyPropertyChangedFor(nameof(CanKeepSignerCertificate))]
    public partial SmimeStatusViewModel? SmimeStatus { get; private set; }

    public bool HasSmimeStatus => SmimeStatus is { Lines.Count: > 0 };

    /// <summary>The message shown was decrypted: its text exists in memory only, and quoting it asks for encryption.</summary>
    public bool IsDecrypted => SmimeStatus?.Result.Encryption == Application.Smime.SmimeEncryptionState.Decrypted;

    public bool CanKeepSignerCertificate => SmimeStatus?.Suggested is not null && SmimeKeys is not null && !_signerKept;

    private bool _signerKept;

    /// <summary>Opens the protected message again (a key was imported, the credential store unlocked).</summary>
    [RelayCommand]
    private Task RetrySmimeAsync()
    {
        if (Message is not { } message)
        {
            return Task.CompletedTask;
        }

        _settled = false;
        return ShowAsync(message, CancellationToken.None);
    }

    /// <summary>Keeps the certificate of a trusted signer to encrypt the answers; a different one already kept needs a confirmation.</summary>
    [RelayCommand]
    private async Task KeepSignerCertificateAsync()
    {
        if (SmimeStatus?.Suggested is not { } certificate || SmimeKeys is not { } keys || Message?.Summary.From?.Address is not { } sender)
        {
            return;
        }

        var import = await keys.AddRecipientAsync(sender, certificate.Der, replace: false, CancellationToken.None);
        if (import.Status == Application.Smime.SmimeRecipientImportStatus.NeedsConfirmation && import.Existing is { } existing)
        {
            var replace = await _feedback.ConfirmAsync(
                _localizer["smime.replace.title"],
                _localizer.Format("smime.replace.message", ("address", sender), ("old", SmimeStatusViewModel.Fingerprint(existing.Certificate.Sha256)), ("new", SmimeStatusViewModel.Fingerprint(certificate.Sha256))),
                _localizer["smime.replace.confirm"],
                destructive: true);
            if (!replace)
            {
                return;
            }

            import = await keys.AddRecipientAsync(sender, certificate.Der, replace: true, CancellationToken.None);
        }

        if (import.Status == Application.Smime.SmimeRecipientImportStatus.Added)
        {
            _signerKept = true;
            OnPropertyChanged(nameof(CanKeepSignerCertificate));
            _feedback.Notify(_localizer.Format("smime.keep.done", ("address", sender)));
        }
    }

    /// <summary>"Sorted into this folder by the rule …", when a rule put the message where it is; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSortedByRule))]
    public partial string SortedByRuleText { get; private set; } = string.Empty;

    public bool HasSortedByRule => SortedByRuleText.Length > 0;

    /// <summary>The invitation, answer or cancellation the message carries, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInvitation))]
    public partial InvitationCardViewModel? Invitation { get; set; }

    public bool HasInvitation => Invitation is not null;

    private bool _webViewFailed;

    /// <summary>
    /// The message body shows in the system web view, in a fixed area that scrolls by itself, below a
    /// fixed header (a native view cannot be clipped by the pane's scrolling); otherwise the whole
    /// message scrolls, rendered by the built-in renderer.
    /// </summary>
    public bool UsesWebView => WebView?.ReaderPage is not null && !_webViewFailed;

    /// <summary>The web view could not start (missing runtime…): the built-in renderer takes over.</summary>
    public void OnWebViewFailed()
    {
        if (!_webViewFailed)
        {
            _webViewFailed = true;
            OnPropertyChanged(nameof(UsesWebView));
            NotifyThreadShape();
        }
    }

    /// <summary>
    /// The whole conversation in the reader page of the system web view, one card per message, oldest
    /// first: the message selected in the list, and the others around it, each expanded or collapsed
    /// in place (a native view cannot be cut into several areas of a scrolling pane).
    /// </summary>
    public bool IsThread => UsesWebView && !IsConversationEntry && Message?.Summary.Conversation is { Count: > 1 };

    /// <summary>In a conversation, each message lists its attachments in its own card, under its text.</summary>
    public bool ShowAttachmentsPanel => HasAttachments && !IsThread;

    /// <summary>
    /// The text of a message in a text block of the application: only without the web view, whose page shows
    /// the text otherwise (the system's own selection, copy and sharing, and the addresses written as links).
    /// </summary>
    public bool ShowTextArea => ShowText && !UsesWebView;

    /// <summary>The message selected in the list, expanded in the conversation (the user can fold it).</summary>
    public bool IsFocusExpanded { get; private set; } = true;

    /// <summary>The older messages of a long conversation, folded into one line until the user asks.</summary>
    public bool OlderShown { get; private set; }

    /// <summary>Something shown in the conversation changed: a message loaded, expanded, got its images...</summary>
    public event EventHandler? ThreadChanged;

    /// <summary>Reply, reply all or forward asked from the card of a message of the conversation.</summary>
    public event EventHandler<ThreadActionEventArgs>? ActionRequested;

    /// <summary>Who handles <see cref="ActionRequested"/>: without one, the cards offer no reply.</summary>
    public bool HasActionHandler => ActionRequested is not null;

    /// <summary>Where an attachment opened from another message of the conversation is shown: the pane.</summary>
    private ReadingViewModel? _previewTarget;

    private void NotifyThreadShape()
    {
        OnPropertyChanged(nameof(IsThread));
        OnPropertyChanged(nameof(ShowAttachmentsPanel));
        OnPropertyChanged(nameof(ShowTextArea));
        OnPropertyChanged(nameof(ShowHtmlArea));
        RaiseThreadChanged();
    }

    private void RaiseThreadChanged() => ThreadChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>The card of <paramref name="id"/>: the selected message (null entry) or another one of the conversation.</summary>
    private bool TryFindCard(string? id, out ConversationEntryViewModel? entry)
    {
        entry = null;
        if (id is null || Message is not { } message)
        {
            return false;
        }

        if (id == ThreadPage.IdOf(message.Key))
        {
            return true;
        }

        entry = Earlier.Concat(Later).FirstOrDefault(e => ThreadPage.IdOf(e.Item.Key) == id);
        return entry is not null;
    }

    /// <summary>The conversation as the reader page shows it.</summary>
    public ThreadPageModel BuildThreadPage() => ThreadPage.Build(this, _localizer);

    /// <summary>Folds or unfolds a message of the conversation; unfolded the first time, it loads.</summary>
    public async Task ToggleCardAsync(string? id)
    {
        if (!TryFindCard(id, out var entry))
        {
            return;
        }

        if (entry is null)
        {
            IsFocusExpanded = !IsFocusExpanded;
            RaiseThreadChanged();
            return;
        }

        await entry.ToggleCommand.ExecuteAsync(null);
    }

    /// <summary>Shows the older messages folded into one line.</summary>
    public void ShowOlder()
    {
        OlderShown = true;
        RaiseThreadChanged();
    }

    /// <summary>Unfolds every message of the conversation, or folds them all but the selected one.</summary>
    public async Task ExpandAllAsync(bool expand)
    {
        OlderShown |= expand;
        IsFocusExpanded = true;
        var entries = Earlier.Concat(Later).Where(e => e.IsExpanded != expand).ToList();
        RaiseThreadChanged();
        await Task.WhenAll(entries.Select(e => e.ToggleCommand.ExecuteAsync(null)));
    }

    /// <summary>Opens or saves attachment <paramref name="index"/> of a message of the conversation.</summary>
    public Task OpenCardAttachmentAsync(string? id, int index, bool save)
    {
        if (!TryFindCard(id, out var entry))
        {
            return Task.CompletedTask;
        }

        var reading = entry is null ? this : entry.Reading;
        if (reading is null || index < 0 || index >= reading.Attachments.Count)
        {
            return Task.CompletedTask;
        }

        var item = reading.Attachments[index];
        return save ? reading.SaveAttachmentCommand.ExecuteAsync(item) : reading.OpenAttachmentCommand.ExecuteAsync(item);
    }

    /// <summary>Loads the remote images of a message of the conversation, for this message only.</summary>
    public Task LoadCardImagesAsync(string? id) =>
        !TryFindCard(id, out var entry) ? Task.CompletedTask
        : entry is null ? LoadImagesCommand.ExecuteAsync(null)
        : entry.Reading?.LoadImagesCommand.ExecuteAsync(null) ?? Task.CompletedTask;

    /// <summary>Reply, reply all or forward from the card of a message, once its content is loaded.</summary>
    public void RequestCardAction(string? id, ThreadAction action)
    {
        if (!TryFindCard(id, out var entry) || Message is not { } message)
        {
            return;
        }

        var (item, reading) = entry is null ? (message, this) : (entry.Item, entry.Reading);
        if (reading is { IsLoaded: true })
        {
            ActionRequested?.Invoke(this, new ThreadActionEventArgs(item, reading, action));
        }
    }

    public ReadingViewModel(Account account, MailQueries queries, AttachmentDownloads downloads, MessageImages images, PreferencesSession preferences, IFileDialogs files, IShellFeedback feedback, Localizer localizer)
    {
        _mailboxAccount = account;
        _account = account;
        _queries = queries;
        _downloads = downloads;
        _images = images;
        _preferences = preferences;
        _files = files;
        _feedback = feedback;
        _localizer = localizer;
        _preferences.Changed += OnPreferencesChanged;
    }

    private void OnPreferencesChanged(object? sender, EventArgs e) => OnLoginCodeSettingChanged();

    [RelayCommand]
    private async Task SaveAttachmentAsync(AttachmentItemViewModel? item)
    {
        if (item is null || Message is not { } message)
        {
            return;
        }

        bool succeeded;
        try
        {
            var stream = await _files.SaveFileAsync(_localizer["attachment.save"], item.FileName, CancellationToken.None);
            if (stream is null)
            {
                return;
            }

            await using (stream)
            {
                succeeded = (await _downloads.SaveAsync(_account.Id, message.Key, item.Attachment, stream, CancellationToken.None)).Succeeded;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only folder, a full disk, a file in use: said, nothing else changes.
            succeeded = false;
        }

        _feedback.Notify(succeeded
            ? _localizer.Format("attachment.saved", ("name", item.FileName))
            : _localizer.Format("attachment.failed", ("name", item.FileName)));
    }

    [RelayCommand]
    private async Task SaveAllAttachmentsAsync()
    {
        if (Message is not { } message || Attachments.Count == 0)
        {
            return;
        }

        var create = await _files.PickFolderAsync(_localizer["attachment.saveAll"], CancellationToken.None);
        if (create is null)
        {
            return;
        }

        var saved = 0;
        string? failed = null;
        foreach (var item in Attachments.ToList())
        {
            try
            {
                var stream = await create(item.FileName);
                if (stream is null)
                {
                    continue;
                }

                await using (stream)
                {
                    if ((await _downloads.SaveAsync(_account.Id, message.Key, item.Attachment, stream, CancellationToken.None)).Succeeded)
                    {
                        saved++;
                        continue;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The others are still saved; the first one that failed is named.
            }

            failed ??= item.FileName;
        }

        _feedback.Notify(failed is null
            ? _localizer.Plural("attachment.savedAll", saved)
            : _localizer.Format("attachment.failed", ("name", failed)));
    }

    /// <summary>
    /// Opens an attachment: a format the web view shows (PDF, text, image…) replaces the message body;
    /// any other file is saved to Downloads and opened by the system's default application, as a
    /// double-click would; a file that can run code is opened only after a confirmation explaining why.
    /// </summary>
    [RelayCommand]
    private async Task OpenAttachmentAsync(AttachmentItemViewModel? item)
    {
        if (item is null || Message is not { } message)
        {
            return;
        }

        var previewsPdf = WebView?.ShowsPdf ?? false;
        var mode = AttachmentOpening.ModeOf(item.Attachment, previewsPdf);
        if (mode == AttachmentOpenMode.Preview && UsesWebView && AttachmentOpening.PreviewFileName(item.Attachment, previewsPdf) is { } previewName)
        {
            await PreviewAttachmentAsync(item, message, previewName);
            return;
        }

        if (mode == AttachmentOpenMode.ConfirmThenSystem
            && !await _feedback.ConfirmAsync(
                _localizer["attachment.run.title"],
                _localizer.Format("attachment.run.message", ("name", item.FileName)),
                _localizer["attachment.run.confirm"],
                destructive: true))
        {
            return;
        }

        await DownloadAndLaunchAsync(item, message);
    }

    /// <summary>The attachment shown in place of the message body, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewing), nameof(PreviewOpeningText))]
    public partial AttachmentPreview? Preview { get; private set; }

    public bool IsPreviewing => Preview is not null;

    public string PreviewOpeningText => Preview is { IsOpening: true } opening ? _localizer.Format("attachment.opening", ("name", opening.FileName)) : string.Empty;

    /// <summary>
    /// Images open in the application's own viewer, with its tools (zoom, turn); a phone keeps the web view, which
    /// zooms under two fingers.
    /// </summary>
    public bool ShowsImagesItself { get; init; } = !DeviceTraits.IsPhone;

    /// <summary>Back to the message from an attachment preview.</summary>
    [RelayCommand]
    private void ClosePreview()
    {
        var opening = _opening;
        _opening = null;
        opening?.Cancel();
        var preview = Preview;
        Preview = null;
        Discard(preview);
    }

    /// <summary>The previewed attachment, in the system's default application instead.</summary>
    [RelayCommand]
    private Task OpenPreviewExternallyAsync() =>
        Preview is { } preview && (preview.Source ?? this) is { Message: { } message } source ? source.DownloadAndLaunchAsync(preview.Item, message) : Task.CompletedTask;

    /// <summary>Saves the previewed attachment, from the message it belongs to.</summary>
    [RelayCommand]
    private Task SavePreviewAsync() =>
        Preview is { } preview ? (preview.Source ?? this).SaveAttachmentCommand.ExecuteAsync(preview.Item) : Task.CompletedTask;

    /// <summary>
    /// The wait before saying that an attachment is on its way: one that comes at once (opened before, a quick server)
    /// shows by itself, without a flash of that in between.
    /// </summary>
    internal static readonly TimeSpan OpeningNoticeDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>The attachment being read to be shown here; ended by Back, another message or another attachment.</summary>
    private CancellationTokenSource? _opening;

    /// <summary>
    /// Shows an attachment in place of the message body. When the server takes its time, the preview says so meanwhile,
    /// and Back gives it up.
    /// </summary>
    private async Task PreviewAttachmentAsync(AttachmentItemViewModel item, MessageItemViewModel message, string previewName)
    {
        // An attachment of another message of the conversation shows where the body is: in the pane.
        var target = _previewTarget ?? this;
        var shown = target.Message;
        target.ClosePreview();
        using var opening = new CancellationTokenSource();
        target._opening = opening;
        AttachmentPreview? preview;
        try
        {
            var reading = ReadPreviewAsync(item, message, previewName, opening.Token);
            if (await Task.WhenAny(reading, Task.Delay(OpeningNoticeDelay, CancellationToken.None)) != reading && !opening.IsCancellationRequested)
            {
                target.Preview = new AttachmentPreview(item, null) { Source = this };
            }

            preview = await reading;
        }
        catch (Exception) when (!opening.IsCancellationRequested)
        {
            // Whatever went wrong, the message never stays behind a file that will not come.
            target.ClosePreview();
            throw;
        }
        finally
        {
            if (ReferenceEquals(target._opening, opening))
            {
                target._opening = null;
            }
        }

        if (opening.IsCancellationRequested)
        {
            // Given up: what shows by now is something else.
            Discard(preview);
            return;
        }

        if (!ReferenceEquals(Message, message) || !ReferenceEquals(target.Message, shown))
        {
            // The message it belongs to left the pane during the download, and so does what said it was opening.
            Discard(preview);
            target.ClosePreview();
            return;
        }

        if (preview is null)
        {
            target.ClosePreview();
            _feedback.Notify(_localizer.Format("attachment.openFailed", ("name", item.FileName)));
            return;
        }

        target.Preview = preview;
    }

    /// <summary>The attachment, ready to be shown: an image decoded, or a temporary copy for the web view. Null: it could not be read.</summary>
    private async Task<AttachmentPreview?> ReadPreviewAsync(AttachmentItemViewModel item, MessageItemViewModel message, string previewName, CancellationToken cancellationToken)
    {
        if (ShowsImagesItself && ImagePreviews.IsViewable(item.FileName) && item.Attachment.Size <= ImagePreviews.MaxBytes)
        {
            if (await ReadContentAsync(item, message, cancellationToken) is not { } content)
            {
                return null;
            }

            if (content.Length <= ImagePreviews.MaxBytes && await Task.Run(() => PictureImages.DecodeForViewing(content), CancellationToken.None) is { } image)
            {
                return new AttachmentPreview(item, null, image) { Source = this };
            }

            // A damaged file, or a size it does not announce: left to the web view.
        }

        CreatedFile? file;
        try
        {
            file = await _files.CreatePreviewFileAsync(previewName, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            file = null;
        }

        return file is not null && await WriteAttachmentAsync(item, message, file, cancellationToken)
            ? new AttachmentPreview(item, new Uri(file.Path)) { Source = this }
            : null;
    }

    /// <summary>The attachment in memory, or null when it cannot be read.</summary>
    private async Task<byte[]?> ReadContentAsync(AttachmentItemViewModel item, MessageItemViewModel message, CancellationToken cancellationToken)
    {
        try
        {
            using var buffer = new MemoryStream();
            return (await _downloads.SaveAsync(_account.Id, message.Key, item.Attachment, buffer, cancellationToken)).Succeeded ? buffer.ToArray() : null;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Lets go of what a preview holds: its image, its temporary copy.</summary>
    private void Discard(AttachmentPreview? preview)
    {
        preview?.Image?.Dispose();
        if (preview?.Address is { } address)
        {
            _files.DeletePreviewFile(address.LocalPath);
        }
    }

    private async Task DownloadAndLaunchAsync(AttachmentItemViewModel item, MessageItemViewModel message)
    {
        CreatedFile? file;
        try
        {
            file = await _files.CreateInDownloadsAsync(item.FileName, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            file = null;
        }

        var written = file is null ? Task.FromResult(false) : WriteAttachmentAsync(item, message, file, CancellationToken.None);
        if (await Task.WhenAny(written, Task.Delay(OpeningNoticeDelay, CancellationToken.None)) != written)
        {
            _feedback.Notify(_localizer.Format("attachment.opening", ("name", item.FileName)));
        }

        if (!await written || file is null)
        {
            _feedback.Notify(_localizer.Format("attachment.failed", ("name", item.FileName)));
            return;
        }

        var name = Path.GetFileName(file.Path);
        _feedback.Notify(await _files.LaunchFileAsync(file.Path, CancellationToken.None)
            ? _localizer.Format("attachment.downloaded", ("name", name))
            : _localizer.Format("attachment.downloadedNotOpened", ("name", name)));
    }

    /// <summary>Writes the attachment into a file just created; an incomplete file is removed.</summary>
    private async Task<bool> WriteAttachmentAsync(AttachmentItemViewModel item, MessageItemViewModel message, CreatedFile file, CancellationToken cancellationToken)
    {
        bool succeeded;
        await using (file.Content)
        {
            try
            {
                succeeded = (await _downloads.SaveAsync(_account.Id, message.Key, item.Attachment, file.Content, cancellationToken)).Succeeded;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                succeeded = false;
            }
        }

        if (!succeeded)
        {
            _files.DeleteIncompleteFile(file);
        }

        return succeeded;
    }

    public ObservableCollection<AttachmentItemViewModel> Attachments { get; } = [];

    /// <summary>A message shown inside a conversation: it never loads a conversation of its own.</summary>
    public bool IsConversationEntry { get; init; }

    /// <summary>Messages of the conversation before the one shown, oldest first (collapsed).</summary>
    public ObservableCollection<ConversationEntryViewModel> Earlier { get; } = [];

    /// <summary>Messages of the conversation after the one shown (a reply sent from another folder).</summary>
    public ObservableCollection<ConversationEntryViewModel> Later { get; } = [];

    public bool HasEarlier => Earlier.Count > 0;

    public bool HasLater => Later.Count > 0;

    /// <summary>The loaded content (used to quote replies and forward attachments).</summary>
    public MessageContent? Content { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(IsLoading), nameof(IsLoaded), nameof(IsUnavailable), nameof(HasMessage), nameof(ShowHtml), nameof(ShowText), nameof(ShowSafeTextNotice), nameof(ShowHtmlArea), nameof(ShowTextArea))]
    public partial ReadingState State { get; set; }

    /// <summary>Sanitized HTML of the message (no script, nothing fetched), or null for a plain-text message.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHtml), nameof(ShowText), nameof(HasHtml), nameof(ShowSafeTextNotice), nameof(ShowHtmlArea), nameof(ShowTextArea))]
    public partial string? Html { get; set; }

    /// <summary>The user's choice for this message: formatted (default) or plain text.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHtml), nameof(ShowText), nameof(FormatToggleText), nameof(ShowSafeTextNotice), nameof(ShowHtmlArea), nameof(ShowTextArea))]
    public partial bool PreferHtml { get; set; } = true;

    /// <summary>Remote images found in the message and not loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBlockedImages), nameof(BlockedImagesText), nameof(HasPrivacyNotice), nameof(PrivacySummaryText))]
    public partial int BlockedRemoteImages { get; set; }

    /// <summary>Tracking pixels detected in the message (blocked or loaded).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTrackerNotice), nameof(TrackerNoticeText), nameof(HasPrivacyNotice), nameof(PrivacySummaryText))]
    public partial int TrackingPixels { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrackersBlocked), nameof(TrackerNoticeText), nameof(PrivacySummaryText))]
    public partial int BlockedTrackingPixels { get; set; }

    /// <summary>A label is shown in the message where each tracking pixel stands.</summary>
    [ObservableProperty]
    public partial bool HighlightTrackers { get; set; }

    // The display is prepared again with or without the labels; nothing more is requested than what was already allowed.
    partial void OnHighlightTrackersChanged(bool value) => UiTasks.Observe(LoadRemoteImagesAsync(always: true));

    /// <summary>What is known of each tracking pixel of the message, without any request.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TrackerDetailViewModel> TrackerDetails { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailedImages), nameof(FailedImagesText))]
    public partial int FailedImages { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingImages { get; set; }

    /// <summary>The user chose to keep the tracking pixels of this message blocked: the notice goes away.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTrackerNotice), nameof(HasPrivacyNotice), nameof(PrivacySummaryText))]
    public partial bool TrackerNoticeDismissed { get; set; }

    public bool HasHtml => Html is not null;

    public bool ShowHtml => IsLoaded && Html is not null && PreferHtml;

    public bool ShowText => IsLoaded && !ShowHtml;

    /// <summary>Kept visible while the next message loads: toggling a native WebView2 can leave it blank.</summary>
    public bool ShowHtmlArea => IsThread || ShowHtml || IsLoading || (ShowText && UsesWebView);

    /// <summary>An HTML message shown as text (old cache or the user's choice).</summary>
    public bool ShowSafeTextNotice => ShowText && WasHtml;

    public string FormatToggleText => _localizer[PreferHtml ? "reading.format.text" : "reading.format.html"];

    public bool HasBlockedImages => BlockedRemoteImages > 0;

    partial void OnBlockedRemoteImagesChanged(int value) => OnPropertyChanged(nameof(CanTrustImages));

    public string BlockedImagesText => _localizer.Plural("reading.remoteImagesBlocked", BlockedRemoteImages);

    public bool ShowTrackerNotice => TrackingPixels > 0 && _preferences.Current.WarnTrackingPixels && !TrackerNoticeDismissed;

    public bool TrackersBlocked => BlockedTrackingPixels > 0;

    public string TrackerNoticeText => TrackersBlocked
        ? _localizer.Plural("reading.trackers.blocked", BlockedTrackingPixels)
        : _localizer.Plural("reading.trackers.loaded", TrackingPixels);

    /// <summary>Something was kept out of the message for the user's privacy (a phone sums it up on one line).</summary>
    public bool HasPrivacyNotice => HasBlockedImages || ShowTrackerNotice;

    /// <summary>"Blocked: 2 remote images, 1 tracking pixel", or what is known of the pixels once loaded.</summary>
    public string PrivacySummaryText
    {
        get
        {
            List<string> blocked = [];
            if (HasBlockedImages)
            {
                blocked.Add(_localizer.Plural("reading.privacy.images", BlockedRemoteImages));
            }

            if (ShowTrackerNotice && TrackersBlocked)
            {
                blocked.Add(_localizer.Plural("reading.privacy.pixels", BlockedTrackingPixels));
            }

            return blocked.Count > 0
                ? _localizer.Format("reading.privacy.blocked", ("items", string.Join(_localizer["reading.privacy.separator"], blocked)))
                : ShowTrackerNotice ? TrackerNoticeText : string.Empty;
        }
    }

    public bool HasFailedImages => FailedImages > 0;

    public string FailedImagesText => _localizer.Plural("reading.remoteImagesFailed", FailedImages);

    [ObservableProperty]
    public partial MessageItemViewModel? Message { get; set; }

    [ObservableProperty]
    public partial string Body { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RecipientsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DetailsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowDetails { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSafeTextNotice))]
    public partial bool WasHtml { get; set; }

    [ObservableProperty]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool IsEmpty => State == ReadingState.Empty;

    public bool IsLoading => State == ReadingState.Loading;

    public bool IsLoaded => State == ReadingState.Loaded;

    public bool IsUnavailable => State == ReadingState.Unavailable;

    public bool HasMessage => State != ReadingState.Empty;

    public bool HasAttachments => Attachments.Count > 0;

    public string AttachmentsTitle => _localizer.Plural("reading.attachments", Attachments.Count);

    public string SenderAddress => Message?.Summary.From?.Address ?? string.Empty;

    public string DateText => Message?.TimeText ?? string.Empty;

    public string FullDateText => Message is null ? string.Empty : DisplayFormat.FullDate(Message.Summary.Date, _localizer);

    private MessageItemViewModel? _pending;

    // The message shown is loaded with its conversation: selecting it again reloads nothing.
    private bool _settled;

    public async Task ShowAsync(MessageItemViewModel? message, CancellationToken cancellationToken)
    {
        // The list was refreshed and the same message is selected again (a new row for it): nothing to
        // reload, the body stays as it is instead of being emptied and shown again.
        if (message is not null && Message is { } current && _settled
            && current.Key == message.Key && current.Summary.Conversation?.Count == message.Summary.Conversation?.Count
            && ReferenceEquals(_account, message.Owner ?? _mailboxAccount))
        {
            _pending = message;
            Message = message;
            return;
        }

        Reset(message);
        if (message is null)
        {
            State = ReadingState.Empty;
            return;
        }

        ShowRecipients(message.Summary);
        State = ReadingState.Loading;
        UiTasks.Observe(ShowPlacementAsync(message, cancellationToken));

        // The other messages of the conversation come from the local cache: listed while the body loads.
        var thread = LoadConversationAsync(message, cancellationToken);
        try
        {
            if (!await ShowContentAsync(message, cancellationToken))
            {
                UiTasks.Observe(thread);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            UiTasks.Observe(thread);
            return;
        }
#pragma warning disable CA1031 // Whatever fails, the pane never stays on "Loading message…".
        catch (Exception ex)
#pragma warning restore CA1031
        {
            UiTasks.Report(ex);
            if (!ReferenceEquals(_pending, message))
            {
                UiTasks.Observe(thread);
                return;
            }

            // The text and the attachments are there: only an extra (invitation, code) is missing. Otherwise, the pane says so.
            if (Content is null)
            {
                UiTasks.Observe(thread);
                ErrorText = _localizer["reading.unavailable"];
                State = ReadingState.Unavailable;
                return;
            }
        }

        State = ReadingState.Loaded;
        RaiseThreadChanged();
        await thread;
        _settled = ReferenceEquals(_pending, message) && !cancellationToken.IsCancellationRequested;
        await LoadRemoteImagesAsync();
        await LoadTrustedImagesAsync(message);
    }

    /// <summary>Says which rule put the message in its folder, when one did (and it has not moved since).</summary>
    private async Task ShowPlacementAsync(MessageItemViewModel message, CancellationToken cancellationToken)
    {
        if (Rules is not { } rules || IsConversationEntry)
        {
            return;
        }

        RulePlacementRecord? placement;
        try
        {
            placement = await rules.PlacementOfAsync(_account.Id, message.Summary, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (placement is not null && ReferenceEquals(_pending, message))
        {
            SortedByRuleText = _localizer.Format("reading.sortedByRule", ("rule", placement.Rule), ("date", DisplayFormat.FullDate(placement.At, _localizer)));
        }
    }

    /// <summary>Empties the pane for <paramref name="message"/> (or for nothing).</summary>
    private void Reset(MessageItemViewModel? message)
    {
        _settled = false;
        SortedByRuleText = string.Empty;
        SmimeStatus = null;
        ClearLoginCode();
        _signerKept = false;
        _pending = message;
        _account = message?.Owner ?? _mailboxAccount;
        Message = message;
        Content = null;
        OnPropertyChanged(nameof(UnsubscribeOptions));
        OnPropertyChanged(nameof(CanUnsubscribe));
        Invitation = null;
        ClosePreview();
        Attachments.Clear();
        Body = string.Empty;
        WasHtml = false;
        Html = null;
        ResetRemoteImages();
        ClearConversation();
        PreferHtml = true;
        ShowDetails = false;
        IsFocusExpanded = true;
        OlderShown = false;
        NotifyThreadShape();
        OnPropertyChanged(nameof(HasAttachments));
        OnPropertyChanged(nameof(ShowAttachmentsPanel));
        OnPropertyChanged(nameof(SenderAddress));
        OnPropertyChanged(nameof(DateText));
        OnPropertyChanged(nameof(FullDateText));
    }

    private void ShowRecipientNames(Domain.Mail.MessageSummary summary) =>
        RecipientsText = ThreadPage.Recipients(summary, _account, _localizer, ContactNames);

    private void ShowRecipients(Domain.Mail.MessageSummary summary)
    {
        ShowRecipientNames(summary);
        DetailsText = _localizer.Format("reading.details.to", ("recipients", DisplayText.List(_localizer, summary.To.Select(a => a.Address))));
    }

    /// <summary>
    /// Reads the body (the cache, else the server) and shows it with its invitation and attachments. False when
    /// another message was chosen meanwhile, or when the body is unavailable (the pane then says why).
    /// </summary>
    private async Task<bool> ShowContentAsync(MessageItemViewModel message, CancellationToken cancellationToken)
    {
        var result = await _queries.GetContentAsync(_account.Id, message.Summary.Key, cancellationToken);
        if (!ReferenceEquals(_pending, message))
        {
            return false;
        }

        if (result.Status != ContentStatus.Loaded || result.Content is null)
        {
            ErrorText = result.Failure is { ServerOutcome: { } outcome }
                ? _localizer.Format("reading.unavailable.server", ("reason", _localizer[$"probe.outcome.{outcome}"]))
                : _localizer["reading.unavailable"];
            State = ReadingState.Unavailable;
            return false;
        }

        var content = result.Content;
        if (content.ProtectedMime is { } protectedMime && Smime is { } smime)
        {
            // Checked and decrypted from the original bytes each time; decrypted text stays in this view only.
            var read = await smime.ReadAsync(_account.Id, protectedMime, message.Summary.From?.Address, cancellationToken);
            if (!ReferenceEquals(_pending, message))
            {
                return false;
            }

            SmimeStatus = new SmimeStatusViewModel(read, message.Summary.From?.Address, _localizer);
            NoteSignatures(read);
            if (read.Content is { } inner)
            {
                content = content with
                {
                    PlainText = inner.PlainText,
                    HadHtml = inner.HadHtml,
                    Html = inner.Html,
                    BlockedRemoteImages = inner.BlockedRemoteImages,
                    Cc = inner.Cc,
                    Attachments = inner.Attachments,
                    Calendar = inner.Calendar,
                };
            }
        }

        Body = content.PlainText;
        WasHtml = content.HadHtml;
        if (content.Html is { } stored)
        {
            // First render without any request; replies and forwards quote this form, never remote images.
            _storedHtml = stored;
            var blocked = await _images.PrepareAsync(stored, _account.EmailAddress, RemoteImagePolicy.None, cancellationToken);
            if (!ReferenceEquals(_pending, message))
            {
                return false;
            }

            content = content with { Html = blocked.Html };
            Show(blocked);
        }

        if (content.Cc.Count > 0)
        {
            DetailsText += "\n" + _localizer.Format("reading.details.cc", ("recipients", DisplayText.List(_localizer, content.Cc.Select(a => a.Address))));
        }

        foreach (var attachment in content.Attachments)
        {
            Attachments.Add(new AttachmentItemViewModel(attachment, _localizer) { Open = OpenAttachmentCommand, Save = SaveAttachmentCommand });
        }

        // The message is whole from here on: what follows are extras, which it is shown without when they fail.
        Content = content;
        OnPropertyChanged(nameof(HasAttachments));
        OnPropertyChanged(nameof(ShowAttachmentsPanel));
        OnPropertyChanged(nameof(AttachmentsTitle));
        OnPropertyChanged(nameof(UnsubscribeOptions));
        OnPropertyChanged(nameof(CanUnsubscribe));
        FindLoginCode(message, content);
        if (Meetings is { } meetings && content.Calendar is not null)
        {
            var card = await InvitationCardViewModel.CreateAsync(content.Calendar, _account, meetings, _feedback, _localizer, CalendarZone, message.Summary.From?.Address, cancellationToken);
            if (!ReferenceEquals(_pending, message))
            {
                return false;
            }

            Invitation = card;
        }

        return true;
    }

    /// <summary>The other messages of a conversation, around the one shown.</summary>
    private async Task LoadConversationAsync(MessageItemViewModel message, CancellationToken cancellationToken)
    {
        if (IsConversationEntry || message.Summary.Conversation is not { Count: > 1 } conversation)
        {
            return;
        }

        IReadOnlyList<Domain.Mail.MessageSummary> thread;
        try
        {
            thread = await _queries.GetConversationAsync(_account.Id, conversation.ThreadId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_pending, message))
        {
            return;
        }

        var now = message.Summary.Date;
        var shown = thread.FirstOrDefault(m => m.Key == message.Key || (m.MessageIdHeader is { } id && id == message.Summary.MessageIdHeader));
        foreach (var summary in thread.Where(m => !ReferenceEquals(m, shown)))
        {
            var entry = new ConversationEntryViewModel(
                new MessageItemViewModel(summary, _localizer, now, ContactNames) { Owner = _account },
                DisplayFormat.FullDate(summary.Date, _localizer),
                CreateEntryReading);
            entry.PropertyChanged += OnEntryChanged;
            (summary.Date <= message.Summary.Date ? Earlier : Later).Add(entry);
        }

        OnPropertyChanged(nameof(HasEarlier));
        OnPropertyChanged(nameof(HasLater));
        RaiseThreadChanged();

        // As in any conversation view: the messages not read yet are unfolded.
        if (IsThread)
        {
            foreach (var unread in Earlier.Concat(Later).Where(e => e.Item.Summary.IsUnread && !e.IsExpanded).ToList())
            {
                UiTasks.Observe(unread.ToggleCommand.ExecuteAsync(null));
            }
        }
    }

    private ReadingViewModel CreateEntryReading()
    {
        var reading = new ReadingViewModel(_account, _queries, _downloads, _images, _preferences, _files, _feedback, _localizer)
        {
            IsConversationEntry = true,
            ContactNames = ContactNames,
            Headers = Headers,
            PreferencesStore = PreferencesStore,
            Meetings = Meetings,
            CalendarZone = CalendarZone,
            Smime = Smime,
            SmimeKeys = SmimeKeys,
            _previewTarget = this,
        };
        reading.PropertyChanged += OnEntryReadingChanged;
        return reading;
    }

    private void OnEntryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConversationEntryViewModel.IsExpanded) or nameof(ConversationEntryViewModel.Reading))
        {
            RaiseThreadChanged();
        }
    }

    private void OnEntryReadingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(State) or nameof(Html) or nameof(BlockedRemoteImages) or nameof(IsLoadingImages) or nameof(PreferHtml))
        {
            RaiseThreadChanged();
        }
    }

    private void ClearConversation()
    {
        foreach (var entry in Earlier.Concat(Later))
        {
            entry.PropertyChanged -= OnEntryChanged;
            if (entry.Reading is { } reading)
            {
                reading.PropertyChanged -= OnEntryReadingChanged;
            }

            entry.Dispose();
        }

        Earlier.Clear();
        Later.Clear();
        OnPropertyChanged(nameof(HasEarlier));
        OnPropertyChanged(nameof(HasLater));
    }

    /// <summary>Loads the remote images of this message, even when the settings do not load them automatically.</summary>
    [RelayCommand]
    private Task LoadImagesAsync()
    {
        _imagesRequested = true;
        return LoadRemoteImagesAsync();
    }

    /// <summary>The user decided to load the tracking pixels of this message anyway.</summary>
    [RelayCommand]
    private Task LoadTrackersAsync()
    {
        _trackersRequested = true;
        return LoadRemoteImagesAsync();
    }

    [RelayCommand]
    private void KeepTrackersBlocked() => TrackerNoticeDismissed = true;

    /// <summary>How the message read offers to leave its mailing list (nothing: it offers no way).</summary>
    public UnsubscribeOptions UnsubscribeOptions => UnsubscribeOptions.Parse(Content?.ListUnsubscribe, Content?.OneClickUnsubscribe ?? false);

    /// <summary>The message comes from a mailing list that says how to leave it: "Unsubscribe" is shown by its subject.</summary>
    public bool CanUnsubscribe => UnsubscribeOptions.Best != UnsubscribeWay.None;

    // ---- Images of a sender the user chose to trust -------------------------------------------------

    /// <summary>Reads the proofs of origin of a message from the server (none: trusting a sender is not offered).</summary>
    public MessageHeaders? Headers { get; init; }

    /// <summary>Where the list of trusted senders is kept.</summary>
    public Shirmail.Application.Preferences.IPreferencesStore? PreferencesStore { get; init; }

    /// <summary>Why the images of a trusted sender were not loaded this time (empty: nothing to say).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImageTrustNotice))]
    public partial string ImageTrustNotice { get; set; } = string.Empty;

    public bool HasImageTrustNotice => ImageTrustNotice.Length > 0;

    /// <summary>"Always for this sender" is offered: images are blocked, and the sender is not trusted yet.</summary>
    public bool CanTrustImages => Headers is not null && HasBlockedImages && !_preferences.Current.LoadRemoteImages
        && ImageTrust.Normalize(SenderAddress) is not null && !ImageTrust.IsTrusted(_preferences.Current, SenderAddress);

    /// <summary>The message at hand proves it comes from its sender's domain; null when the server could not be asked.</summary>
    private async Task<bool?> IsOriginProvenAsync(MessageItemViewModel message)
    {
        if (Headers is not { } headers)
        {
            return null;
        }

        try
        {
            var read = await Task.Run(() => headers.LoadAsync(_account.Id, message.Summary.Key, CancellationToken.None));
            return read.Succeeded ? ImageTrust.IsProven(read.Origin, message.Summary.From?.Address) : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// A message of a trusted sender: its images load by themselves only when this very message proves where it
    /// comes from. Otherwise they stay blocked, and the reason is said.
    /// </summary>
    private async Task LoadTrustedImagesAsync(MessageItemViewModel message)
    {
        if (_imagesRequested || BlockedRemoteImages == 0 || !ImageTrust.IsTrusted(_preferences.Current, message.Summary.From?.Address))
        {
            return;
        }

        var proven = await IsOriginProvenAsync(message);
        if (!ReferenceEquals(_pending, message) || _imagesRequested)
        {
            return;
        }

        if (proven == true)
        {
            _imagesRequested = true;
            await LoadRemoteImagesAsync();
        }
        else
        {
            ImageTrustNotice = _localizer[proven is null ? "reading.images.trust.unchecked" : "reading.images.trust.unproven"];
        }
    }

    /// <summary>
    /// "Always for this sender": asked and confirmed by the user, and accepted only when the message at hand
    /// proves it comes from that sender. The images of this message are then loaded.
    /// </summary>
    [RelayCommand]
    private async Task AlwaysLoadImagesAsync()
    {
        if (Message is not { } message || ImageTrust.Normalize(SenderAddress) is not { } sender)
        {
            return;
        }

        if (!await _feedback.ConfirmAsync(_localizer.Format("reading.images.trust.title", ("sender", sender)), _localizer["reading.images.trust.text"], _localizer["reading.images.trust.confirm"], destructive: false))
        {
            return;
        }

        var proven = await IsOriginProvenAsync(message);
        if (!ReferenceEquals(Message, message))
        {
            return;
        }

        if (proven != true)
        {
            ImageTrustNotice = _localizer[proven is null ? "reading.images.trust.unchecked" : "reading.images.trust.refused"];
            return;
        }

        var preferences = ImageTrust.With(_preferences.Current, sender).Normalize();
        _preferences.Current = preferences;
        if (PreferencesStore is { } store)
        {
            await store.SaveAsync(preferences, CancellationToken.None);
        }

        ImageTrustNotice = string.Empty;
        OnPropertyChanged(nameof(CanTrustImages));
        _feedback.Notify(_localizer.Format("reading.images.trust.done", ("sender", sender)));
        await LoadImagesAsync();
    }

    /// <summary>
    /// Second render, with the images the policy allows. Superseded when another message is shown;
    /// a failed image only falls back to its alternative text.
    /// </summary>
    private async Task LoadRemoteImagesAsync(bool always = false)
    {
        var message = _pending;
        var policy = MessageImages.PolicyFor(_preferences.Current, _imagesRequested, _trackersRequested) with
        {
            TrackerMark = HighlightTrackers ? _localizer["reading.trackers.mark"] : null,
        };
        var wanted = (policy.LoadImages && BlockedRemoteImages > 0) || (policy.LoadTrackers && BlockedTrackingPixels > 0);
        if (_storedHtml is not { } stored || !(wanted || always))
        {
            return;
        }

        _imagesCts?.Cancel();
        _imagesCts?.Dispose();
        var cts = _imagesCts = new CancellationTokenSource();
        IsLoadingImages = wanted;
        try
        {
            var prepared = await _images.PrepareAsync(stored, _account.EmailAddress, policy, cts.Token);
            if (ReferenceEquals(_pending, message) && !cts.IsCancellationRequested)
            {
                Show(prepared);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_imagesCts, cts))
            {
                IsLoadingImages = false;
            }
        }
    }

    private void Show(PreparedHtml prepared)
    {
        Html = prepared.Html;
        BlockedRemoteImages = prepared.BlockedImages;
        TrackingPixels = prepared.Trackers;
        BlockedTrackingPixels = prepared.BlockedTrackers;
        TrackerDetails = [.. prepared.TrackerDetails.Select((t, i) => TrackerDetailViewModel.From(t, i + 1, _localizer))];
        FailedImages = prepared.FailedImages;
    }

    /// <summary>Stops a download of remote images still running.</summary>
    public void Dispose()
    {
        _preferences.Changed -= OnPreferencesChanged;
        ClearLoginCode();
        ClosePreview();
        ClearConversation();
        _imagesCts?.Cancel();
        _imagesCts?.Dispose();
        _imagesCts = null;
    }

    private void ResetRemoteImages()
    {
        _imagesCts?.Cancel();
        _imagesCts?.Dispose();
        _imagesCts = null;
        _storedHtml = null;
        _imagesRequested = false;
        _trackersRequested = false;
        ImageTrustNotice = string.Empty;
        IsLoadingImages = false;
        HighlightTrackers = false;
        TrackerNoticeDismissed = false;
        BlockedRemoteImages = 0;
        TrackingPixels = 0;
        BlockedTrackingPixels = 0;
        TrackerDetails = [];
        FailedImages = 0;
    }

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;

    [RelayCommand]
    private void ToggleFormat() => PreferHtml = !PreferHtml;

    /// <summary>
    /// A link clicked in an HTML message. Only web and mail links are accepted, and the real address
    /// is shown before anything opens: the text of a link can lie about where it goes.
    /// Returns the address the user agreed to open, or null; the view that asked opens it, once
    /// (the same message is shown by several views, which must not all open it).
    /// </summary>
    public Task<Uri?> ApproveLinkAsync(string? address) => LinkApproval.ApproveAsync(_feedback, _localizer, address);
}
