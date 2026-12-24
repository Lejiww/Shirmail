// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Accounts;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The parts of the settings of one account, as tabs of its dialog.</summary>
public enum AccountSettingsSection
{
    General,
    Writing,
    Connection,
    Smime,
}

/// <summary>A tab of the account settings dialog: its icon and its translated name.</summary>
public sealed class AccountSettingsTab(AccountSettingsSection section, IconKind icon, Localizer localizer)
    : LocalizedOption($"accountSettings.section.{section}", localizer)
{
    public AccountSettingsSection Section { get; } = section;

    public new IconKind Icon { get; } = icon;
}

/// <summary>
/// Settings of one account, in a dialog opened from its menu in the navigation: its name in
/// the navigation and as a sender, colour and notifications; signature and Sent copy; sign-in, servers
/// with a connection test, password; mailing lists and removal. Nothing is stored before "Save", and new
/// connection settings only after both servers accepted them.
/// </summary>
public sealed partial class AccountSettingsViewModel : ObservableObject, IDisposable, IOverlayPage
{
    // Escape asks before losing what was typed, then goes back where the dialog was opened from.
    void IOverlayPage.RequestClose() => CloseCommand.Execute(null);

    private readonly ManageAccounts _manage;
    private readonly EditAccountConnection? _connection;
    private readonly OAuthSignIn _oauth;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;
    private readonly Func<Task> _changed;
    private readonly AccountPictures? _pictures;
    private readonly IFileDialogs? _files;
    private CancellationTokenSource? _running;
    private AccountPictureChoices _choices = AccountPictureChoices.None;

    /// <summary>Image chosen and cropped in the dialog, kept on "Save".</summary>
    private byte[]? _pendingCustomImage;

    public AccountSettingsViewModel(
        Account account,
        ManageAccounts manage,
        EditAccountConnection? connection,
        OAuthSignIn oauth,
        IShellFeedback feedback,
        Localizer localizer,
        Func<Task> changed,
        bool canManageSubscriptions = false,
        AccountPictures? pictures = null,
        IFileDialogs? files = null,
        HtmlEditorSupport? editor = null,
        Application.Smime.ISmimeKeyStore? smime = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        Smime = smime is null ? null : new SmimeSettingsViewModel(account, smime, feedback, files, localizer);
        _manage = manage;
        _connection = connection;
        _oauth = oauth;
        _feedback = feedback;
        _localizer = localizer;
        CertificatePrompts = new CertificatePrompts(localizer);
        CertificatePrompts.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(HasCertificatePrompts));
            OnPropertyChanged(nameof(ConnectionChanged));
            OnPropertyChanged(nameof(HasChanges));
        };
        _changed = changed;
        CanManageSubscriptions = canManageSubscriptions;
        _pictures = pictures;
        _files = files;
        SignatureEditor = editor is { IsAvailable: true } ? new SignatureEditorViewModel(editor, localizer, files, OnSignatureEdited) : null;
        Account = account;
        Tabs =
        [
            new AccountSettingsTab(AccountSettingsSection.General, IconKind.User, localizer),
            new AccountSettingsTab(AccountSettingsSection.Writing, IconKind.Compose, localizer),
            new AccountSettingsTab(AccountSettingsSection.Connection, IconKind.Server, localizer),
            .. smime is null ? Array.Empty<AccountSettingsTab>() : [new AccountSettingsTab(AccountSettingsSection.Smime, IconKind.Key, localizer)],
        ];
        SecurityOptions = ServerSettingsForm.SecurityOptions(localizer);
        ColorChoices = [.. new int?[] { null }.Concat(Enumerable.Range(0, Account.ColorCount).Select(i => (int?)i))
            .Select(index => new ColorChoiceViewModel(index, DisplayFormat.AccountBrushKey(account with { ColorIndex = index }),
                index is { } i ? localizer.Format("settings.accounts.color.n", ("number", i + 1)) : localizer["settings.accounts.color.auto"]))];
        PictureOptions =
        [
            new PictureOptionViewModel(AccountPictureKind.AccountPhoto, localizer),
            new PictureOptionViewModel(AccountPictureKind.DomainIcon, localizer),
            new PictureOptionViewModel(AccountPictureKind.CustomImage, localizer),
            new PictureOptionViewModel(AccountPictureKind.Letter, localizer),
        ];
        Reset(account);
        SelectedTab = Tabs[0];
    }

    public Account Account { get; private set; }

    public string Address => Account.EmailAddress;

    public IReadOnlyList<AccountSettingsTab> Tabs { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneral), nameof(IsWriting), nameof(IsConnection), nameof(IsSmime))]
    public partial AccountSettingsTab? SelectedTab { get; set; }

    /// <summary>The S/MIME section (null when S/MIME is not available).</summary>
    public SmimeSettingsViewModel? Smime { get; }

    public bool IsSmime => SelectedTab?.Section == AccountSettingsSection.Smime;

    partial void OnSelectedTabChanged(AccountSettingsTab? value)
    {
        if (value?.Section == AccountSettingsSection.Smime && Smime is { } smime)
        {
            UiTasks.Observe(smime.LoadAsync(CancellationToken.None));
        }
    }

    public bool IsGeneral => SelectedTab?.Section == AccountSettingsSection.General;

    public bool IsWriting => SelectedTab?.Section == AccountSettingsSection.Writing;

    public bool IsConnection => SelectedTab?.Section == AccountSettingsSection.Connection;

    public void Show(AccountSettingsSection section) => SelectedTab = Tabs.FirstOrDefault(t => t.Section == section) ?? Tabs[0];

    // ---- General ----------------------------------------------------------------------------

    /// <summary>Name in the navigation (empty: the display name, else the address).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Initial), nameof(HasChanges))]
    public partial string MenuName { get; set; } = string.Empty;

    /// <summary>Name the recipients see next to the address.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Initial), nameof(HasChanges), nameof(MenuNamePlaceholder))]
    public partial string DisplayName { get; set; } = string.Empty;

    public int MaxMenuNameLength => Account.MaxMenuNameLength;

    public int MaxSignatureLength => Account.MaxSignatureLength;

    /// <summary>What the navigation shows when no name is chosen for it.</summary>
    public string MenuNamePlaceholder => string.IsNullOrWhiteSpace(DisplayName) ? Address : DisplayName.Trim();

    /// <summary>The account as the navigation will name it, as typed.</summary>
    public string Title => (Account with { MenuName = MenuName ?? string.Empty, DisplayName = DisplayName ?? string.Empty }).Label;

    public string Initial => DisplayFormat.Initial(Title, _localizer.Culture);

    /// <summary>Colour of the account as chosen in the dialog (not saved yet).</summary>
    public string BrushKey => DisplayFormat.AccountBrushKey(Account with { ColorIndex = ColorIndex });

    public IReadOnlyList<ColorChoiceViewModel> ColorChoices { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrushKey), nameof(HasChanges))]
    public partial int? ColorIndex { get; set; }

    partial void OnColorIndexChanged(int? value)
    {
        foreach (var choice in ColorChoices ?? [])
        {
            choice.IsSelected = choice.Index == value;
        }
    }

    [RelayCommand]
    private void ChooseColor(ColorChoiceViewModel? choice)
    {
        if (choice is not null)
        {
            ColorIndex = choice.Index;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    public partial bool NotifyNewMail { get; set; }

    /// <summary>Raised to show everything else about the notifications of this account, in the settings (handled by the shell).</summary>
    public event EventHandler? NotificationsRequested;

    /// <summary>What the notifications show, how long they stay, reminders and rules; with unsaved changes, asks first.</summary>
    [RelayCommand]
    private async Task OpenNotificationsAsync()
    {
        if (await CanLeaveAsync())
        {
            NotificationsRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---- Picture ------------------------------------------------------------------

    /// <summary>Largest file accepted before cropping.</summary>
    public const int MaxPickedBytes = 20 * 1024 * 1024;

    /// <summary>The four pictures the account can show, each with its preview.</summary>
    public IReadOnlyList<PictureOptionViewModel> PictureOptions { get; }

    public bool HasPictures => _pictures is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    public partial AccountPictureKind PictureKind { get; set; }

    partial void OnPictureKindChanged(AccountPictureKind value) => RefreshPreview();

    /// <summary>Gravatar may be asked for the photo (accounts without provider sign-in only).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(PhotoHint), nameof(HasPhotoHint))]
    public partial bool UseGravatar { get; set; }

    public bool CanUseGravatar => !Account.UsesOAuth && HasPictures;

    /// <summary>The picture of the header, as the navigation will show it once saved.</summary>
    [ObservableProperty]
    public partial Avalonia.Media.IImage? PreviewPicture { get; set; }

    [ObservableProperty]
    public partial bool PreviewIsLogo { get; set; }

    /// <summary>Why the account photo is missing, and how to get it.</summary>
    public string PhotoHint => _choices.AccountPhoto is not null ? string.Empty
        : Account.OAuthProvider is OAuthProvider.Microsoft ? _localizer["accountSettings.picture.photo.reconnect"]
        : Account.UsesOAuth ? _localizer["accountSettings.picture.photo.none"]
        : UseGravatar ? _localizer["accountSettings.picture.photo.gravatarNone"]
        : _localizer["accountSettings.picture.photo.useGravatar"];

    public bool HasPhotoHint => PhotoHint.Length > 0;

    /// <summary>The image being cropped (null: no cropping under way).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCropping))]
    public partial Avalonia.Media.Imaging.Bitmap? CropImage { get; set; }

    // The bitmap of a cropping that ended (applied, cancelled, replaced) is released at once: a photo is large.
    partial void OnCropImageChanged(Avalonia.Media.Imaging.Bitmap? oldValue, Avalonia.Media.Imaging.Bitmap? newValue) => oldValue?.Dispose();

    public bool IsCropping => CropImage is not null;

    [RelayCommand]
    private async Task ChoosePictureAsync(PictureOptionViewModel? option)
    {
        if (option is null)
        {
            return;
        }

        if (option.Kind == AccountPictureKind.CustomImage && option.Image is null)
        {
            await PickImageAsync();
            return;
        }

        PictureKind = option.Kind;
    }

    /// <summary>An image of this computer, to crop: the view shows the cropper on <see cref="CropImage"/>.</summary>
    [RelayCommand]
    private async Task PickImageAsync()
    {
        if (_files is null)
        {
            return;
        }

        var picked = (await _files.PickFilesAsync(_localizer["accountSettings.picture.pick"], CancellationToken.None)).FirstOrDefault();
        if (picked is null)
        {
            return;
        }

        await OpenCropperAsync(picked.Content);
    }

    /// <summary>
    /// Opens the cropper on an image file's content (decoded off the UI thread: a photo can weigh megabytes);
    /// says so when it cannot be read.
    /// </summary>
    public async Task OpenCropperAsync(byte[] content)
    {
        var bitmap = content is { Length: > 0 and <= MaxPickedBytes } ? await Task.Run(() => PictureImages.DecodeForCropping(content)) : null;
        if (bitmap is null)
        {
            StatusText = _localizer["accountSettings.picture.unreadable"];
            return;
        }

        StatusText = string.Empty;
        CropImage = bitmap;
    }

    /// <summary>The cropped square (PNG) becomes the custom image, kept on "Save".</summary>
    public void UseCroppedImage(byte[]? png)
    {
        CropImage = null;
        if (!AccountPictures.IsImage(png))
        {
            StatusText = _localizer["accountSettings.picture.unreadable"];
            return;
        }

        _pendingCustomImage = png;
        _choices = _choices with { CustomImage = png };
        PictureKind = AccountPictureKind.CustomImage;
        RefreshPreview();
        OnPropertyChanged(nameof(HasChanges));
    }

    [RelayCommand]
    private void CancelCrop() => CropImage = null;

    /// <summary>Reads the images found on this computer, then looks for missing or old ones.</summary>
    public async Task LoadPicturesAsync(CancellationToken cancellationToken)
    {
        if (_pictures is null)
        {
            return;
        }

        await ReadChoicesAsync(cancellationToken);
        if (await _pictures.RefreshAsync(Account, cancellationToken))
        {
            await ReadChoicesAsync(cancellationToken);
        }
    }

    private async Task ReadChoicesAsync(CancellationToken cancellationToken)
    {
        var found = await _pictures!.ChoicesAsync(Account, cancellationToken);
        _choices = _pendingCustomImage is null ? found : found with { CustomImage = _pendingCustomImage };
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        foreach (var option in PictureOptions ?? [])
        {
            option.Show(option.Kind switch
            {
                AccountPictureKind.AccountPhoto => _choices.AccountPhoto,
                AccountPictureKind.DomainIcon => _choices.DomainIcon,
                AccountPictureKind.CustomImage => _choices.CustomImage,
                _ => null,
            });
            option.IsSelected = option.Kind == PictureKind;
        }

        var shown = AccountPictures.Resolve(PictureKind, _choices);
        PreviewPicture = PictureOptions?.FirstOrDefault(o => o.Kind == shown.Shown)?.Image;
        PreviewIsLogo = PreviewPicture is not null && shown.Shown == AccountPictureKind.DomainIcon;
        OnPropertyChanged(nameof(PhotoHint));
        OnPropertyChanged(nameof(HasPhotoHint));
    }

    public bool CanManageSubscriptions { get; }

    /// <summary>Raised to show the mailing lists of this account (handled by the shell).</summary>
    public event EventHandler? SubscriptionsRequested;

    [RelayCommand]
    private void ManageSubscriptions() => SubscriptionsRequested?.Invoke(this, EventArgs.Empty);

    // ---- Writing ----------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    public partial string Signature { get; set; } = string.Empty;

    /// <summary>The signature written in the formatted editor (null: no web engine, it is typed as plain text).</summary>
    public SignatureEditorViewModel? SignatureEditor { get; }

    public bool IsSignatureFormatted => SignatureEditor is { IsAvailable: true };

    private void OnSignatureEdited()
    {
        if (SignatureEditor is { IsAvailable: true } editor)
        {
            Signature = editor.Text;
        }

        OnPropertyChanged(nameof(IsSignatureFormatted));
        OnPropertyChanged(nameof(HasChanges));
    }

    /// <summary>The formatted signature to save: the editor's, or the saved one while its text is left as it is.</summary>
    private string SignatureHtmlToSave =>
        SignatureEditor is { IsAvailable: true } editor ? (editor.IsChanged ? editor.Html : Account.SignatureHtml)
        : string.Equals(Normalize(Signature), Account.Signature, StringComparison.Ordinal) ? Account.SignatureHtml
        : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    public partial bool SignatureOnReplies { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    public partial bool SaveSentCopy { get; set; }

    // ---- Connection -------------------------------------------------------------------------

    public bool UsesOAuth => Account.UsesOAuth;

    public bool UsesPassword => !Account.UsesOAuth;

    /// <summary>Servers of a password account can be edited (and tested) here.</summary>
    public bool CanEditServers => UsesPassword && _connection is not null;

    public bool CanTest => _connection is not null;

    public string SignInText => Account.OAuthProvider is { } provider
        ? _localizer.Format("settings.accounts.signedInWith", ("provider", OAuthTexts.ProviderName(provider, _localizer)))
        : string.Empty;

    public string ServersText => _localizer.Format(
        "settings.accounts.servers",
        ("imap", $"{Account.Incoming.Host}:{Account.Incoming.Port}"),
        ("smtp", $"{Account.Outgoing.Host}:{Account.Outgoing.Port}"));

    public IReadOnlyList<OptionItem<TransportSecurity>> SecurityOptions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ConnectionChanged))]
    public partial string UserName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ConnectionChanged))]
    public partial string IncomingHost { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ConnectionChanged))]
    public partial decimal? IncomingPort { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ConnectionChanged))]
    public partial OptionItem<TransportSecurity> IncomingSecurity { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ConnectionChanged))]
    public partial string OutgoingHost { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ConnectionChanged))]
    public partial decimal? OutgoingPort { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ConnectionChanged))]
    public partial OptionItem<TransportSecurity> OutgoingSecurity { get; set; }

    /// <summary>A new password (empty: the stored one is kept).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ConnectionChanged))]
    public partial string NewPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsPasswordVisible { get; set; }

    /// <summary>The user name, a server or the password differ from what is saved: "Save" tests them first.</summary>
    public bool ConnectionChanged => CanEditServers && (
        !string.IsNullOrEmpty(NewPassword)
        || !string.Equals(UserName.Trim(), Account.UserName, StringComparison.Ordinal)
        || !string.Equals(IncomingHost.Trim(), Account.Incoming.Host, StringComparison.OrdinalIgnoreCase)
        || ServerSettingsForm.ToPort(IncomingPort) != Account.Incoming.Port
        || IncomingSecurity.Value != Account.Incoming.Security
        || !string.Equals(OutgoingHost.Trim(), Account.Outgoing.Host, StringComparison.OrdinalIgnoreCase)
        || ServerSettingsForm.ToPort(OutgoingPort) != Account.Outgoing.Port
        || OutgoingSecurity.Value != Account.Outgoing.Security
        || CertificatePrompts.AnyTrusted);

    /// <summary>What the servers were refused for: a server of one's own renews its certificate, and the user trusts the new one here.</summary>
    public CertificatePrompts CertificatePrompts { get; }

    public bool HasCertificatePrompts => CertificatePrompts.Count > 0;

    partial void OnIncomingHostChanged(string value) => CertificatePrompts.Forget(ServerRole.Incoming);

    partial void OnOutgoingHostChanged(string value) => CertificatePrompts.Forget(ServerRole.Outgoing);

    partial void OnIncomingSecurityChanged(OptionItem<TransportSecurity> oldValue, OptionItem<TransportSecurity> newValue) =>
        IncomingPort = ServerSettingsForm.SwapDefaultPort(ServerRole.Incoming, oldValue, newValue, IncomingPort);

    partial void OnOutgoingSecurityChanged(OptionItem<TransportSecurity> oldValue, OptionItem<TransportSecurity> newValue) =>
        OutgoingPort = ServerSettingsForm.SwapDefaultPort(ServerRole.Outgoing, oldValue, newValue, OutgoingPort);

    /// <summary>Last connection test: running, passed, failed (with the reason of each server).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestResult), nameof(TestFailed))]
    public partial ConnectionTestState TestState { get; set; }

    public bool IsTesting => TestState == ConnectionTestState.Testing;

    public bool HasTestResult => TestState != ConnectionTestState.Idle;

    public bool TestPassed => TestState == ConnectionTestState.Succeeded;

    public bool TestFailed => TestState == ConnectionTestState.Failed;

    partial void OnTestStateChanged(ConnectionTestState value)
    {
        OnPropertyChanged(nameof(IsTesting));
        OnPropertyChanged(nameof(TestPassed));
        OnPropertyChanged(nameof(IsBusy));
    }

    [ObservableProperty]
    public partial string TestText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string IncomingResultText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OutgoingResultText { get; set; } = string.Empty;

    public ObservableCollection<string> ValidationMessages { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsSigningIn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsSaving { get; set; }

    public bool IsBusy => IsTesting || IsSigningIn || IsSaving;

    [ObservableProperty]
    public partial string SignInStatus { get; set; } = string.Empty;

    // ---- Dialog ----------------------------------------------------------------------------

    /// <summary>Something differs from what is saved.</summary>
    public bool HasChanges =>
        !string.Equals((MenuName ?? string.Empty).Trim(), Account.MenuName, StringComparison.Ordinal)
        || !string.Equals((DisplayName ?? string.Empty).Trim(), Account.DisplayName, StringComparison.Ordinal)
        || ColorIndex != Account.ColorIndex
        || NotifyNewMail != Account.NotifyNewMail
        || !string.Equals(Normalize(Signature), Account.Signature, StringComparison.Ordinal)
        || SignatureEditor is { IsAvailable: true, IsChanged: true }
        || SignatureOnReplies != Account.SignatureOnReplies
        || SaveSentCopy != Account.SaveSentCopy
        || PictureKind != Account.Picture
        || UseGravatar != Account.UseGravatar
        || _pendingCustomImage is not null
        || ConnectionChanged;

    /// <summary>Why the last "Save" did not go through, or what it did.</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public event EventHandler? CloseRequested;

    /// <summary>Closes the dialog; with unsaved changes, asks first.</summary>
    [RelayCommand]
    private async Task CloseAsync()
    {
        if (await CanLeaveAsync())
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Stops what runs, then says whether the dialog can go: nothing is unsaved, or the user gives it up.</summary>
    private async Task<bool> CanLeaveAsync()
    {
        if (IsBusy)
        {
            CancelRunning();
        }

        return !HasChanges || await _feedback.ConfirmAsync(
            _localizer["accountSettings.discard.title"],
            _localizer["accountSettings.discard.message"],
            _localizer["accountSettings.discard.confirm"],
            destructive: true);
    }

    /// <summary>Tests the servers as they are typed (the stored password unless a new one is given).</summary>
    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (_connection is null || IsBusy)
        {
            return;
        }

        using var running = Start();
        BeginTest();
        try
        {
            var check = await _connection.TestAsync(Account.Id, running.Token, CanEditServers ? BuildSettings() : null, NullIfEmpty(NewPassword));
            ShowCheck(check);
        }
        catch (OperationCanceledException)
        {
            TestState = ConnectionTestState.Idle;
            TestText = _localizer["account.test.cancelled"];
        }
        finally
        {
            Stop(running);
        }
    }

    /// <summary>
    /// Saves everything; changed connection settings are tested first and nothing is saved when the
    /// test fails (the Connection tab then shows why).
    /// </summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        using var running = Start();
        IsSaving = true;
        StatusText = string.Empty;
        try
        {
            var change = new AccountSettingsChange(
                DisplayName ?? string.Empty,
                SaveSentCopy,
                Signature ?? string.Empty,
                SignatureOnReplies,
                ColorIndex,
                NotifyNewMail,
                MenuName ?? string.Empty,
                PictureKind,
                UseGravatar)
            {
                Connection = ConnectionChanged && _connection is not null
                    ? new AccountConnectionChange(
                        string.IsNullOrWhiteSpace(UserName) ? Account.EmailAddress : UserName,
                        IncomingServer,
                        OutgoingServer,
                        NullIfEmpty(NewPassword))
                    : null,
                CustomImage = _pendingCustomImage,
                SignatureHtml = SignatureHtmlToSave,
            };
            if (change.Connection is not null)
            {
                BeginTest();
            }

            var result = await _manage.SaveSettingsAsync(Account.Id, change, running.Token);
            if (result.Connection is { } check)
            {
                ShowCheck(check);
            }

            if (result.Status == AccountSettingsStatus.ConnectionFailed)
            {
                Show(AccountSettingsSection.Connection);
            }

            if (result is { Status: AccountSettingsStatus.Invalid, Problem: AccountSettingsProblem.SignatureTooLong })
            {
                Show(AccountSettingsSection.Writing);
                StatusText = _localizer["accountSettings.signatureTooLarge"];
                return;
            }

            if (!result.Saved || result.Account is not { } updated)
            {
                StatusText = _localizer["accountSettings.notSaved"];
                return;
            }

            var gravatarTurnedOn = updated.UseGravatar && !Account.UseGravatar;
            Reset(updated);
            await _changed();
            if (gravatarTurnedOn && _pictures is { } pictures)
            {
                UiTasks.Observe(LookUpGravatarAsync(pictures, updated));
            }

            _feedback.Notify(_localizer.Format("accountSettings.saved", ("account", updated.Label)));
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            TestState = ConnectionTestState.Idle;
            StatusText = _localizer["accountSettings.notSaved"];
        }
        finally
        {
            IsSaving = false;
            Stop(running);
        }
    }

    private async Task LookUpGravatarAsync(AccountPictures pictures, Account account)
    {
        if (await pictures.RefreshAsync(account, CancellationToken.None, force: true))
        {
            await _changed();
        }
    }

    /// <summary>Stops the test, the sign-in or the save under way.</summary>
    [RelayCommand]
    private void CancelRunning() => _running?.Cancel();

    /// <summary>Signs in again with the provider (an account without password).</summary>
    [RelayCommand]
    private async Task ReconnectAsync()
    {
        if (Account.OAuthProvider is not { } provider || IsBusy)
        {
            return;
        }

        using var running = Start();
        IsSigningIn = true;
        SignInStatus = OAuthTexts.Waiting(provider, _localizer);
        try
        {
            var result = await _oauth.ReconnectAsync(Account.Id, OAuthTexts.BrowserPage(_localizer), running.Token);
            SignInStatus = OAuthTexts.Describe(result, provider, _localizer);
            await _changed();
        }
        catch (OperationCanceledException)
        {
            SignInStatus = _localizer["oauth.cancelled"];
        }
        finally
        {
            IsSigningIn = false;
            Stop(running);
        }
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        // With S/MIME keys, the warning says that the encrypted mail of the account becomes unreadable on this device.
        var hasKeys = Smime is { } smime && (await smime.CountIdentitiesAsync()) > 0;
        if (!await _feedback.ConfirmAsync(
                _localizer.Format("settings.accounts.remove.title", ("address", Account.EmailAddress)),
                _localizer["settings.accounts.remove.message"] + (hasKeys ? "\n\n" + _localizer["smime.settings.removeAccount"] : string.Empty),
                _localizer["settings.accounts.remove.confirm"],
                destructive: true))
        {
            return;
        }

        if (await _manage.RemoveAsync(Account.Id, CancellationToken.None))
        {
            if (_pictures is not null)
            {
                await _pictures.ForgetAsync(Account.Id, CancellationToken.None);
            }

            CloseRequested?.Invoke(this, EventArgs.Empty);
            await _changed();
            _feedback.Notify(_localizer.Format("settings.accounts.removed", ("address", Account.EmailAddress)));
        }
    }

    public void Dispose()
    {
        _running?.Cancel();
        foreach (var option in SecurityOptions)
        {
            option.Dispose();
        }

        foreach (var tab in Tabs)
        {
            tab.Dispose();
        }

        PreviewPicture = null; // the image of one of the choices, released just below
        foreach (var option in PictureOptions)
        {
            option.ReleaseImage();
            option.Dispose();
        }

        CropImage = null;
    }

    internal ManualAccountSettings BuildSettings() => new(
        DisplayName ?? string.Empty,
        Account.EmailAddress,
        string.IsNullOrWhiteSpace(UserName) ? Account.EmailAddress : UserName.Trim(),
        IncomingServer,
        OutgoingServer);

    private ServerEndpoint IncomingServer => CertificatePrompts.Trusted(
        ServerRole.Incoming, new ServerEndpoint(IncomingHost, ServerSettingsForm.ToPort(IncomingPort), IncomingSecurity.Value));

    private ServerEndpoint OutgoingServer => CertificatePrompts.Trusted(
        ServerRole.Outgoing, new ServerEndpoint(OutgoingHost, ServerSettingsForm.ToPort(OutgoingPort), OutgoingSecurity.Value));

    /// <summary>Fields back to the saved account.</summary>
    private void Reset(Account account)
    {
        Account = account;
        MenuName = account.MenuName;
        DisplayName = account.DisplayName;
        ColorIndex = account.ColorIndex;
        OnColorIndexChanged(ColorIndex);
        NotifyNewMail = account.NotifyNewMail;
        Signature = account.Signature;
        SignatureEditor?.Load(account.Signature, account.SignatureHtml);
        SignatureOnReplies = account.SignatureOnReplies;
        SaveSentCopy = account.SaveSentCopy;
        UserName = account.UserName;
        IncomingSecurity = SecurityOptions.FirstOrDefault(o => o.Value == account.Incoming.Security) ?? SecurityOptions[0];
        IncomingHost = account.Incoming.Host;
        IncomingPort = account.Incoming.Port;
        OutgoingSecurity = SecurityOptions.FirstOrDefault(o => o.Value == account.Outgoing.Security) ?? SecurityOptions[0];
        OutgoingHost = account.Outgoing.Host;
        OutgoingPort = account.Outgoing.Port;
        NewPassword = string.Empty;
        CertificatePrompts.Forget(ServerRole.Incoming);
        CertificatePrompts.Forget(ServerRole.Outgoing);
        PictureKind = account.Picture;
        UseGravatar = account.UseGravatar;
        _pendingCustomImage = null;
        OnPropertyChanged(nameof(ServersText));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(ConnectionChanged));
    }

    private void BeginTest()
    {
        ValidationMessages.Clear();
        IncomingResultText = string.Empty;
        OutgoingResultText = string.Empty;
        TestText = _localizer["account.test.running"];
        TestState = ConnectionTestState.Testing;
    }

    private void ShowCheck(ConnectionCheck check)
    {
        foreach (var message in ServerSettingsForm.ValidationTexts(check.Report, _localizer))
        {
            ValidationMessages.Add(message);
        }

        (IncomingResultText, OutgoingResultText) = ServerSettingsForm.ResultTexts(check.Report, _localizer);
        // Never asked for the servers of a provider: an unknown certificate there is not one of the user's own.
        CertificatePrompts.Show(CanEditServers ? check.Report : null);

        TestState = check.Status switch
        {
            ConnectionCheckStatus.Succeeded => ConnectionTestState.Succeeded,
            _ => ConnectionTestState.Failed,
        };
        TestText = check.Status switch
        {
            ConnectionCheckStatus.Succeeded => _localizer["account.test.success"],
            ConnectionCheckStatus.Invalid or ConnectionCheckStatus.Failed => _localizer["account.test.failed"],
            _ => _localizer[$"accountSettings.check.{check.Status}"],
        };
    }

    private CancellationTokenSource Start()
    {
        var running = new CancellationTokenSource();
        _running = running;
        return running;
    }

    private void Stop(CancellationTokenSource running)
    {
        if (ReferenceEquals(_running, running))
        {
            _running = null;
        }
    }

    private static string Normalize(string? signature) => (signature ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

}

/// <summary>One of the four pictures an account can show, with its preview.</summary>
public sealed partial class PictureOptionViewModel(AccountPictureKind kind, Localizer localizer)
    : LocalizedOption($"accountSettings.picture.{kind}", localizer)
{
    public AccountPictureKind Kind { get; } = kind;

    public bool IsLetter => Kind == AccountPictureKind.Letter;

    public bool IsLogo => Kind == AccountPictureKind.DomainIcon;

    /// <summary>The image found for this choice (null: none yet; always null for the letter).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMissing))]
    public partial Avalonia.Media.IImage? Image { get; set; }

    /// <summary>No image yet: the letter stands in (choosing the custom image opens the file picker).</summary>
    public bool IsMissing => Image is null && !IsLetter;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    private byte[]? _shown;

    /// <summary>Shows <paramref name="image"/>; the same image again is not decoded again, the one replaced is released.</summary>
    internal void Show(byte[]? image)
    {
        if (ReferenceEquals(image, _shown) || (image is not null && _shown is not null && image.AsSpan().SequenceEqual(_shown)))
        {
            return;
        }

        var previous = Image;
        _shown = image;
        Image = PictureImages.Decode(image);
        (previous as IDisposable)?.Dispose();
    }

    /// <summary>Releases the image shown (the dialog is closing).</summary>
    internal void ReleaseImage()
    {
        var previous = Image;
        _shown = null;
        Image = null;
        (previous as IDisposable)?.Dispose();
    }
}
