// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A ready-made reply in a list: its name, subject and the start of its text.</summary>
public sealed class TemplateItemViewModel
{
    private const int PreviewLength = 110;

    public TemplateItemViewModel(MessageTemplate template, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(localizer);
        Template = template;
        var flat = string.Join(' ', template.Body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Preview = DisplayText.Shorten(localizer, flat, PreviewLength);
        AccessibleName = DisplayText.List(localizer, Name, Preview);
    }

    public MessageTemplate Template { get; }

    public string Name => Template.Name;

    public string Subject => Template.Subject;

    public bool HasSubject => Template.Subject.Length > 0;

    public string Preview { get; }

    public string AccessibleName { get; }

    /// <summary>The search box finds a template by its name, subject or text.</summary>
    public bool Matches(string search) =>
        string.IsNullOrWhiteSpace(search)
        || Name.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase)
        || Subject.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase)
        || Template.Body.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>
/// The "Templates" page: ready-made replies listed in their order on the left, the one chosen (or a new one)
/// edited on the right. Create, edit, duplicate, move and delete; the list waits while a change is unsaved.
/// </summary>
public sealed partial class TemplatesViewModel : ObservableObject, IRichTextHost, IOverlayPage
{
    // Escape asks before losing a template being written.
    void IOverlayPage.RequestClose() => CloseCommand.Execute(null);

    private readonly MessageTemplates _templates;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;
    private readonly IFileDialogs? _files;
    private List<TemplateItemViewModel> _all = [];
    private bool _loadingEditor;

    // After new content is shown, the editor reports it back (normalized): that is not a change by the user.
    private bool _absorbEcho = true;

    public TemplatesViewModel(MessageTemplates templates, IShellFeedback feedback, Localizer localizer, HtmlEditorSupport? editor = null, IFileDialogs? files = null)
    {
        _templates = templates;
        _feedback = feedback;
        _localizer = localizer;
        _files = files;
        Editor = editor is { IsAvailable: true } ? editor : null;
    }

    /// <summary>The template is written in the formatted (WYSIWYG) editor, like a message; else as plain text.</summary>
    public HtmlEditorSupport? Editor { get; private set; }

    public bool IsFormatted => Editor is not null;

    /// <summary>Formatted text of the template being edited (null: plain text only).</summary>
    [ObservableProperty]
    public partial string? EditHtml { get; set; }

    string? IRichTextHost.HtmlBody => EditHtml ?? TextToHtml(EditBody);

    public string EditorPlaceholder => _localizer["templates.placeholder"];

    public string EditorLabel => _localizer["templates.field.body"];

    public string PastedFileName => _localizer["compose.pastedFile"];

    public Func<Task>? FlushEditor { get; set; }

    public event EventHandler<string>? ImagePicked;

    public event EventHandler<string>? ContentReplaced;

    // Templates never receive a template; the event exists for the editor's sake.
    event EventHandler<(string Text, string Html)>? IRichTextHost.TemplateInserted
    {
        add { }
        remove { }
    }

    private static string TextToHtml(string text) => EditorContent.TextToHtml(text);

    public void OnEditorChanged(string html, string text, string? own = null, string? ownHtml = null)
    {
        if (_absorbEcho)
        {
            // The content just shown, as the editor writes it: the new reference, not a change.
            _absorbEcho = false;
            _loadingEditor = true;
            try
            {
                EditHtml = html;
                EditBody = text;
            }
            finally
            {
                _loadingEditor = false;
            }

            return;
        }

        if (html != EditHtml || text != EditBody)
        {
            EditHtml = html;
            EditBody = text;
        }
    }

    public void OnEditorUnavailable()
    {
        Editor = null;
        OnPropertyChanged(nameof(Editor));
        OnPropertyChanged(nameof(IsFormatted));
    }

    public void OnEditorImageRejected() => ErrorText = _localizer["editor.image.rejected"];

    public void OnEditorAttachmentTooLarge() => ErrorText = _localizer["templates.noFiles"];

    /// <summary>A template carries text only: a file dropped on it is not kept, and that is said.</summary>
    public void AddFiles(IReadOnlyList<PickedFile> picked) => ErrorText = _localizer["templates.noFiles"];

    public async Task<bool> OnEditorShortcutAsync(string name)
    {
        switch (name)
        {
            case "save" when SaveCommand.CanExecute(null):
                await SaveCommand.ExecuteAsync(null);
                return true;
            case "close":
                await CloseCommand.ExecuteAsync(null);
                return true;
            default:
                return false;
        }
    }

    [RelayCommand]
    private async Task InsertImageAsync()
    {
        if (_files is null)
        {
            return;
        }

        foreach (var file in await _files.PickFilesAsync(_localizer["editor.image"], CancellationToken.None))
        {
            if (EditorContent.ImageDataUri(file) is not { } image)
            {
                ErrorText = _localizer["editor.image.rejected"];
                continue;
            }

            ImagePicked?.Invoke(this, image);
        }
    }

    public event EventHandler? CloseRequested;

    /// <summary>The templates changed (saved, deleted, moved): an open editor refreshes its list.</summary>
    public event EventHandler? Changed;

    public ObservableCollection<TemplateItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(CanMove))]
    public partial TemplateItemViewModel? SelectedItem { get; set; }

    /// <summary>A new template is being written (not in the list yet).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(EditorTitle), nameof(CanMove))]
    public partial bool IsNew { get; set; }

    [ObservableProperty]
    public partial string EditName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditSubject { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditBody { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseAnother))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(RevertCommand))]
    public partial bool HasChanges { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SavedText { get; set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    public bool IsEditing => IsNew || SelectedItem is not null;

    /// <summary>No template at all yet: the page explains what they are for.</summary>
    public bool IsEmpty => _all.Count == 0 && !IsNew;

    public bool HasNoMatch => _all.Count > 0 && Items.Count == 0;

    /// <summary>The list can be used only when nothing is waiting to be saved.</summary>
    public bool CanChooseAnother => !HasChanges;

    public bool CanMove => !IsNew && SelectedItem is not null && string.IsNullOrWhiteSpace(SearchText);

    public string EditorTitle => _localizer[IsNew ? "templates.new" : "templates.edit"];

    public async Task LoadAsync(CancellationToken cancellationToken, TemplateId? select = null)
    {
        // A template unchanged keeps its row (and so its place in the list, its selection and focus).
        var previous = _all.ToDictionary(i => i.Template.Id);
        _all = [.. (await _templates.ListAsync(cancellationToken)).Select(t => previous.TryGetValue(t.Id, out var same) && same.Template == t ? same : new TemplateItemViewModel(t, _localizer))];
        Filter();
        SelectedItem = select is { } id ? Items.FirstOrDefault(i => i.Template.Id == id) : Items.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void Filter()
    {
        var keep = SelectedItem?.Template.Id;
        ListMerge.Apply(Items, [.. _all.Where(i => i.Matches(SearchText))], i => i.Template.Id, i => i.Template.Id, i => i, ReferenceEquals);

        if (keep is { } id && Items.FirstOrDefault(i => i.Template.Id == id) is { } again)
        {
            SelectedItem = again;
        }

        OnPropertyChanged(nameof(HasNoMatch));
        OnPropertyChanged(nameof(CanMove));
    }

    partial void OnSearchTextChanged(string value) => Filter();

    partial void OnSelectedItemChanged(TemplateItemViewModel? value)
    {
        if (value is not null)
        {
            IsNew = false;
        }

        LoadEditor(value?.Template);
    }

    private void LoadEditor(MessageTemplate? template)
    {
        _loadingEditor = true;
        try
        {
            EditName = template?.Name ?? string.Empty;
            EditSubject = template?.Subject ?? string.Empty;
            EditBody = template?.Body ?? string.Empty;
            EditHtml = template?.HtmlBody;
        }
        finally
        {
            _loadingEditor = false;
        }

        if (IsFormatted)
        {
            _absorbEcho = true;
            ContentReplaced?.Invoke(this, EditHtml ?? TextToHtml(EditBody));
        }

        HasChanges = false;
        ErrorText = string.Empty;
        SavedText = string.Empty;
    }

    partial void OnEditNameChanged(string value) => Touched();

    partial void OnEditSubjectChanged(string value) => Touched();

    partial void OnEditBodyChanged(string value) => Touched();

    partial void OnEditHtmlChanged(string? value) => Touched();

    private void Touched()
    {
        if (!_loadingEditor)
        {
            HasChanges = true;
            SavedText = string.Empty;
        }
    }

    [RelayCommand]
    private void New()
    {
        SelectedItem = null;
        IsNew = true;
        LoadEditor(null);
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Starts a new template already filled (from the message being written).</summary>
    public void StartNew(string name, string subject, string body, string? html = null)
    {
        New();
        EditName = name;
        EditSubject = subject;
        EditBody = body;
        EditHtml = html;
        if (IsFormatted)
        {
            _absorbEcho = true;
            ContentReplaced?.Invoke(this, html ?? TextToHtml(body));
        }
    }

    [RelayCommand(CanExecute = nameof(HasChanges))]
    private async Task SaveAsync()
    {
        if (FlushEditor is { } flush)
        {
            await flush();
        }

        // Edited as plain text (no web engine): a changed text loses its former formatting.
        var html = IsFormatted ? EditHtml
            : SelectedItem is { } kept && kept.Template.Body == EditBody ? kept.Template.HtmlBody
            : null;
        var current = IsNew || SelectedItem is null
            ? new MessageTemplate(new TemplateId(0), EditName, EditSubject, EditBody, 0, default) { HtmlBody = html }
            : SelectedItem.Template with { Name = EditName, Subject = EditSubject, Body = EditBody, HtmlBody = html };
        var result = await _templates.SaveAsync(current, CancellationToken.None);
        if (!result.Saved)
        {
            ErrorText = _localizer.Format($"templates.problem.{result.Problem}", ("max", result.Problem == TemplateProblem.NameTooLong ? MessageTemplates.MaxNameLength : MessageTemplates.MaxBodyLength));
            return;
        }

        HasChanges = false;
        IsNew = false;
        await LoadAsync(CancellationToken.None, result.Template!.Id);
        SavedText = _localizer["templates.saved"];
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets the unsaved changes (a new template is dropped).</summary>
    [RelayCommand(CanExecute = nameof(HasChanges))]
    private void Revert()
    {
        if (IsNew)
        {
            IsNew = false;
            SelectedItem = Items.FirstOrDefault();
            LoadEditor(SelectedItem?.Template);
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }

        LoadEditor(SelectedItem?.Template);
    }

    [RelayCommand]
    private async Task DuplicateAsync()
    {
        if (SelectedItem is not { } item || HasChanges)
        {
            return;
        }

        var copy = await _templates.DuplicateAsync(item.Template.Id, name => _localizer.Format("templates.copyName", ("name", name)), CancellationToken.None);
        if (copy is not null)
        {
            SearchText = string.Empty;
            await LoadAsync(CancellationToken.None, copy.Id);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (SelectedItem is not { } item || !await _feedback.ConfirmAsync(
                _localizer["templates.delete.title"], _localizer.Format("templates.delete.message", ("name", item.Name)), _localizer["templates.delete.confirm"], destructive: true))
        {
            return;
        }

        var index = Items.IndexOf(item);
        await _templates.DeleteAsync(item.Template.Id, CancellationToken.None);
        await LoadAsync(CancellationToken.None);
        SelectedItem = Items.Count == 0 ? null : Items[Math.Clamp(index, 0, Items.Count - 1)];
        Changed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private Task MoveUpAsync() => MoveAsync(-1);

    [RelayCommand]
    private Task MoveDownAsync() => MoveAsync(1);

    private async Task MoveAsync(int offset)
    {
        if (!CanMove || HasChanges || SelectedItem is not { } item)
        {
            return;
        }

        if (await _templates.MoveAsync(item.Template.Id, offset, CancellationToken.None))
        {
            await LoadAsync(CancellationToken.None, item.Template.Id);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Closing with unsaved changes asks first: they would be lost.</summary>
    [RelayCommand]
    private async Task CloseAsync()
    {
        if (HasChanges && !await _feedback.ConfirmAsync(
                _localizer["templates.unsaved.title"], _localizer["templates.unsaved.message"], _localizer["templates.unsaved.confirm"], destructive: true))
        {
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
