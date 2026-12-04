// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// What the formatted (WYSIWYG) editor needs from the screen it is in: a message being written, or a
/// template being edited. The editor reports its content here and receives content to show.
/// </summary>
public interface IRichTextHost
{
    /// <summary>Web editor settings, or null when the text is edited as plain text.</summary>
    HtmlEditorSupport? Editor { get; }

    /// <summary>Formatted content the editor starts with.</summary>
    string? HtmlBody { get; }

    string EditorPlaceholder { get; }

    string EditorLabel { get; }

    /// <summary>File name given to a pasted file that has none.</summary>
    string PastedFileName { get; }

    /// <summary>Set by the editor: reads its latest content before saving.</summary>
    Func<Task>? FlushEditor { get; set; }

    IAsyncRelayCommand InsertImageCommand { get; }

    /// <summary>Content reported by the editor: formatted, as text, and the user's own words (text and formatted).</summary>
    void OnEditorChanged(string html, string text, string? own = null, string? ownHtml = null);

    void OnEditorUnavailable();

    void OnEditorImageRejected();

    void OnEditorAttachmentTooLarge();

    /// <summary>A file pasted or dropped into the editor that is not kept in the text.</summary>
    void AddFiles(IReadOnlyList<PickedFile> picked);

    /// <summary>A keyboard shortcut pressed in the editor (send, save, close, link); true when handled here.</summary>
    Task<bool> OnEditorShortcutAsync(string name);

    /// <summary>A picture chosen with "Insert an image", as a data URI.</summary>
    event EventHandler<string>? ImagePicked;

    /// <summary>The whole content changes outside the editor (another sender's signature, another template).</summary>
    event EventHandler<string>? ContentReplaced;

    /// <summary>Formatted content to put at the caret (a template).</summary>
    event EventHandler<(string Text, string Html)>? TemplateInserted;
}
