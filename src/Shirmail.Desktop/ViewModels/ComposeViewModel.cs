// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

public enum ComposeKind
{
    New,
    Reply,
    Forward,
    Draft,
}

public enum ComposeOutcome
{
    Closed,
    Sent,
    Queued,
    Discarded,
}

/// <summary>How the message leaves once the checks before sending are passed.</summary>
public enum SendMode
{
    /// <summary>Sent now.</summary>
    Send,

    /// <summary>Sent now; the answered message then goes to Archive.</summary>
    SendAndArchive,

    /// <summary>Set by "Send later": same checks as Send, then a send time is chosen.</summary>
    Schedule,
}

/// <summary>An attachment chip of the composer.</summary>
public sealed class ComposeAttachmentViewModel(DraftAttachment attachment, Localizer localizer)
{
    public DraftAttachment Attachment { get; } = attachment;

    public string FileName => Attachment.FileName;

    public string SizeText { get; } = DisplayFormat.FileSize(attachment.Size, localizer);
}

/// <summary>
/// Message editor. Drafts are saved locally (automatically when closing), sending goes through the
/// outbox; nothing is sent without the explicit Send action. The body is written in the formatted
/// (HTML) editor when this computer has a web engine for it, otherwise as plain text.
/// </summary>
public sealed partial class ComposeViewModel : ObservableObject, IRichTextHost
{
    /// <summary>The shortcuts in force, for Send and Save in this window.</summary>
    public Shortcuts.ShortcutService? Shortcuts { get; init; }

    private readonly Composer _composer;
    private readonly SendMessage _send;
    private readonly IFileDialogs _files;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;
    private readonly RecipientSuggestions? _recipients;
    private readonly HtmlEditorSupport? _editorSupport;

    /// <summary>How long a sent message waits, so that its sending can be undone (zero: sent at once).</summary>
    public TimeSpan UndoSendDelay { get; init; }
    private readonly ComposeKind _kind;
    private Draft _draft;
    private bool _dirty;

    // Sent, discarded or closed: the automatic save must not bring the draft back.
    private bool _finished;
    private Task _autoSave = Task.CompletedTask;

    // The words the user wrote, without the quoted original (formatted editor); null in plain text.
    private string? _ownText;
    private string? _ownHtml;
    private bool _attachmentReminderDismissed;

    /// <summary>How often a changed draft is saved on this computer while it is being written.</summary>
    public static readonly TimeSpan AutoSaveInterval = TimeSpan.FromSeconds(10);

    /// <summary>Largest image the editor accepts (PNG, JPEG, GIF or WebP), as in the editor page.</summary>
    public const long MaxInlineImageBytes = EditorContent.MaxInlineImageBytes;

    public ComposeViewModel(Account account, Draft draft, ComposeKind kind, Composer composer, SendMessage send, IFileDialogs files, IShellFeedback feedback, Localizer localizer, HtmlEditorSupport? editor = null, RecipientSuggestions? recipients = null, ContactBook? contacts = null)
    {
        _recipients = recipients;
        ToField = Field(localizer, contacts, v => To = v);
        CcField = Field(localizer, contacts, v => Cc = v);
        BccField = Field(localizer, contacts, v => Bcc = v);
        _kind = kind;
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        Account = account;
        _draft = draft;
        _composer = composer;
        _send = send;
        _files = files;
        _feedback = feedback;
        _localizer = localizer;
        To = draft.To;
        Cc = draft.Cc;
        Bcc = draft.Bcc;
        Subject = draft.Subject;
        Body = draft.Body;
        _editorSupport = editor;
        Editor = editor is { IsAvailable: true } ? editor : null;
        HtmlBody = Editor is null ? null : draft.HtmlBody ?? EditorContent.TextToHtml(draft.Body);
        ShowCcBcc = draft.Cc.Length > 0 || draft.Bcc.Length > 0;
        foreach (var attachment in draft.Attachments)
        {
            Attachments.Add(new ComposeAttachmentViewModel(attachment, localizer));
        }

        _dirty = false;
        RefreshAttachmentReminder();
    }

    public event EventHandler<ComposeOutcome>? Closed;

    /// <summary>The recipient fields as chips; <see cref="To"/>, <see cref="Cc"/> and <see cref="Bcc"/> follow them.</summary>
    public RecipientFieldViewModel ToField { get; }

    public RecipientFieldViewModel CcField { get; }

    public RecipientFieldViewModel BccField { get; }

    // Set while a field writes its list back, so that it is not read again into chips.
    private bool _fromField;

    private RecipientFieldViewModel Field(Localizer localizer, ContactBook? contacts, Action<string> write)
    {
        var field = new RecipientFieldViewModel(localizer, contacts, _recipients is { } known ? known.SavedNameOf : null);
        field.Changed += (_, _) =>
        {
            _fromField = true;
            try
            {
                write(field.Text);
            }
            finally
            {
                _fromField = false;
            }
        };
        field.CopyRequested += (_, address) => StatusText = _localizer.Format("recipient.copied", ("address", address));
        return field;
    }

    /// <summary>What is still typed in the recipient fields becomes chips (before sending).</summary>
    public void CommitRecipients()
    {
        ToField.Commit();
        CcField.Commit();
        BccField.Commit();
    }

    /// <summary>An image chosen with "Insert an image", as a data URI, for the editor to insert.</summary>
    public event EventHandler<string>? ImagePicked;

    /// <summary>Web editor settings, or null when the body is edited as plain text.</summary>
    public HtmlEditorSupport? Editor { get; private set; }

    public bool IsFormatted => Editor is not null;

    /// <summary>Set by the view: reads the editor's latest content before saving or sending.</summary>
    public Func<Task>? FlushEditor { get; set; }

    public string EditorPlaceholder => _localizer["editor.placeholder"];

    /// <summary>File name given to a pasted file that has none (a picture from the clipboard).</summary>
    public string PastedFileName => _localizer["compose.pastedFile"];

    public string EditorLabel => _localizer["compose.body"];

    /// <summary>The account the message goes out from (the "From" field).</summary>
    public Account Account { get; private set; }

    public string FromText => SenderOption.Format(Account);

    /// <summary>Every account the message can go out from; one: no choice is offered.</summary>
    public IReadOnlyList<SenderOption> Senders { get; init; } = [];

    public bool CanChooseSender => Senders.Count > 1;

    /// <summary>The "From" account chosen in the list.</summary>
    public SenderOption? SelectedSender
    {
        get => Senders.FirstOrDefault(s => s.Account.Id == Account.Id);
        set
        {
            if (value is not null && value.Account.Id != Account.Id)
            {
                ChangeSender(value.Account);
            }
        }
    }

    /// <summary>
    /// The message goes out from another account: its draft moves there, and the signature follows.
    /// The previous account's signature, when it is still in the body, gives way to the new one;
    /// otherwise the new one is added where that account puts it (below a new message, above the
    /// quoted message of a reply or forward when the account wants it there).
    /// </summary>
    public void ChangeSender(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var previous = Account;
        Account = account;
        _draft = _draft with { AccountId = account.Id };
        var isNew = _kind == ComposeKind.New;
        var wanted = isNew || account.SignatureOnReplies;
        Body = ComposeRules.SwapSignatureText(
            Body, ComposeRules.SignatureText(previous.Signature), wanted ? ComposeRules.SignatureText(account.Signature) : string.Empty, atEnd: isNew);

        if (HtmlBody is { } html)
        {
            var replaced = ComposeRules.SwapSignatureHtml(
                html, ComposeRules.SignatureHtml(previous.Signature, previous.SignatureHtml), wanted ? ComposeRules.SignatureHtml(account.Signature, account.SignatureHtml) : string.Empty, atEnd: isNew);
            if (!ReferenceEquals(replaced, html))
            {
                HtmlBody = replaced;
                ContentReplaced?.Invoke(this, replaced);
            }
        }

        _dirty = true;
        OnPropertyChanged(nameof(Account));
        OnPropertyChanged(nameof(FromText));
        OnPropertyChanged(nameof(SelectedSender));
        SmimeSenderChanged();
    }

    /// <summary>The formatted body changed outside the editor (new sender's signature): the editor shows it.</summary>
    public event EventHandler<string>? ContentReplaced;

    public string Title => _localizer[$"compose.title.{_kind}"];

    public ObservableCollection<ComposeAttachmentViewModel> Attachments { get; } = [];

    public ObservableCollection<string> Errors { get; } = [];

    public bool HasAttachments => Attachments.Count > 0;

    /// <summary>The event carried by the message (a meeting, its update, a cancellation), shown as its .ics file.</summary>
    public bool HasCalendarPart => _draft.Calendar is not null;

    public string CalendarPartName => _localizer[_draft.Calendar?.Method switch
    {
        "CANCEL" => "compose.calendarFile.cancel",
        "REPLY" => "compose.calendarFile.reply",
        _ => "compose.calendarFile.invite",
    }];

    public bool HasErrors => Errors.Count > 0;

    [ObservableProperty]
    public partial string To { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Cc { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Bcc { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Subject { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Body { get; set; } = string.Empty;

    /// <summary>Formatted body (HTML editor); null in plain-text mode.</summary>
    [ObservableProperty]
    public partial string? HtmlBody { get; set; }

    [ObservableProperty]
    public partial bool ShowCcBcc { get; set; }

    /// <summary>A send is under way (checks, questions, then sending): every way to send or save waits for it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(SendAndArchiveCommand), nameof(ScheduleSendCommand), nameof(FixRecipientsAndSendCommand), nameof(KeepRecipientsAndSendCommand), nameof(SendWithoutAttachmentCommand), nameof(SaveDraftCommand), nameof(DiscardCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    internal Draft CurrentDraft => _draft with
    {
        To = To,
        Cc = Cc,
        Bcc = Bcc,
        Subject = Subject,
        Body = Body,
        HtmlBody = IsFormatted ? HtmlBody : null,
        Attachments = [.. Attachments.Select(a => a.Attachment)],
    };

    /// <summary>Content reported by the HTML editor (formatted body, its text alternative and the user's own words).</summary>
    public void OnEditorChanged(string html, string text, string? own = null, string? ownHtml = null)
    {
        if (!IsFormatted)
        {
            return;
        }

        _ownHtml = ownHtml ?? _ownHtml;

        if (own is not null && own != _ownText)
        {
            _ownText = own;
            RefreshAttachmentReminder();
        }

        if (html == HtmlBody && text == Body)
        {
            return;
        }

        HtmlBody = html;
        Body = text;
    }

    /// <summary>Ctrl+Enter sends, Ctrl+S saves the draft, Esc closes (the draft is saved).</summary>
    public async Task<bool> OnEditorShortcutAsync(string name)
    {
        switch (name)
        {
            case "send" when SendCommand.CanExecute(null):
                await SendCommand.ExecuteAsync(null);
                return true;
            case "save" when SaveDraftCommand.CanExecute(null):
                await SaveDraftCommand.ExecuteAsync(null);
                return true;
            case "close":
                await CloseCommand.ExecuteAsync(null);
                return true;
            default:
                return false;
        }
    }

    /// <summary>A file pasted or dropped into the editor is larger than an attachment may be.</summary>
    public void OnEditorAttachmentTooLarge() => SetErrors([_localizer["compose.error.AttachmentsTooLarge"]]);

    /// <summary>The web editor could not start: keep writing as plain text (the text is kept).</summary>
    public void OnEditorUnavailable()
    {
        if (!IsFormatted)
        {
            return;
        }

        Editor = null;
        HtmlBody = null;
        OnPropertyChanged(nameof(Editor));
        OnPropertyChanged(nameof(IsFormatted));
        StatusText = _localizer["editor.unavailable"];
    }

    /// <summary>The editor refused a pasted or dropped image (type or size).</summary>
    public void OnEditorImageRejected() => StatusText = _localizer["editor.image.rejected"];

    /// <summary>
    /// Suggestions for the recipient being typed in a field (<paramref name="typed"/>, up to the caret), from
    /// the contacts and the local cache, without the addresses already in the field.
    /// </summary>
    public async Task<IReadOnlyList<RecipientSuggestionItem>> SuggestRecipientsAsync(RecipientFieldViewModel field, string typed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (_recipients is null)
        {
            return [];
        }

        var chosen = field.Addresses;
        var found = await _recipients.SuggestAsync(typed, chosen, cancellationToken);
        return [.. found.Select(a => new RecipientSuggestionItem(a, _recipients.SavedNameOf(a.Address)))];
    }

    [RelayCommand]
    private async Task InsertImageAsync()
    {
        var picked = await _files.PickFilesAsync(_localizer["editor.image"], CancellationToken.None);
        foreach (var file in picked)
        {
            if (EditorContent.ImageDataUri(file) is not { } image)
            {
                StatusText = _localizer["editor.image.rejected"];
                continue;
            }

            ImagePicked?.Invoke(this, image);
        }
    }

    [RelayCommand]
    private void ToggleCcBcc() => ShowCcBcc = !ShowCcBcc;

    [RelayCommand]
    private async Task AttachAsync()
    {
        AddFiles(await _files.PickFilesAsync(_localizer["compose.attach"], CancellationToken.None));
    }

    /// <summary>Files chosen, dropped or pasted: attached as long as the total stays within the limit.</summary>
    public void AddFiles(IReadOnlyList<PickedFile> picked)
    {
        ArgumentNullException.ThrowIfNull(picked);
        var total = Attachments.Sum(a => a.Attachment.Size);
        foreach (var file in picked)
        {
            if (total + file.Content.LongLength > ComposeRules.MaxAttachmentBytes)
            {
                SetErrors([_localizer["compose.error.AttachmentsTooLarge"]]);
                break;
            }

            total += file.Content.LongLength;
            Attachments.Add(new ComposeAttachmentViewModel(new DraftAttachment(file.Name, file.ContentType, file.Content), _localizer));
        }

        _dirty |= picked.Count > 0;
        OnPropertyChanged(nameof(HasAttachments));
        RefreshAttachmentReminder();
    }

    [RelayCommand]
    private void RemoveAttachment(ComposeAttachmentViewModel? attachment)
    {
        if (attachment is not null && Attachments.Remove(attachment))
        {
            _dirty = true;
            OnPropertyChanged(nameof(HasAttachments));
            RefreshAttachmentReminder();
        }
    }

    /// <summary>Ready-made replies (set by the shell; none: the editor offers no templates).</summary>
    public MessageTemplates? Templates { get; init; }

    /// <summary>Shows a page over the editor, in its own window (set by the shell).</summary>
    public Action<TemplatesViewModel>? ShowPage { get; init; }

    public bool HasTemplates => Templates is not null;

    private List<TemplateItemViewModel> _allTemplates = [];

    /// <summary>The templates offered by the "Templates" button, filtered by <see cref="TemplateSearch"/>.</summary>
    public ObservableCollection<TemplateItemViewModel> TemplateChoices { get; } = [];

    [ObservableProperty]
    public partial string TemplateSearch { get; set; } = string.Empty;

    /// <summary>No template saved yet: the list explains how to make one.</summary>
    public bool HasNoTemplates => _allTemplates.Count == 0;

    public bool HasNoTemplateMatch => _allTemplates.Count > 0 && TemplateChoices.Count == 0;

    /// <summary>A template to put at the caret: plain text, and the same as escaped paragraphs for the formatted editor.</summary>
    public event EventHandler<(string Text, string Html)>? TemplateInserted;

    /// <summary>Reads the templates again (when the list is opened, or after they were changed).</summary>
    public async Task LoadTemplatesAsync()
    {
        if (Templates is null)
        {
            return;
        }

        _allTemplates = [.. (await Templates.ListAsync(CancellationToken.None)).Select(t => new TemplateItemViewModel(t, _localizer))];
        FilterTemplates();
        OnPropertyChanged(nameof(HasNoTemplates));
    }

    private void FilterTemplates()
    {
        TemplateChoices.Clear();
        foreach (var item in _allTemplates.Where(t => t.Matches(TemplateSearch)))
        {
            TemplateChoices.Add(item);
        }

        OnPropertyChanged(nameof(HasNoTemplateMatch));
    }

    partial void OnTemplateSearchChanged(string value) => FilterTemplates();

    /// <summary>Puts a template where the caret is; its subject fills an empty subject.</summary>
    [RelayCommand]
    private void InsertTemplate(TemplateItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(Subject) && item.HasSubject)
        {
            Subject = item.Subject;
        }

        var text = item.Template.Body;
        var html = item.Template.HtmlBody ?? EditorContent.TextToHtml(text);
        TemplateInserted?.Invoke(this, (text, html));
        _dirty = true;
        TemplateSearch = string.Empty;
    }

    [RelayCommand]
    private Task ManageTemplatesAsync() => OpenTemplatesPageAsync(null);

    /// <summary>The message being written becomes a new template, reviewed in the Templates page before it is saved.</summary>
    [RelayCommand]
    private async Task SaveAsTemplateAsync()
    {
        await FlushAsync();
        var body = ComposeRules.OwnText(IsFormatted && _ownText is not null ? _ownText : Body);
        var name = !string.IsNullOrWhiteSpace(Subject) ? Subject.Trim()
            : body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        var html = IsFormatted && !string.IsNullOrWhiteSpace(_ownHtml) ? _ownHtml : null;
        await OpenTemplatesPageAsync(page => page.StartNew(name.Length > MessageTemplates.MaxNameLength ? name[..MessageTemplates.MaxNameLength] : name, Subject.Trim(), body, html));
    }

    private async Task OpenTemplatesPageAsync(Action<TemplatesViewModel>? prepare)
    {
        if (Templates is null || ShowPage is null)
        {
            return;
        }

        var page = new TemplatesViewModel(Templates, _feedback, _localizer, _editorSupport, _files);
        await page.LoadAsync(CancellationToken.None);
        page.Changed += OnTemplatesChanged;
        page.CloseRequested += (_, _) => page.Changed -= OnTemplatesChanged;
        prepare?.Invoke(page);
        ShowPage(page);
    }

    private void OnTemplatesChanged(object? sender, EventArgs e) => UiTasks.Observe(LoadTemplatesAsync());

    /// <summary>Archives the message a reply answered, as the Archive button would (set by the shell).</summary>
    public Func<MessageKey, Task>? ArchiveReplied { get; init; }

    /// <summary>"Send and archive" is offered on a reply, when the answered message can be archived.</summary>
    public bool CanSendAndArchive => _draft.RepliedMessage is not null && ArchiveReplied is not null;

    // How the message was asked to leave, kept while a note at the bottom (address fix, attachment) asks first.
    private SendMode _pendingMode;

    // Recipient addresses with a likely slip in their domain, and the ones the user chose to keep as typed.
    private readonly Dictionary<string, string> _recipientFixes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _keptAddresses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The corrected addresses offered by the note at the bottom ("Did you mean …?").</summary>
    [ObservableProperty]
    public partial string RecipientFixText { get; set; } = string.Empty;

    public bool ShowsRecipientFix => _recipientFixes.Count > 0;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task SendAsync() => SendCoreAsync(SendMode.Send);

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task SendAndArchiveAsync() => SendCoreAsync(SendMode.SendAndArchive);

    /// <summary>Opens the "Send later" dialog (set by the shell); the chosen time in UTC, or null when cancelled.</summary>
    public Func<DateTimeOffset?, Task<DateTimeOffset?>>? ChooseSendTime { get; init; }

    public bool CanScheduleSend => ChooseSendTime is not null;

    /// <summary>This draft is scheduled: a note says when it leaves, and offers to cancel that.</summary>
    public bool IsScheduled => _draft.ScheduledAt is not null;

    public string ScheduledText => _draft.ScheduledAt is { } at
        ? _localizer.Format("compose.scheduledNote", ("when", ScheduleSendViewModel.Describe(at.ToLocalTime().DateTime, _localizer)))
        : string.Empty;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task ScheduleSendAsync() => SendCoreAsync(SendMode.Schedule);

    [RelayCommand]
    private void Unschedule()
    {
        _draft = _draft with { ScheduledAt = null };
        _dirty = true;
        OnPropertyChanged(nameof(IsScheduled));
        OnPropertyChanged(nameof(ScheduledText));
    }

    /// <summary>
    /// Keeps the message as a draft that leaves on its own at the chosen time (local only): it can still be
    /// opened, changed, sent at once or deleted from the Outbox until then.
    /// </summary>
    private async Task ScheduleCoreAsync(Draft draft)
    {
        if (ChooseSendTime is not { } choose || await choose(_draft.ScheduledAt) is not { } when)
        {
            return;
        }

        _draft = await _composer.SaveAsync(draft with { ScheduledAt = when }, CancellationToken.None);
        _dirty = false;
        _finished = true;
        _feedback.Notify(_localizer.Format("compose.scheduled", ("when", ScheduleSendViewModel.Describe(when.ToLocalTime().DateTime, _localizer))));
        Closed?.Invoke(this, ComposeOutcome.Queued);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task FixRecipientsAndSendAsync()
    {
        foreach (var (typed, fixedAddress) in _recipientFixes.ToList())
        {
            To = ComposeRules.ReplaceAddress(To, typed, fixedAddress);
            Cc = ComposeRules.ReplaceAddress(Cc, typed, fixedAddress);
            Bcc = ComposeRules.ReplaceAddress(Bcc, typed, fixedAddress);
        }

        SetRecipientFixes([]);
        return SendCoreAsync(_pendingMode);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task KeepRecipientsAndSendAsync()
    {
        _keptAddresses.UnionWith(_recipientFixes.Keys);
        SetRecipientFixes([]);
        return SendCoreAsync(_pendingMode);
    }

    private void SetRecipientFixes(IEnumerable<(string Typed, string Fixed)> fixes)
    {
        _recipientFixes.Clear();
        foreach (var (typed, fixedAddress) in fixes)
        {
            _recipientFixes[typed] = fixedAddress;
        }

        RecipientFixText = _localizer.Format("compose.typo.text", ("addresses", DisplayText.List(_localizer, _recipientFixes.Values)));
        OnPropertyChanged(nameof(ShowsRecipientFix));
    }

    /// <summary>
    /// One send at a time, from the first check to the end: a second Send (or Send later) pressed meanwhile is
    /// ignored, and the automatic save waits, so that a sent message never comes back as a draft.
    /// </summary>
    private async Task SendCoreAsync(SendMode mode)
    {
        if (IsBusy || _finished)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await SendCheckedAsync(mode);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SendCheckedAsync(SendMode mode)
    {
        _pendingMode = mode;
        CommitRecipients();
        await _autoSave;
        await FlushAsync();
        var draft = CurrentDraft;
        var (validation, invalid, to, cc, bcc) = SendMessage.Validate(draft);
        if (validation != SendValidation.Valid)
        {
            SetErrors(validation == SendValidation.InvalidRecipient
                ? [.. invalid.Select(i => _localizer.Format("compose.error.InvalidRecipient", ("recipient", i)))]
                : [_localizer[$"compose.error.{validation}"]]);
            return;
        }

        // "gmial.com": the note at the bottom offers the corrected address before anything leaves.
        var fixes = to.Addresses.Concat(cc.Addresses).Concat(bcc.Addresses)
            .Select(a => a.Address)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(a => !_keptAddresses.Contains(a))
            .Select(a => (Typed: a, Fixed: ComposeRules.SuggestAddressFix(a)))
            .Where(f => f.Fixed is not null)
            .Select(f => (f.Typed, f.Fixed!))
            .ToList();
        if (fixes.Count > 0)
        {
            SetRecipientFixes(fixes);
            return;
        }

        // The text announces an attachment and there is none: the reminder at the bottom asks first.
        if (ShowsAttachmentReminder)
        {
            IsAttachmentReminderBlocking = true;
            return;
        }

        if (string.IsNullOrWhiteSpace(draft.Subject) && !await _feedback.ConfirmAsync(
                _localizer["compose.noSubject.title"], _localizer["compose.noSubject.message"], _localizer["compose.send"], destructive: false))
        {
            return;
        }

        // An answer to an encrypted message leaving unencrypted: asked first, never silently.
        if (await ConfirmUnprotectedQuoteAsync(draft) is not { } confirmed)
        {
            return;
        }

        draft = confirmed;

        // A save started before this send is over before anything leaves.
        await _autoSave;
        if (mode == SendMode.Schedule)
        {
            // The choice made now is kept with the scheduled draft: it is not asked again when it leaves.
            await ScheduleCoreAsync(draft.UnprotectedQuoteConfirmed ? draft with { QuotesEncrypted = false } : draft);
            return;
        }

        StatusText = _localizer["compose.sending"];
        SetErrors([]);
        var result = await _send.ExecuteAsync(draft, CancellationToken.None, UndoSendDelay);
        if (!result.Accepted)
        {
            StatusText = string.Empty;
            SetErrors(result.Validation == SendValidation.SmimeNotReady && result.SmimeIssues.Count > 0
                ? DescribeSmime(result.SmimeIssues)
                : [_localizer[$"compose.error.{result.Validation}"]]);
            return;
        }

        _finished = true;
        if (UndoSendDelay > TimeSpan.Zero && result.Item is { } waiting)
        {
            // It leaves once the delay is over; until then the main window offers to undo it.
            _feedback.SendAfterDelay(waiting, draft, _kind, UndoSendDelay);
            ArchiveRepliedIfAsked(draft, mode);
            Closed?.Invoke(this, ComposeOutcome.Queued);
            return;
        }

        var delivered = result.Delivery is { Sent: > 0 } && result.Delivery.Waiting == 0 && result.Delivery.NeedsAttention == 0;
        _feedback.ReportSent(SentRecipients(draft), draft.Subject, delivered);
        ArchiveRepliedIfAsked(draft, mode);
        Closed?.Invoke(this, delivered ? ComposeOutcome.Sent : ComposeOutcome.Queued);
    }

    /// <summary>Every recipient of the draft (To, Cc and Bcc), as written.</summary>
    internal static string SentRecipients(Draft draft) =>
        string.Join(", ", new[] { draft.To, draft.Cc, draft.Bcc }.Where(part => !string.IsNullOrWhiteSpace(part)));

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task SaveDraftAsync()
    {
        await FlushAsync();
        await SaveAsync();
        StatusText = _localizer["compose.draftSaved"];
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task DiscardAsync()
    {
        if (!CurrentDraft.IsEmpty && !await _feedback.ConfirmAsync(
                _localizer["compose.discard.title"], _localizer["compose.discard.message"], _localizer["compose.discard.confirm"], destructive: true))
        {
            return;
        }

        _finished = true;
        await _autoSave;
        await _composer.DiscardAsync(_draft.Id, CancellationToken.None);
        Closed?.Invoke(this, ComposeOutcome.Discarded);
    }

    /// <summary>Closing never loses text: a non-empty draft is saved first.</summary>
    [RelayCommand]
    private async Task CloseAsync()
    {
        // Sending: the send closes the editor itself (saving now would bring the sent message back as a draft).
        if (_finished || IsBusy)
        {
            return;
        }

        await _autoSave;
        await FlushAsync();
        if (!CurrentDraft.IsEmpty && (_dirty || _draft.IsNew))
        {
            await SaveAsync();
            _feedback.Notify(_localizer["compose.draftSaved"]);
        }

        _finished = true;
        Closed?.Invoke(this, ComposeOutcome.Closed);
    }

    /// <summary>
    /// Saves a changed draft on this computer only (never on the server), every <see cref="AutoSaveInterval"/>
    /// while the message is open: a crash or a power cut loses at most a few seconds of writing.
    /// </summary>
    public Task AutoSaveAsync()
    {
        if (_finished || IsBusy || !_dirty || !_autoSave.IsCompleted)
        {
            return _autoSave;
        }

        _autoSave = SaveInBackgroundAsync();
        return _autoSave;
    }

    private async Task SaveInBackgroundAsync()
    {
        await FlushAsync();
        if (_finished || IsBusy || CurrentDraft.IsEmpty)
        {
            return;
        }

        await SaveAsync();
        StatusText = _localizer.Format("compose.autoSaved", ("time", _draft.UpdatedAt.ToLocalTime().ToString("t", _localizer.Culture)));
    }

    /// <summary>The text speaks of an attachment and none is added: a quiet reminder at the bottom of the window.</summary>
    [ObservableProperty]
    public partial bool ShowsAttachmentReminder { get; set; }

    /// <summary>Send was pressed while the reminder was shown: it now offers to send without the attachment.</summary>
    [ObservableProperty]
    public partial bool IsAttachmentReminderBlocking { get; set; }

    [RelayCommand]
    private void DismissAttachmentReminder()
    {
        _attachmentReminderDismissed = true;
        RefreshAttachmentReminder();
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task SendWithoutAttachmentAsync()
    {
        _attachmentReminderDismissed = true;
        RefreshAttachmentReminder();
        await SendCoreAsync(_pendingMode);
    }

    /// <summary>The message is on its way: with "Send and archive", the answered message goes to Archive.</summary>
    private void ArchiveRepliedIfAsked(Draft draft, SendMode mode)
    {
        if (mode == SendMode.SendAndArchive && draft.RepliedMessage is { } replied && ArchiveReplied is { } archive)
        {
            UiTasks.Observe(archive(replied));
        }
    }

    private void RefreshAttachmentReminder()
    {
        ShowsAttachmentReminder = !_attachmentReminderDismissed && Attachments.Count == 0
            && ComposeRules.MentionsAttachment(IsFormatted && _ownText is not null ? _ownText : Body);
        if (!ShowsAttachmentReminder)
        {
            IsAttachmentReminderBlocking = false;
        }
    }

    private bool CanAct() => !IsBusy;

    private async Task FlushAsync()
    {
        if (IsFormatted && FlushEditor is { } flush)
        {
            await flush();
        }
    }

    private async Task SaveAsync()
    {
        _draft = await _composer.SaveAsync(CurrentDraft, CancellationToken.None);
        _dirty = false;
    }

    private void SetErrors(IReadOnlyList<string> errors)
    {
        Errors.Clear();
        foreach (var error in errors)
        {
            Errors.Add(error);
        }

        OnPropertyChanged(nameof(HasErrors));
    }

    partial void OnToChanged(string value) => RecipientsChanged(ToField, value);

    partial void OnCcChanged(string value) => RecipientsChanged(CcField, value);

    partial void OnBccChanged(string value) => RecipientsChanged(BccField, value);

    private void RecipientsChanged(RecipientFieldViewModel? field, string value)
    {
        // Set from code (an address fix): the chips are rebuilt from the text.
        if (!_fromField)
        {
            field?.Load(value);
        }

        RecipientsChanged();
    }

    // Recipients edited by hand: the "Did you mean" note no longer applies.
    private void RecipientsChanged()
    {
        _dirty = true;
        if (SignMessage || EncryptMessage)
        {
            UiTasks.Observe(RefreshSmimeAsync());
        }

        if (_recipientFixes.Count > 0)
        {
            SetRecipientFixes([]);
        }
    }

    partial void OnSubjectChanged(string value) => _dirty = true;

    partial void OnBodyChanged(string value)
    {
        _dirty = true;
        if (!IsFormatted || _ownText is null)
        {
            RefreshAttachmentReminder();
        }
    }

    partial void OnHtmlBodyChanged(string? value) => _dirty = true;
}

/// <summary>An account a message can go out from, as the "From" list shows it.</summary>
public sealed record SenderOption(Account Account)
{
    public string Text => Format(Account);

    public string BrushKey => Services.DisplayFormat.AccountBrushKey(Account);

    /// <summary>What a screen reader says of the choice in force.</summary>
    public override string ToString() => Text;

    public static string Format(Account account) =>
        ComposeRules.FormatRecipients([new MailboxAddress(string.IsNullOrWhiteSpace(account.DisplayName) ? null : account.DisplayName, account.EmailAddress)]);
}
