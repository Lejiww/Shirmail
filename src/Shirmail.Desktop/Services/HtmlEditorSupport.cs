// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Services;

/// <summary>
/// Whether this computer can run the system web view, which hosts the formatted (HTML) message editor
/// and shows received HTML messages, and where their pages and their private
/// web profile live. Decided once at startup; when the web view fails later, the editor falls back to
/// plain text and the reader to the built-in HTML renderer for that message.
/// </summary>
public sealed class HtmlEditorSupport
{
    public HtmlEditorSupport(bool isAvailable, string? editorPage, string? profileDirectory, string? readerPage = null)
    {
        IsAvailable = isAvailable && editorPage is not null && profileDirectory is not null;
        EditorPage = editorPage;
        ProfileDirectory = profileDirectory;
        ReaderPage = isAvailable && profileDirectory is not null ? readerPage : null;
    }

    public static HtmlEditorSupport Unavailable { get; } = new(false, null, null);

    public bool IsAvailable { get; }

    /// <summary>Full path of <c>editor/editor.html</c> next to the application.</summary>
    public string? EditorPage { get; }

    /// <summary>Full path of <c>reader/reader.html</c> next to the application; null: messages use the built-in renderer.</summary>
    public string? ReaderPage { get; }

    /// <summary>Private folder of the web view (cache, settings); never shared with a browser profile.</summary>
    public string? ProfileDirectory { get; }

    /// <summary>
    /// Chromium options of every web view of the application. They share one profile, which requires
    /// the same options for all. Window occlusion tracking is off: with it, a web view hidden while the
    /// next message loads (or under a dialog) sometimes stayed blank once shown again, because the
    /// engine still took it for covered and stopped painting it.
    /// </summary>
    public const string BrowserArguments = "--disable-features=CalculateNativeWinOcclusion";

    /// <summary>Puts a web view in the private profile, with the options shared by all.</summary>
    public static void Configure(NativeWebView.Controls.NativeWebView web, string profile)
    {
        ArgumentNullException.ThrowIfNull(web);
        web.InstanceConfiguration.EnvironmentOptions.UserDataFolder = profile;
        web.InstanceConfiguration.EnvironmentOptions.AdditionalBrowserArguments = BrowserArguments;
    }
}
