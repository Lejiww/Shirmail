// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
using Android.OS;
using Shirmail.Desktop.Services;

namespace Shirmail.Android.Platform;

/// <summary>
/// The phone's clipboard. A sensitive text (a sign-in code) is marked as such, so that Android hides it from the
/// copy preview and from keyboard suggestions (Android 13 and later honour the mark; earlier versions ignore it).
/// </summary>
internal sealed class AndroidTextClipboard(Context context) : ITextClipboard
{
    // ClipDescription.EXTRA_IS_SENSITIVE, by its value: the constant exists only from Android 13 on.
    private const string IsSensitive = "android.content.extra.IS_SENSITIVE";

    public Task SetTextAsync(string text, bool sensitive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.GetSystemService(Context.ClipboardService) is not ClipboardManager clipboard)
        {
            throw new InvalidOperationException("The clipboard is not available.");
        }

        var clip = ClipData.NewPlainText(string.Empty, text)!;
        if (sensitive && OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            var extras = new PersistableBundle();
            extras.PutBoolean(IsSensitive, true);
            clip.Description!.Extras = extras;
        }

        clipboard.PrimaryClip = clip;
        return Task.CompletedTask;
    }
}
