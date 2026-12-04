// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The signature of an account written in the formatted editor (bold, colours, links, a logo or a photo): its
/// HTML and its text, reported to the account's settings. Images go inside the signature (sent within each
/// message), never as a link to a picture elsewhere.
/// </summary>
public sealed partial class SignatureEditorViewModel : ObservableObject, IRichTextHost
{
    private readonly Localizer _localizer;
    private readonly IFileDialogs? _files;
    private readonly Action _changed;

    // After content is shown, the editor reports it back (normalized): that is the reference, not a change.
    private bool _absorbEcho = true;

    public SignatureEditorViewModel(HtmlEditorSupport editor, Localizer localizer, IFileDialogs? files, Action changed)
    {
        Editor = editor;
        _localizer = localizer;
        _files = files;
        _changed = changed;
    }

    public HtmlEditorSupport? Editor { get; private set; }

    /// <summary>The formatted editor works; else the signature is typed as plain text.</summary>
    public bool IsAvailable => Editor is not null;

    /// <summary>The signature as formatted now.</summary>
    public string Html { get; private set; } = string.Empty;

    /// <summary>The signature as text now (plain-text messages, and the text kept with it).</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>The signature as shown when the dialog opened, as the editor writes it.</summary>
    private string _referenceHtml = string.Empty;

    /// <summary>The user changed the signature in the editor.</summary>
    public bool IsChanged => !string.Equals(Html, _referenceHtml, StringComparison.Ordinal);

    string? IRichTextHost.HtmlBody => Html;

    public string EditorPlaceholder => _localizer["settings.accounts.signature.placeholder"];

    public string EditorLabel => _localizer["settings.accounts.signature"];

    public string PastedFileName => _localizer["compose.pastedFile"];

    public Func<Task>? FlushEditor { get; set; }

    /// <summary>Why the last image or file was not taken, or empty.</summary>
    [ObservableProperty]
    public partial string ErrorText { get; set; } = string.Empty;

    public event EventHandler<string>? ImagePicked;

    public event EventHandler<string>? ContentReplaced;

    // A signature never receives a template; the event exists for the editor's sake.
    event EventHandler<(string Text, string Html)>? IRichTextHost.TemplateInserted
    {
        add { }
        remove { }
    }

    /// <summary>Shows a signature (the saved one, when the dialog opens or after "Save").</summary>
    public void Load(string text, string html)
    {
        var formatted = ComposeRules.CleanSignatureHtml(html);
        Html = formatted.Length > 0 ? formatted : string.IsNullOrWhiteSpace(text) ? string.Empty : EditorContent.TextToHtml(text);
        Text = text;
        _referenceHtml = Html;
        _absorbEcho = true;
        ContentReplaced?.Invoke(this, Html);
    }

    public void OnEditorChanged(string html, string text, string? own = null, string? ownHtml = null)
    {
        Html = html;
        Text = text;
        if (_absorbEcho)
        {
            _absorbEcho = false;
            _referenceHtml = html;
            return;
        }

        ErrorText = string.Empty;
        _changed();
    }

    public void OnEditorUnavailable()
    {
        Editor = null;
        OnPropertyChanged(nameof(Editor));
        OnPropertyChanged(nameof(IsAvailable));
        _changed();
    }

    public void OnEditorImageRejected() => ErrorText = _localizer["editor.image.rejected"];

    public void OnEditorAttachmentTooLarge() => ErrorText = _localizer["settings.accounts.signature.noFiles"];

    /// <summary>A signature holds text and images only: another file dropped on it is not kept, and that is said.</summary>
    public void AddFiles(IReadOnlyList<PickedFile> picked) => ErrorText = _localizer["settings.accounts.signature.noFiles"];

    public Task<bool> OnEditorShortcutAsync(string name) => Task.FromResult(false);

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
}
