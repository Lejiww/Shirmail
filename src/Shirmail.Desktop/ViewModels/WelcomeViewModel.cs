// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>How the first account is to be added, chosen on the welcome screen.</summary>
public enum FirstAccountChoice
{
    /// <summary>Gmail or Google Workspace: the Google sign-in in the browser.</summary>
    Google,

    /// <summary>Outlook.com, Hotmail or Microsoft 365: the Microsoft sign-in in the browser.</summary>
    Microsoft,

    /// <summary>Any other address: Shirmail finds its settings from the address.</summary>
    OtherAddress,
}

/// <summary>
/// The welcome screen, shown at start while no account exists: what Shirmail is, in a few words, and the way to
/// add the first account (provider first, then the usual sign-in or address form). The language can be chosen here.
/// The same screen adds any later account ("Add account"), with its own title and "Cancel".
/// </summary>
public sealed partial class WelcomeViewModel : ObservableObject, IOverlayPage
{
    private readonly Localizer _localizer;
    private readonly Action<string> _setLanguage;
    private readonly bool _loading;

    public WelcomeViewModel(Localizer localizer, Action<string> setLanguage, bool isFirstAccount = true)
    {
        IsFirstAccount = isFirstAccount;
        ArgumentNullException.ThrowIfNull(localizer);
        _localizer = localizer;
        _setLanguage = setLanguage;
        Languages = localizer.AvailableLanguages;
        _loading = true;
        SelectedLanguage = Languages.FirstOrDefault(l => l.Code.Equals(localizer.CurrentLanguage, StringComparison.OrdinalIgnoreCase));
        _loading = false;
    }

    // Escape: "Later".
    void IOverlayPage.RequestClose() => Later();

    public IReadOnlyList<LanguageInfo> Languages { get; }

    /// <summary>No account yet (welcome, language, "Later"); else another account is added ("Cancel").</summary>
    public bool IsFirstAccount { get; }

    public bool IsAnotherAccount => !IsFirstAccount;

    /// <summary>The language is offered on the first start, when more than one language file was found.</summary>
    public bool HasSeveralLanguages => IsFirstAccount && Languages.Count > 1;

    [ObservableProperty]
    public partial LanguageInfo? SelectedLanguage { get; set; }

    partial void OnSelectedLanguageChanged(LanguageInfo? value)
    {
        if (!_loading && value is not null && !value.Code.Equals(_localizer.CurrentLanguage, StringComparison.OrdinalIgnoreCase))
        {
            _setLanguage(value.Code);
        }
    }

    /// <summary>A way to add the first account was chosen.</summary>
    public event EventHandler<FirstAccountChoice>? Chosen;

    /// <summary>The user goes on without an account for now.</summary>
    public event EventHandler? CloseRequested;

    [RelayCommand]
    private void Choose(FirstAccountChoice choice) => Chosen?.Invoke(this, choice);

    [RelayCommand]
    private void Later() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The provider to sign in with for a choice, or null for an address typed in full.</summary>
    public static OAuthProvider? ProviderOf(FirstAccountChoice choice) => choice switch
    {
        FirstAccountChoice.Google => OAuthProvider.Google,
        FirstAccountChoice.Microsoft => OAuthProvider.Microsoft,
        _ => null,
    };
}
