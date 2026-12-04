// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.ViewModels;

/// <summary>A notification of the main window (bottom left): a title, a sentence, and whether all went well.</summary>
public sealed record ToastViewModel(string Title, string Message, bool IsSuccess)
{
    /// <summary>What it is about (an account), on its own line.</summary>
    public string? Caption { get; init; }

    public bool HasCaption => !string.IsNullOrEmpty(Caption);

    /// <summary>What pressing the notification does (a reminder opens its event), or null.</summary>
    public Action? Open { get; init; }

    public bool CanOpen => Open is not null;

    /// <summary>The check mark of a task done (a reminder shows its bell instead).</summary>
    public bool ShowsSuccess => IsSuccess && Open is null;

    /// <summary>The words of the action shown under the message ("Open").</summary>
    public string OpenLabel { get; init; } = string.Empty;

    /// <summary>Stays until closed or pressed (a reminder must not go by unseen).</summary>
    public bool Stays { get; init; }
}
