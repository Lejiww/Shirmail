// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The application settings, in sections (general, appearance, notifications, reading and privacy, writing,
/// organising mail, downloads, accounts, about) with a search over their names. Every change applies at once and
/// is saved; the pages these settings lead to (templates, rules, senders, clean-up, accounts) open from here.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable, IOverlayPage
{
    void IOverlayPage.RequestClose() => Close();

    private readonly Localizer _localizer;
    private readonly AppearanceService _appearance;
    private readonly IPreferencesStore _store;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly PreferencesSession _session;
    private bool _loading;

    public SettingsViewModel(
        PreferencesSession session,
        Localizer localizer,
        AppearanceService appearance,
        IPreferencesStore store,
        ILogger<SettingsViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _localizer = localizer;
        _appearance = appearance;
        _store = store;
        _logger = logger;
        _known = session.Current;
        _knownVariant = Avalonia.Application.Current?.ActualThemeVariant;

        ThemeOptions = [.. Enum.GetValues<AppTheme>().Select(t => new OptionItem<AppTheme>(t, $"settings.theme.{t}", localizer)
        {
            Icon = t switch { AppTheme.Light => IconKind.ThemeLight, AppTheme.Dark => IconKind.ThemeDark, _ => IconKind.ThemeSystem },
        })];
        DensityOptions = [.. Enum.GetValues<UiDensity>().Select(d => new OptionItem<UiDensity>(d, $"settings.density.{d}", localizer))];
        LayoutOptions = [.. Enum.GetValues<MailLayout>().Select(l => new OptionItem<MailLayout>(l, $"settings.layout.{l}", localizer)
        {
            Sketch = l,
            DescriptionKey = $"settings.layout.{l}.text",
        })];
        PreviewOptions = [.. Enum.GetValues<PreviewLines>().Select(l => new OptionItem<PreviewLines>(l, $"settings.preview.{l}", localizer))];
        NotificationDetailOptions = [.. Enum.GetValues<NotificationDetail>().Select(d => new NotificationDetailOption(d, localizer))];
        ReminderDetailOptions = [.. Enum.GetValues<ReminderDetail>().Select(d => new ReminderDetailOption(d, localizer))];
        NotificationStyleOptions = [.. Enum.GetValues<NotificationStyle>().Select(v => new OptionItem<NotificationStyle>(v, $"settings.notifications.style.{v}", localizer)
        {
            Icon = v == NotificationStyle.Shirmail ? IconKind.Bell : IconKind.ThemeSystem,
        })];
        NewMailDurationOptions = Durations(localizer);
        MailCheckOptions = [.. UserPreferences.MailCheckIntervals.Select(m => new OptionItem<int>(m, "settings.mailCheck.title", localizer, l => l.Plural("settings.mailCheck.every", m)))];
        ReminderDurationOptions = Durations(localizer);
        RuleDurationOptions = Durations(localizer);
        Languages = LanguageChoices();
        DownloadScopeOptions = [.. Enum.GetValues<DownloadAheadScope>().Select(v => new OptionItem<DownloadAheadScope>(v, $"settings.download.scope.{v}", localizer))];
        DownloadCountOptions = Counts([25, 50, 100, 250, 500], Preferences.DownloadAheadCount, "settings.download.count.option");
        DownloadSizeOptions = [.. WithCurrent([256, 1024, 5 * 1024, 25 * 1024], Preferences.DownloadAheadMaxSizeKb).Select(kb => new OptionItem<int>(kb, "settings.download.size", localizer, l => SizeLabel(l, kb)))];
        DownloadParallelismOptions = Counts([1, 2, 3], Preferences.DownloadAheadParallelism, "settings.download.parallel.option");
        SyncWindowOptions = Counts([200, 500, 1000, 2000, 5000], Preferences.SyncWindow, "settings.download.syncWindow.option");
        UndoSendOptions = [.. WithCurrent([0, 5, 10, 20, 30], Preferences.UndoSendSeconds)
            .Select(n => new OptionItem<int>(n, "settings.sending.undo.option", localizer, l => n == 0 ? l["settings.sending.undo.off"] : l.Plural("settings.sending.undo.option", n)))];

        _loading = true;
        SelectedTheme = ThemeOptions.First(o => o.Value == Preferences.Theme);
        SelectedDensity = DensityOptions.First(o => o.Value == Preferences.Density);
        SelectedLayout = LayoutOptions.First(o => o.Value == Preferences.Layout);
        SelectedPreview = PreviewOptions.First(o => o.Value == Preferences.Preview);
        SenderPictures = Preferences.SenderPictures;
        SelectedLanguage = Languages.FirstOrDefault(l => l.Code.Equals(localizer.CurrentLanguage, StringComparison.OrdinalIgnoreCase));
        TextScalePercent = Math.Round(Preferences.TextScale * 100);
        ShowAccent();
        Palette = new PaletteSettingsViewModel(_appearance, () => Preferences, Update, localizer,
            Avalonia.Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        NotificationsShowContent = Preferences.NotificationsShowContent;
        ShowNotificationChoices();
        SelectedNotificationStyle = NotificationStyleOptions.First(o => o.Value == Preferences.NotificationStyle);
        SelectedMailCheck = MailCheckOptions.FirstOrDefault(o => o.Value == Preferences.MailCheckMinutes) ?? MailCheckOptions.First(o => o.Value == UserPreferences.DefaultMailCheckMinutes);
        InstantMailOnMobileData = Preferences.InstantMailOnMobileData;
        CloseToTray = Preferences.CloseToTray;
        UpdateCheckEnabled = Preferences.UpdateCheckEnabled;
        UpdateAutoDownload = Preferences.UpdateAutoDownload;
        LoadRemoteImages = Preferences.LoadRemoteImages;
        ShowImageSenders();
        BlockTrackingPixels = Preferences.BlockTrackingPixels;
        WarnTrackingPixels = Preferences.WarnTrackingPixels;
        OfferLoginCodes = Preferences.OfferLoginCodes;
        GroupConversations = Preferences.GroupConversations;
        DownloadAhead = Preferences.DownloadAhead;
        SelectedDownloadScope = DownloadScopeOptions.First(o => o.Value == Preferences.DownloadAheadScope);
        SelectedDownloadCount = DownloadCountOptions.First(o => o.Value == Preferences.DownloadAheadCount);
        SelectedDownloadSize = DownloadSizeOptions.First(o => o.Value == Preferences.DownloadAheadMaxSizeKb);
        SelectedDownloadParallelism = DownloadParallelismOptions.First(o => o.Value == Preferences.DownloadAheadParallelism);
        SelectedSyncWindow = SyncWindowOptions.First(o => o.Value == Preferences.SyncWindow);
        SelectedUndoSend = UndoSendOptions.First(o => o.Value == Preferences.UndoSendSeconds);
        LoadAssistants();
        _loading = false;
        Sections =
        [
            new(SettingsSection.General, IconKind.Settings, localizer, "settings.language", "settings.closeToTray.title", "settings.closeToTray",
                "settings.startWithSystem.title", "settings.updates.title", "settings.updates.check.title", "settings.updates.download.title",
                "settings.backup.title", "settings.backup.heading", "settings.backup.save", "settings.backup.restore"),
            new(SettingsSection.Appearance, IconKind.ThemeSystem, localizer, "settings.theme", "settings.textSize", "settings.density", "settings.layout.title", "settings.preview.title", "settings.pictures.title", "settings.accent",
                "settings.theme.Light", "settings.theme.Dark", "settings.theme.System"),
            new(SettingsSection.Notifications, IconKind.Bell, localizer, "settings.notifications.enabled.title", "settings.notifications.content.title",
                "settings.notifications.detail.Account", "settings.notifications.detail.Sender", "settings.notifications.detail.SenderAndSubject", "settings.notifications.detail.Everything",
                "settings.notifications.style", "settings.notifications.duration", "settings.reminders.title", "settings.reminders.enabled.title",
                "settings.ruleNotices.title", "settings.notifications.try", "settings.notifications.scope", "settings.notifications.scope.share.title", "settings.notifications.system.title", HasWindows ? "settings.mailCheck.title" : "settings.instantMail.title"),
            new(SettingsSection.Reading, IconKind.Shield, localizer, "settings.conversations.title", "settings.privacy.remoteImages.title",
                "settings.privacy.blockTrackers.title", "settings.privacy.warnTrackers.title"),
            new(SettingsSection.Writing, IconKind.Compose, localizer, "settings.sending.undo", "settings.signature.title", "settings.templates.title"),
            new(SettingsSection.Organize, IconKind.Filter, localizer, "settings.rules.title", "settings.senders.title", "settings.cleanup.title"),
            new(SettingsSection.Downloads, IconKind.Download, localizer, "settings.download.ahead.title", "settings.download.scope",
                "settings.download.count", "settings.download.size", "settings.download.parallel", "settings.download.syncWindow", "settings.storage.title", "settings.storage.free"),
            new(SettingsSection.Accounts, IconKind.Account, localizer, "settings.accounts.add", "settings.accounts.order"),
            new(SettingsSection.About, IconKind.Info, localizer, "settings.about.licences", "settings.about.license"),
        ];
        // Assistants reach Shirmail through a local pipe on a computer; a phone has none.
        if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS())
        {
            Sections = [.. Sections.Take(Sections.Count - 1),
                new(SettingsSection.Assistants, IconKind.Assistant, localizer, "settings.assistants.enabled.title", "settings.assistants.access",
                    "settings.assistants.confirm.title", "settings.assistants.connect.title", "settings.assistants.activity.title"),
                Sections[^1]];
        }
        SelectedSection = Sections[0];
        _localizer.PropertyChanged += OnLocalizerChanged;
    }

    // ---- Sections and search ----------------------------------------------------------------

    public IReadOnlyList<SettingsSectionViewModel> Sections { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneral), nameof(IsAppearance), nameof(IsNotifications), nameof(IsPermissions), nameof(IsReading), nameof(IsWriting),
        nameof(IsOrganize), nameof(IsDownloads), nameof(IsAccounts), nameof(IsAssistants), nameof(IsAbout), nameof(IsShortcuts))]
    public partial SettingsSectionViewModel? SelectedSection { get; set; }

    // The list never stays without a section: a click on the selected one keeps it.
    partial void OnSelectedSectionChanged(SettingsSectionViewModel? oldValue, SettingsSectionViewModel? newValue)
    {
        if (newValue is null && oldValue is not null && Sections.Any(s => s.IsMatch))
        {
            SelectedSection = oldValue.IsMatch ? oldValue : Sections.First(s => s.IsMatch);
        }
    }

    /// <summary>Shows one section (opened from elsewhere, or a link inside the settings).</summary>
    public void Show(SettingsSection section)
    {
        SearchText = string.Empty;
        // A section this device does not offer (keyboard shortcuts without a shortcut map) opens the first one.
        SelectedSection = Sections.FirstOrDefault(s => s.Section == section) ?? Sections[0];
        OpensOnSection = true;
        SectionRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A section was asked for by name: where the sections are a list of their own, its page is shown.</summary>
    public bool OpensOnSection { get; private set; }

    /// <summary>Raised by <see cref="Show"/> and <see cref="Rewind"/>: <see cref="OpensOnSection"/> tells which.</summary>
    public event EventHandler? SectionRequested;

    private bool Is(SettingsSection section) => SelectedSection?.Section == section;

    public bool IsGeneral => Is(SettingsSection.General);

    public bool IsAppearance => Is(SettingsSection.Appearance);

    public bool IsNotifications => Is(SettingsSection.Notifications);

    public bool IsReading => Is(SettingsSection.Reading);

    public bool IsWriting => Is(SettingsSection.Writing);

    public bool IsOrganize => Is(SettingsSection.Organize);

    public bool IsDownloads => Is(SettingsSection.Downloads);

    public bool IsAccounts => Is(SettingsSection.Accounts);

    public bool IsAbout => Is(SettingsSection.About);

    public bool IsAssistants => Is(SettingsSection.Assistants);

    public bool IsShortcuts => Is(SettingsSection.Shortcuts);

    /// <summary>Settings → Keyboard shortcuts, on a computer (a phone has its own keys only on an external keyboard, with those by default).</summary>
    public ShortcutSettingsViewModel? Shortcuts { get; private set; }

    /// <summary>Gives the settings their "Keyboard shortcuts" section, on the shortcuts in force.</summary>
    public void UseShortcuts(Shortcuts.ShortcutService shortcuts)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);
        if (Shortcuts is not null)
        {
            return;
        }

        Shortcuts = new ShortcutSettingsViewModel(shortcuts, _localizer, Update);
        var at = Sections.Select((s, i) => (s, i)).First(x => x.s.Section == SettingsSection.Organize).i;
        Sections = [.. Sections.Take(at),
            new(SettingsSection.Shortcuts, IconKind.Keyboard, _localizer, "shortcuts.characterShortcuts", "shortcuts.resetAll", "shortcuts.search"),
            .. Sections.Skip(at)];
        OnPropertyChanged(nameof(Sections));
        OnPropertyChanged(nameof(Shortcuts));
    }

    /// <summary>Words searched in the names of the sections and of their settings.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>The search finds nothing.</summary>
    [ObservableProperty]
    public partial bool HasNoMatch { get; set; }

    partial void OnSearchTextChanged(string value)
    {
        foreach (var section in Sections)
        {
            section.IsMatch = section.Matches(value);
        }

        HasNoMatch = Sections.All(s => !s.IsMatch);
        if (SelectedSection is not { IsMatch: true } && Sections.FirstOrDefault(s => s.IsMatch) is { } first)
        {
            SelectedSection = first;
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void ShowSection(SettingsSection section) => Show(section);

    // ---- Pages the settings lead to ----------------------------------------------------------

    /// <summary>A page of the application is asked for; the shell opens it.</summary>
    public event EventHandler<SettingsLink>? LinkRequested;

    /// <summary>The pages the shell can open (the rows of the others are hidden).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTemplates), nameof(HasRules), nameof(HasSenders), nameof(HasCleanup), nameof(HasOrganize))]
    public partial IReadOnlySet<SettingsLink> Links { get; set; } = new HashSet<SettingsLink>();

    public bool HasTemplates => Links.Contains(SettingsLink.Templates);

    public bool HasRules => Links.Contains(SettingsLink.Rules);

    public bool HasSenders => Links.Contains(SettingsLink.Senders);

    public bool HasCleanup => Links.Contains(SettingsLink.Cleanup);

    public bool HasOrganize => HasRules || HasSenders || HasCleanup;

    [RelayCommand]
    private void Open(SettingsLink link) => LinkRequested?.Invoke(this, link);

    // ---- Text size ---------------------------------------------------------------------------

    /// <summary>One step of the text size buttons, in percent.</summary>
    public const double TextScaleStep = 10;

    [RelayCommand]
    private void SmallerText() => TextScalePercent = Math.Max(MinTextScalePercent, TextScalePercent - TextScaleStep);

    [RelayCommand]
    private void LargerText() => TextScalePercent = Math.Min(MaxTextScalePercent, TextScalePercent + TextScaleStep);

    [RelayCommand]
    private void ResetTextSize() => TextScalePercent = 100;

    public bool IsDefaultTextSize => Math.Abs(TextScalePercent - 100) < 0.5;

    // ---- About -------------------------------------------------------------------------------

    /// <summary>Opens files with the system (the licences of the components); none: the button is hidden.</summary>
    public IFileDialogs? Files { get; set; }

    /// <summary>The licences of every component shipped, written next to the executable by the packages.</summary>
    public static string ThirdPartyNoticesPath => Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");

    public bool HasThirdPartyNotices => Files is not null && File.Exists(ThirdPartyNoticesPath);

    [RelayCommand]
    private async Task OpenThirdPartyNoticesAsync()
    {
        if (Files is { } files && File.Exists(ThirdPartyNoticesPath))
        {
            await files.LaunchFileAsync(ThirdPartyNoticesPath, CancellationToken.None);
        }
    }

    // ---- Room taken on this device -----------------------------------------------------------

    /// <summary>The messages kept on this device, per account (null: not shown).</summary>
    public DeviceStorage? Storage { get; init; }

    public bool HasStorage => Storage is not null;

    /// <summary>One line per account: its address, what it keeps here, and the button that frees it.</summary>
    public System.Collections.ObjectModel.ObservableCollection<AccountStorageItem> StorageItems { get; } = [];

    /// <summary>What the last "Free up" did, in a sentence (empty: nothing yet).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStorageStatus))]
    public partial string StorageStatus { get; set; } = string.Empty;

    public bool HasStorageStatus => StorageStatus.Length > 0;

    /// <summary>Measures what each account keeps on this device.</summary>
    public async Task LoadStorageAsync()
    {
        if (Storage is not { } storage)
        {
            return;
        }

        var accounts = await storage.ListAsync(CancellationToken.None);
        StorageItems.Clear();
        foreach (var account in accounts)
        {
            StorageItems.Add(new AccountStorageItem(
                account.AccountId,
                account.EmailAddress,
                account.Messages == 0 ? _localizer["settings.storage.none"] : _localizer.Plural("settings.storage.kept", account.Messages, ("size", ByteSize(account.Bytes))),
                account.Messages > 0,
                _localizer.Format("settings.storage.free.name", ("account", account.EmailAddress))));
        }
    }

    /// <summary>Removes from this device the messages kept for an account; they are read from the server again when opened.</summary>
    [RelayCommand]
    private async Task FreeStorageAsync(AccountStorageItem? item)
    {
        if (item is null || Storage is not { } storage)
        {
            return;
        }

        var freed = await storage.FreeAsync(item.AccountId, CancellationToken.None);
        await LoadStorageAsync();
        StorageStatus = _localizer.Plural("settings.storage.freed", freed, ("account", item.Address));
    }

    private string ByteSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => _localizer.Format("settings.storage.size.gb", ("value", (bytes / (1024d * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture))),
        >= 1024 * 1024 => _localizer.Format("settings.storage.size.mb", ("value", (bytes / (1024d * 1024)).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture))),
        _ => _localizer.Format("settings.storage.size.kb", ("value", Math.Max(1, bytes / 1024).ToString(System.Globalization.CultureInfo.CurrentCulture))),
    };

    // ---- Settings kept in a file -------------------------------------------------------------

    /// <summary>The settings can be saved to a file and read back: the device has file dialogs.</summary>
    public bool HasBackup => Files is not null;

    /// <summary>What the last save or restore did, in a sentence (empty: nothing yet).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackupStatus))]
    public partial string BackupStatus { get; set; } = string.Empty;

    public bool HasBackupStatus => BackupStatus.Length > 0;

    /// <summary>The settings were replaced by those of a file: the page shows them once opened again.</summary>
    public event EventHandler? Restored;

    /// <summary>Writes the settings (no account, no password) to a file the user chooses.</summary>
    [RelayCommand]
    private async Task BackupSettingsAsync()
    {
        if (Files is not { } files)
        {
            return;
        }

        try
        {
            var target = await files.SaveFileAsync(_localizer["settings.backup.save"], SettingsBackup.FileName(DateTimeOffset.Now), CancellationToken.None);
            if (target is null)
            {
                return;
            }

            await using (target)
            {
                await target.WriteAsync(SettingsBackup.Write(Preferences), CancellationToken.None);
            }

            BackupStatus = _localizer["settings.backup.saved"];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSaveFailed(ex.GetType().Name);
            BackupStatus = _localizer["settings.backup.saveFailed"];
        }
    }

    /// <summary>Replaces the settings by those of a file the user chooses; a file that is not one changes nothing.</summary>
    [RelayCommand]
    private async Task RestoreSettingsAsync()
    {
        if (Files is not { } files)
        {
            return;
        }

        var picked = await files.PickFilesAsync(_localizer["settings.backup.restore"], CancellationToken.None);
        if (picked.Count == 0)
        {
            return;
        }

        if (SettingsBackup.Read(picked[0].Content, Preferences) is not { } restored)
        {
            BackupStatus = _localizer["settings.backup.invalid"];
            return;
        }

        // A language whose file is not on this device falls back to the one in use.
        restored = restored with { Language = _localizer.SetLanguage(restored.Language) };
        _saveVersion++;
        _session.Current = restored;
        _appearance.Apply(restored);
        Palette?.Cancel();
        var previous = _saving;
        _saving = SaveAfterAsync(previous, restored);
        PendingSave = _saving;
        await _saving;
        BackupStatus = _localizer["settings.backup.restored"];
        Restored?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The project's donation pages, opened in the browser on request only.</summary>
    public static readonly Uri SponsorsPage = new("https://github.com/sponsors/Lejiww");

    public static readonly Uri SupportPage = new("https://liberapay.com/lejiww");

    /// <summary>A web page to open in the browser (a donation page).</summary>
    public event EventHandler<Uri>? OpenWebRequested;

    [RelayCommand]
    private void OpenSponsorsPage() => OpenWebRequested?.Invoke(this, SponsorsPage);

    [RelayCommand]
    private void OpenSupportPage() => OpenWebRequested?.Invoke(this, SupportPage);

    public event EventHandler? CloseRequested;

    /// <summary>The settings, already open in their own window, are asked for again: the window comes to the front.</summary>
    public event EventHandler? ActivateRequested;

    public void RequestActivate() => ActivateRequested?.Invoke(this, EventArgs.Empty);

    public UserPreferences Preferences => _session.Current;

    /// <summary>Accounts section, provided by the shell (it needs the shell feedback channel).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccountsSection))]
    public partial AccountsSettingsViewModel? AccountsSection { get; set; }

    public bool HasAccountsSection => AccountsSection is { Items.Count: > 0 };

    public IReadOnlyList<OptionItem<AppTheme>> ThemeOptions { get; }

    public IReadOnlyList<OptionItem<UiDensity>> DensityOptions { get; }

    [ObservableProperty]
    public partial IReadOnlyList<LanguageChoice> Languages { get; private set; }

    public double MinTextScalePercent => UserPreferences.MinTextScale * 100;

    public double MaxTextScalePercent => UserPreferences.MaxTextScale * 100;

    public string Version =>
        typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public string VersionText => _localizer.Format("settings.about.version", ("version", Version));

    public string TextScaleText => _localizer.Format("settings.textSize.value", ("percent", (int)TextScalePercent));

    [ObservableProperty]
    public partial OptionItem<AppTheme>? SelectedTheme { get; set; }

    [ObservableProperty]
    public partial OptionItem<UiDensity>? SelectedDensity { get; set; }

    /// <summary>Where a message opens: next to the list, under it, or in its place.</summary>
    public IReadOnlyList<OptionItem<MailLayout>> LayoutOptions { get; }

    [ObservableProperty]
    public partial OptionItem<MailLayout>? SelectedLayout { get; set; }

    partial void OnSelectedLayoutChanged(OptionItem<MailLayout>? value) => Update(p => p with { Layout = value?.Value ?? MailLayout.Classic });

    /// <summary>Lines of the beginning of each message under its subject.</summary>
    public IReadOnlyList<OptionItem<PreviewLines>> PreviewOptions { get; }

    [ObservableProperty]
    public partial OptionItem<PreviewLines>? SelectedPreview { get; set; }

    partial void OnSelectedPreviewChanged(OptionItem<PreviewLines>? value) => Update(p => p with { Preview = value?.Value ?? PreviewLines.One });

    [ObservableProperty]
    public partial bool SenderPictures { get; set; }

    partial void OnSenderPicturesChanged(bool value) => Update(p => p with { SenderPictures = value });

    [ObservableProperty]
    public partial LanguageChoice? SelectedLanguage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextScaleText), nameof(IsDefaultTextSize))]
    public partial double TextScalePercent { get; set; }

    /// <summary>The accent colour: the one chosen, or that of the design in the theme shown.</summary>
    [ObservableProperty]
    public partial Avalonia.Media.Color AccentColor { get; set; }

    /// <summary>An accent colour was chosen (the design's own can be put back).</summary>
    public bool HasCustomAccent => Preferences.AccentColor is not null;

    // The colour shown is being read from the preferences, not chosen.
    private bool _showingAccent;

    private void ShowAccent()
    {
        _showingAccent = true;
        AccentColor = Preferences.AccentColor is { } chosen && Avalonia.Media.Color.TryParse(chosen, out var color)
            ? color
            : _appearance.DefaultAccent();
        _showingAccent = false;
        OnPropertyChanged(nameof(HasCustomAccent));
    }

    partial void OnAccentColorChanged(Avalonia.Media.Color value)
    {
        if (_showingAccent || _loading)
        {
            return;
        }

        Update(p => p with { AccentColor = $"#{value.R:X2}{value.G:X2}{value.B:X2}" });
        OnPropertyChanged(nameof(HasCustomAccent));
    }

    [RelayCommand]
    private void ResetAccent()
    {
        Update(p => p with { AccentColor = null });
        ShowAccent();
    }

    [ObservableProperty]
    public partial bool NotificationsEnabled { get; set; }

    [ObservableProperty]
    public partial bool NotificationsShowContent { get; set; }

    partial void OnNotificationsEnabledChanged(bool value) => UpdateNotifications(p => p with { NotificationsEnabled = value });

    /// <summary>Content allowed or not, in one switch: sender and subject, or the address alone.</summary>
    partial void OnNotificationsShowContentChanged(bool value)
    {
        if (_loading || SelectedNotificationDetail is null || (SelectedNotificationDetail.Value >= NotificationDetail.SenderAndSubject) == value)
        {
            return;
        }

        SelectedNotificationDetail = NotificationDetailOptions.First(o => o.Value == (value ? NotificationDetail.SenderAndSubject : NotificationDetail.Account));
    }

    /// <summary>What a new-mail notification shows, each choice with an example of the notification it gives.</summary>
    public IReadOnlyList<NotificationDetailOption> NotificationDetailOptions { get; }

    [ObservableProperty]
    public partial NotificationDetailOption? SelectedNotificationDetail { get; set; }

    partial void OnSelectedNotificationDetailChanged(NotificationDetailOption? value)
    {
        foreach (var option in NotificationDetailOptions)
        {
            option.IsSelected = ReferenceEquals(option, value);
        }

        if (value is null)
        {
            return;
        }

        var showContent = value.Value >= NotificationDetail.SenderAndSubject;
        if (NotificationsShowContent != showContent)
        {
            var loading = _loading;
            _loading = true;
            NotificationsShowContent = showContent;
            _loading = loading;
        }

        UpdateNotifications(p => p with { NotificationDetail = value.Value, NotificationsShowContent = showContent });
    }

    [RelayCommand]
    private void ChooseNotificationDetail(NotificationDetailOption? option)
    {
        if (option is not null)
        {
            SelectedNotificationDetail = option;
        }
    }

    // ---- Kinds of notification: how they show, how long they stay, reminders and rules ----------

    /// <summary>Shirmail's own notifications (their duration can be set) or the system's.</summary>
    public IReadOnlyList<OptionItem<NotificationStyle>> NotificationStyleOptions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesOwnNotifications), nameof(ShowsNotificationDisplay), nameof(ShowsSystemNotificationSettings))]
    public partial OptionItem<NotificationStyle>? SelectedNotificationStyle { get; set; }

    partial void OnSelectedNotificationStyleChanged(OptionItem<NotificationStyle>? value) =>
        Update(p => value is null ? p : p with { NotificationStyle = value.Value });

    /// <summary>Shirmail shows its own notifications: their duration can be chosen (the system decides for its own).</summary>
    public bool UsesOwnNotifications => SelectedNotificationStyle?.Value != NotificationStyle.System;

    /// <summary>How often every account is checked: from every minute to every half hour.</summary>
    public IReadOnlyList<OptionItem<int>> MailCheckOptions { get; }

    [ObservableProperty]
    public partial OptionItem<int>? SelectedMailCheck { get; set; }

    partial void OnSelectedMailCheckChanged(OptionItem<int>? value) =>
        Update(p => value is null ? p : p with { MailCheckMinutes = value.Value });

    /// <summary>On a phone: mail announced at once with the screen off on mobile data, rather than a spared battery.</summary>
    [ObservableProperty]
    public partial bool InstantMailOnMobileData { get; set; }

    partial void OnInstantMailOnMobileDataChanged(bool value) => Update(p => p with { InstantMailOnMobileData = value });

    /// <summary>The choice belongs to the phone, not to one account; a computer listens in any case.</summary>
    public bool ShowsMobileDataChoice => !HasWindows && !IsNotificationAccount;

    /// <summary>The durations offered, the same for every kind: a few seconds, a minute, or until closed.</summary>
    public IReadOnlyList<OptionItem<int>> NewMailDurationOptions { get; }

    public IReadOnlyList<OptionItem<int>> ReminderDurationOptions { get; }

    public IReadOnlyList<OptionItem<int>> RuleDurationOptions { get; }

    [ObservableProperty]
    public partial OptionItem<int>? SelectedNewMailDuration { get; set; }

    partial void OnSelectedNewMailDurationChanged(OptionItem<int>? value) =>
        UpdateNotifications(p => value is null ? p : p with { NewMailNotificationSeconds = value.Value });

    [ObservableProperty]
    public partial OptionItem<int>? SelectedReminderDuration { get; set; }

    partial void OnSelectedReminderDurationChanged(OptionItem<int>? value) =>
        UpdateNotifications(p => value is null ? p : p with { ReminderNotificationSeconds = value.Value });

    [ObservableProperty]
    public partial OptionItem<int>? SelectedRuleDuration { get; set; }

    partial void OnSelectedRuleDurationChanged(OptionItem<int>? value) =>
        UpdateNotifications(p => value is null ? p : p with { RuleNotificationSeconds = value.Value });

    private static OptionItem<int>[] Durations(Localizer localizer) =>
        [.. UserPreferences.NotificationDurations.Select(n => new OptionItem<int>(n, "settings.notifications.duration", localizer, l =>
            n == 0 ? l["settings.notifications.duration.untilClosed"]
            : n % 60 == 0 ? l.Plural("settings.notifications.duration.minutes", n / 60)
            : l.Plural("settings.notifications.duration.seconds", n)))];

    /// <summary>Calendar reminders show a notification.</summary>
    [ObservableProperty]
    public partial bool ReminderNotificationsEnabled { get; set; }

    partial void OnReminderNotificationsEnabledChanged(bool value) => UpdateNotifications(p => p with { ReminderNotificationsEnabled = value });

    /// <summary>What a reminder shows, each choice with an example of the notification it gives.</summary>
    public IReadOnlyList<ReminderDetailOption> ReminderDetailOptions { get; }

    [ObservableProperty]
    public partial ReminderDetailOption? SelectedReminderDetail { get; set; }

    partial void OnSelectedReminderDetailChanged(ReminderDetailOption? value)
    {
        foreach (var option in ReminderDetailOptions)
        {
            option.IsSelected = ReferenceEquals(option, value);
        }

        if (value is not null)
        {
            UpdateNotifications(p => p with { ReminderDetail = value.Value });
        }
    }

    [RelayCommand]
    private void ChooseReminderDetail(ReminderDetailOption? option)
    {
        if (option is not null)
        {
            SelectedReminderDetail = option;
        }
    }

    /// <summary>The notifications that rules ask for are shown.</summary>
    [ObservableProperty]
    public partial bool RuleNotificationsEnabled { get; set; }

    partial void OnRuleNotificationsEnabledChanged(bool value) => UpdateNotifications(p => p with { RuleNotificationsEnabled = value });

    /// <summary>
    /// Shows a notification (the example of the level chosen) as the account given, or all accounts, would show it:
    /// to see how it looks and how long it stays.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTryNotifications))]
    public partial Action<NotificationKind, string, string, Account?>? ShowExample { get; set; }

    public bool CanTryNotifications => ShowExample is not null;

    [RelayCommand]
    private void TryNotification(NotificationKind kind)
    {
        var mail = SelectedNotificationDetail ?? NotificationDetailOptions[0];
        var (title, body) = kind switch
        {
            NotificationKind.Reminder => (SelectedReminderDetail ?? ReminderDetailOptions[0]).Example,
            NotificationKind.Rule => (_localizer["settings.notifications.example.address"], _localizer["settings.ruleNotices.example"]),
            _ => (mail.PreviewTitle, mail.PreviewBody),
        };
        var account = SelectedNotificationScope?.Account;
        ShowExample?.Invoke(kind, account?.EmailAddress ?? title, body, account);
    }

    /// <summary>Closing the window keeps Shirmail running behind its notification-area icon.</summary>
    [ObservableProperty]
    public partial bool CloseToTray { get; set; }

    partial void OnCloseToTrayChanged(bool value) => Update(p => p with { CloseToTray = value });

    // ---- New versions of Shirmail ----------------------------------------------------------------

    /// <summary>The new version of Shirmail and what can be done about it (none: no Updates group).</summary>
    public UpdateViewModel? Updates { get; init; }

    public bool HasUpdates => Updates is not null;

    /// <summary>Shirmail looks for a new version by itself, when it starts and once a day.</summary>
    [ObservableProperty]
    public partial bool UpdateCheckEnabled { get; set; }

    partial void OnUpdateCheckEnabledChanged(bool value) => Update(p => p with { UpdateCheckEnabled = value });

    /// <summary>A new version found is downloaded at once; installing stays a decision of the user.</summary>
    [ObservableProperty]
    public partial bool UpdateAutoDownload { get; set; }

    partial void OnUpdateAutoDownloadChanged(bool value) => Update(p => p with { UpdateAutoDownload = value });

    [RelayCommand]
    private void OpenUpdatePage()
    {
        if (Updates?.Release is { } release)
        {
            OpenWebRequested?.Invoke(this, release.Page);
        }
    }

    // ---- Launch when the session opens ----------------------------------------------------------

    private IStartupRegistration? _startup;
    private bool _readingStartup;

    /// <summary>
    /// The launch of Shirmail when the session opens, held by the system: the switch shows what the system
    /// says, not a copy of it. None, or not supported here: the row is hidden.
    /// </summary>
    public IStartupRegistration? Startup
    {
        get => _startup;
        set
        {
            _startup = value;
            OnPropertyChanged(nameof(CanStartWithSystem));
            ReadStartup();
        }
    }

    public bool CanStartWithSystem => _startup is { IsSupported: true };

    /// <summary>Shirmail has windows to close (a computer): not on a phone, where the system runs the app.</summary>
    public bool HasWindows => !DeviceTraits.IsPhone;

    [ObservableProperty]
    public partial bool StartsWithSystem { get; set; }

    partial void OnStartsWithSystemChanged(bool value)
    {
        if (_readingStartup || _startup is not { IsSupported: true } startup || startup.TrySetEnabled(value))
        {
            return;
        }

        // The system refused: the switch goes back to what is really registered.
        LogStartupRefused();
        Avalonia.Threading.Dispatcher.UIThread.Post(ReadStartup);
    }

    private void ReadStartup()
    {
        _readingStartup = true;
        StartsWithSystem = _startup is { IsSupported: true, IsEnabled: true };
        _readingStartup = false;
    }

    /// <summary>Load remote images without asking; the view keeps the warning about what it reveals visible.</summary>
    [ObservableProperty]
    public partial bool LoadRemoteImages { get; set; }

    [ObservableProperty]
    public partial bool BlockTrackingPixels { get; set; }

    [ObservableProperty]
    public partial bool WarnTrackingPixels { get; set; }

    [ObservableProperty]
    public partial bool OfferLoginCodes { get; set; }

    /// <summary>Settings → Appearance → Colours.</summary>
    public PaletteSettingsViewModel? Palette { get; private set; }

    partial void OnOfferLoginCodesChanged(bool value) => Update(p => p with { OfferLoginCodes = value });

    partial void OnLoadRemoteImagesChanged(bool value) => Update(p => p with { LoadRemoteImages = value });

    /// <summary>The senders whose images load without asking, each one added from a message.</summary>
    public System.Collections.ObjectModel.ObservableCollection<ImageSenderItem> ImageSenders { get; } = [];

    public bool HasImageSenders => ImageSenders.Count > 0;

    private void ShowImageSenders()
    {
        ImageSenders.Clear();
        foreach (var address in Preferences.ImageSenders)
        {
            ImageSenders.Add(new ImageSenderItem(address, _localizer.Format("settings.privacy.imageSenders.remove", ("sender", address))));
        }

        OnPropertyChanged(nameof(HasImageSenders));
    }

    [RelayCommand]
    private void RemoveImageSender(ImageSenderItem? item)
    {
        if (item is null)
        {
            return;
        }

        Update(p => Shirmail.Application.Mail.ImageTrust.Without(p, item.Address));
        ShowImageSenders();
    }

    partial void OnBlockTrackingPixelsChanged(bool value) => Update(p => p with { BlockTrackingPixels = value });

    partial void OnWarnTrackingPixelsChanged(bool value) => Update(p => p with { WarnTrackingPixels = value });

    /// <summary>One row per conversation in the lists (on by default).</summary>
    [ObservableProperty]
    public partial bool GroupConversations { get; set; }

    partial void OnGroupConversationsChanged(bool value) => Update(p => p with { GroupConversations = value });

    // Downloads
    public IReadOnlyList<OptionItem<DownloadAheadScope>> DownloadScopeOptions { get; }

    public IReadOnlyList<OptionItem<int>> DownloadCountOptions { get; }

    public IReadOnlyList<OptionItem<int>> DownloadSizeOptions { get; }

    public IReadOnlyList<OptionItem<int>> DownloadParallelismOptions { get; }

    public IReadOnlyList<OptionItem<int>> SyncWindowOptions { get; }

    public IReadOnlyList<OptionItem<int>> UndoSendOptions { get; }

    [ObservableProperty]
    public partial OptionItem<int>? SelectedUndoSend { get; set; }

    partial void OnSelectedUndoSendChanged(OptionItem<int>? value) =>
        Update(p => value is null ? p : p with { UndoSendSeconds = value.Value });

    [ObservableProperty]
    public partial bool DownloadAhead { get; set; }

    [ObservableProperty]
    public partial OptionItem<DownloadAheadScope>? SelectedDownloadScope { get; set; }

    [ObservableProperty]
    public partial OptionItem<int>? SelectedDownloadCount { get; set; }

    [ObservableProperty]
    public partial OptionItem<int>? SelectedDownloadSize { get; set; }

    [ObservableProperty]
    public partial OptionItem<int>? SelectedDownloadParallelism { get; set; }

    [ObservableProperty]
    public partial OptionItem<int>? SelectedSyncWindow { get; set; }

    partial void OnDownloadAheadChanged(bool value) => Update(p => p with { DownloadAhead = value });

    partial void OnSelectedDownloadScopeChanged(OptionItem<DownloadAheadScope>? value) =>
        Update(p => value is null ? p : p with { DownloadAheadScope = value.Value });

    partial void OnSelectedDownloadCountChanged(OptionItem<int>? value) =>
        Update(p => value is null ? p : p with { DownloadAheadCount = value.Value });

    partial void OnSelectedDownloadSizeChanged(OptionItem<int>? value) =>
        Update(p => value is null ? p : p with { DownloadAheadMaxSizeKb = value.Value });

    partial void OnSelectedDownloadParallelismChanged(OptionItem<int>? value) =>
        Update(p => value is null ? p : p with { DownloadAheadParallelism = value.Value });

    partial void OnSelectedSyncWindowChanged(OptionItem<int>? value) =>
        Update(p => value is null ? p : p with { SyncWindow = value.Value });

    /// <summary>The offered values, plus the current one when it was set to another value (edited preferences file).</summary>
    private static IEnumerable<int> WithCurrent(int[] offered, int current) =>
        offered.Contains(current) ? offered : offered.Append(current).Order();

    private IReadOnlyList<OptionItem<int>> Counts(int[] offered, int current, string pluralKey) =>
        [.. WithCurrent(offered, current).Select(n => new OptionItem<int>(n, pluralKey, _localizer, l => l.Plural(pluralKey, n)))];

    private static string SizeLabel(Localizer localizer, int kb) => kb >= 1024 && kb % 1024 == 0
        ? localizer.Format("settings.download.size.mb", ("size", (kb / 1024).ToString(localizer.Culture)))
        : localizer.Format("settings.download.size.kb", ("size", kb.ToString(localizer.Culture)));

    /// <summary>Completes when the latest change has been saved.</summary>
    public Task PendingSave { get; private set; } = Task.CompletedTask;

    /// <summary>A change is saved this long after the last one (a slider dragged: one save, not fifty).</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(300);

    // Each change takes a number; only the latest one is saved, and one save at a time.
    private int _saveVersion;
    private Task _saving = Task.CompletedTask;

    // ---- Closed, and kept to be shown again (a phone) ----------------------------------------

    // The preferences and the theme these settings show: changed elsewhere, they show something else.
    private UserPreferences _known;
    private readonly Avalonia.Styling.ThemeVariant? _knownVariant;
    private bool _disposed;

    /// <summary>
    /// These settings can be shown again as they are: nothing they show was changed elsewhere, and nothing is left of
    /// what was done with them (a message about a file saved, for instance).
    /// </summary>
    public bool IsUpToDate =>
        !_disposed
        && ReferenceEquals(_known, _session.Current)
        && Equals(_knownVariant, Avalonia.Application.Current?.ActualThemeVariant)
        && !HasBackupStatus
        && !HasAccountsBackupStatus
        && StorageStatus.Length == 0;

    /// <summary>Closed but kept: what was being done ends, and the settings are back at their first section, or at the list of them.</summary>
    public void Rewind()
    {
        End();
        SearchText = string.Empty;
        SelectedNotificationScope = NotificationScopes.FirstOrDefault();
        SystemNotificationStatus = string.Empty;
        SelectedSection = Sections[0];
        OpensOnSection = false;
        SectionRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The last change is saved now rather than lost, and a palette that was only tried is given up.</summary>
    private void End()
    {
        if (!PendingSave.IsCompleted)
        {
            _saveVersion++;
            _saving = SaveAfterAsync(_saving, Preferences);
            PendingSave = _saving;
            Services.UiTasks.Observe(_saving);
        }

        // Closed without applying: the palette in force comes back; every other setting stays as set.
        if (Palette is { IsPending: true } palette)
        {
            palette.Cancel();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        End();
        _localizer.PropertyChanged -= OnLocalizerChanged;
        Shortcuts?.Detach();
        StopAssistants();
        StopPermissions();
        foreach (var option in ThemeOptions)
        {
            option.Dispose();
        }

        foreach (var option in NotificationDetailOptions)
        {
            option.Dispose();
        }

        foreach (var option in ReminderDetailOptions)
        {
            option.Dispose();
        }

        foreach (var option in NotificationStyleOptions.Cast<LocalizedOption>().Concat(NewMailDurationOptions).Concat(ReminderDurationOptions).Concat(RuleDurationOptions).Concat(MailCheckOptions))
        {
            option.Dispose();
        }

        foreach (var option in DensityOptions.Cast<LocalizedOption>().Concat(LayoutOptions).Concat(PreviewOptions).Concat(DownloadScopeOptions).Concat(DownloadCountOptions)
                     .Concat(DownloadSizeOptions).Concat(DownloadParallelismOptions).Concat(SyncWindowOptions).Concat(UndoSendOptions))
        {
            option.Dispose();
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    partial void OnSelectedThemeChanged(OptionItem<AppTheme>? value)
    {
        Update(p => p with { Theme = value?.Value ?? AppTheme.System });
        if (!_loading && !HasCustomAccent)
        {
            // The accent of the design differs from one theme to the other.
            ShowAccent();
        }
    }

    partial void OnSelectedDensityChanged(OptionItem<UiDensity>? value) =>
        Update(p => p with { Density = value?.Value ?? UiDensity.Comfortable });

    partial void OnTextScalePercentChanged(double value) =>
        Update(p => p with { TextScale = Math.Round(value) / 100 });

    partial void OnSelectedLanguageChanged(LanguageChoice? value)
    {
        if (_loading || value is null)
        {
            return;
        }

        var applied = _localizer.SetLanguage(value.Code);
        Update(p => p with { Language = applied });
    }

    private void Update(Func<UserPreferences, UserPreferences> change)
    {
        if (_loading)
        {
            return;
        }

        var changed = change(Preferences).Normalize();
        if (ReferenceEquals(_known, Preferences))
        {
            _known = changed;
        }

        _session.Current = changed;

        // A palette being tried stays on screen while another setting changes.
        _appearance.Apply(Palette?.Shown(Preferences) ?? Preferences);
        PendingSave = SaveLatestAsync(++_saveVersion);
    }

    private async Task SaveLatestAsync(int version)
    {
        await Task.Delay(SaveDelay);
        if (version != _saveVersion)
        {
            // A newer change came: it saves everything.
            return;
        }

        var previous = _saving;
        _saving = SaveAfterAsync(previous, Preferences);
        await _saving;
    }

    private async Task SaveAfterAsync(Task previous, UserPreferences preferences)
    {
        await previous;
        await SaveAsync(preferences);
    }

    private async Task SaveAsync(UserPreferences preferences)
    {
        try
        {
            await _store.SaveAsync(preferences, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSaveFailed(ex.GetType().Name);
        }
    }

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(TextScaleText));
        if (e.PropertyName == nameof(Localizer.CurrentLanguage))
        {
            RefreshAssistantTexts();
            RefreshNotificationScopeTexts();
            RefreshPermissionTexts();

            // After the choice in the list has settled: the list itself is replaced.
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshLanguages);
        }
        foreach (var section in Sections)
        {
            section.Refresh();
            section.IsMatch = section.Matches(SearchText);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The launch at sign-in could not be changed")]
    private partial void LogStartupRefused();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preferences could not be saved ({ExceptionType})")]
    private partial void LogSaveFailed(string exceptionType);
}

/// <summary>A sender of the list of trusted image senders, with the accessible name of its Remove button.</summary>
public sealed record ImageSenderItem(string Address, string RemoveLabel);

/// <summary>An account in the list of what is kept on this device.</summary>
public sealed record AccountStorageItem(Shirmail.Domain.Accounts.AccountId AccountId, string Address, string Kept, bool CanFree, string FreeLabel);
