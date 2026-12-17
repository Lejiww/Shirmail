// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The sign-in code found in the message being read, and its Copy button. The code is copied only when the button is
/// pressed, as digits; the confirmation does not repeat it. Nothing is kept: the card goes with its message.
/// </summary>
public sealed partial class LoginCodeViewModel : ObservableObject
{
    private readonly Localizer _localizer;

    public LoginCodeViewModel(string code, Localizer localizer)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentNullException.ThrowIfNull(localizer);
        Code = code;
        _localizer = localizer;
    }

    /// <summary>Digits only, leading zeros kept.</summary>
    public string Code { get; }

    /// <summary>The code as shown: in two halves when long, easier to read back.</summary>
    public string DisplayCode => Code.Length >= 6 ? $"{Code[..(Code.Length / 2)]} {Code[(Code.Length / 2)..]}" : Code;

    /// <summary>For screen readers: what the card is, then the digits one by one.</summary>
    public string AccessibleName => _localizer.Format("reading.loginCode.name", ("code", string.Join(' ', Code.ToCharArray())));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasFailed { get; private set; }

    public bool HasStatus => StatusText.Length > 0;

    /// <summary>Copies the code, from a press of the button (click, touch or keyboard). Says so, or says it failed.</summary>
    public async Task CopyAsync(ITextClipboard? clipboard, CancellationToken cancellationToken = default)
    {
        if (clipboard is null)
        {
            Fail();
            return;
        }

        try
        {
            await clipboard.SetTextAsync(Code, sensitive: true, cancellationToken);
            HasFailed = false;
            StatusText = _localizer["reading.loginCode.copied"];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // The system refused (clipboard busy or unavailable): said as such, never as a success.
            Fail();
        }
    }

    private void Fail()
    {
        HasFailed = true;
        StatusText = _localizer["reading.loginCode.failed"];
    }
}
