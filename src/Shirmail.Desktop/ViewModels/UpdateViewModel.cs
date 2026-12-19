// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Updates;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

public enum UpdateStage
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Ready,
    Failed,
}

public enum UpdateProblem
{
    None,
    Unreachable,
    Checksum,
    Download,
    Install,

    /// <summary>The system asked for an administrator's password, and it was not given.</summary>
    Declined,
}

/// <summary>
/// The new version of Shirmail, from "is there one" to "install it": one state for the whole application,
/// shown in the settings and, when there is something to do, in the navigation. Looking and downloading can
/// be automatic (two preferences); installing never is.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    /// <summary>The first look, a little after the start, then one a day.</summary>
    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(20);

    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly AppUpdates _updates;
    private readonly PreferencesSession _session;
    private readonly Localizer _localizer;
    private readonly TimeProvider _time;
    private string? _packagePath;

    public UpdateViewModel(AppUpdates updates, PreferencesSession session, Localizer localizer, Version current, TimeProvider time)
    {
        _updates = updates;
        _session = session;
        _localizer = localizer;
        _time = time;
        Current = AppRelease.Normalize(current);
        localizer.PropertyChanged += (_, _) => RefreshTexts();
    }

    public Version Current { get; }

    /// <summary>The version of this copy of Shirmail, as its assembly states it.</summary>
    public static Version AppVersion() =>
        AppRelease.ParseVersion(typeof(UpdateViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion) ?? new Version(0, 0, 0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsAttention), nameof(AttentionText), nameof(ShowsDownload), nameof(ShowsInstall), nameof(ShowsPage), nameof(ShowsManualHint), nameof(ShowsAuthorizationHint), nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsBannerShown), nameof(ShowsNavReminder), nameof(BannerText), nameof(BannerHint), nameof(BannerActionText), nameof(ShowsBannerAction), nameof(ShowsBannerProgress))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    public partial UpdateStage Stage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(BannerText), nameof(BannerHint))]
    public partial UpdateProblem Problem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(ShowsDownload), nameof(ShowsPage), nameof(ShowsManualHint))]
    [NotifyPropertyChangedFor(nameof(IsBannerShown), nameof(ShowsNavReminder), nameof(BannerText), nameof(BannerHint), nameof(BannerActionText))]
    public partial AppRelease? Release { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(BannerText))]
    public partial int ProgressPercent { get; private set; }

    /// <summary>This copy of Shirmail can download and install a new version by itself.</summary>
    public bool CanInstall => _updates.CanInstall;

    public bool IsBusy => Stage is UpdateStage.Checking or UpdateStage.Downloading;

    /// <summary>This copy installs the new version itself; otherwise the user downloads it from its page.</summary>
    private bool InstallsHere => Release is { } release && _updates.PackageOf(release) is not null;

    /// <summary>There is something for the user to do: the navigation says so.</summary>
    public bool IsAttention => Stage is UpdateStage.Available or UpdateStage.Ready;

    public string InstallText => _localizer[$"settings.updates.install.{_updates.Style}"];

    public string AttentionText => _localizer[Stage == UpdateStage.Ready ? "nav.update.Ready" : "nav.update.Available"];

    public bool ShowsDownload => Stage == UpdateStage.Available && InstallsHere;

    public bool ShowsInstall => Stage == UpdateStage.Ready;

    public bool ShowsPage => Release is not null && Stage is UpdateStage.Available or UpdateStage.Failed && Release is not null;

    public bool ShowsManualHint => Stage == UpdateStage.Available && !InstallsHere;

    /// <summary>Installing will make the system ask for an administrator's password: the user is told before.</summary>
    public bool ShowsAuthorizationHint => Stage == UpdateStage.Ready && _updates.Style == UpdateInstallStyle.SystemPassword;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(UpdateNowCommand))]
    [NotifyPropertyChangedFor(nameof(ShowsBannerAction))]
    public partial bool IsInstalling { get; private set; }

    // ---- The banner above the window: the new version, what installing does, and one button to do it ----

    /// <summary>The version the user put off with "Later": the banner comes back for a newer one, or at the next start.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBannerShown), nameof(ShowsNavReminder))]
    private partial Version? PutOff { get; set; }

    /// <summary>The download was started from the banner: its progress and its outcome are shown there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBannerShown), nameof(ShowsNavReminder))]
    private partial bool IsQuickUpdate { get; set; }

    public bool IsBannerShown => Release is { } release && !Equals(PutOff, release.Version)
        && (IsAttention || IsQuickUpdate && Stage is UpdateStage.Downloading or UpdateStage.Failed);

    /// <summary>Put off in the banner, the new version stays one click away in the navigation.</summary>
    public bool ShowsNavReminder => IsAttention && !IsBannerShown;

    public string BannerText => Stage switch
    {
        UpdateStage.Downloading => _localizer.Format("update.banner.downloading", ("latest", LatestText), ("percent", ProgressPercent)),
        UpdateStage.Ready when Problem == UpdateProblem.Declined => _localizer[$"settings.updates.problem.{Problem}"],
        UpdateStage.Ready => _localizer.Format("update.banner.ready", ("latest", LatestText)),
        UpdateStage.Failed => _localizer[$"settings.updates.problem.{Problem}"],
        _ => _localizer.Format("update.banner.available", ("latest", LatestText), ("current", Text(Current))),
    };

    /// <summary>What pressing the button does, said before it is pressed.</summary>
    public string BannerHint => Stage switch
    {
        UpdateStage.Downloading => string.Empty,
        UpdateStage.Failed => string.Empty,
        _ when Release is not null && !InstallsHere => _localizer["update.banner.hint.Manual"],
        _ => _localizer[$"update.banner.hint.{_updates.Style}"],
    };

    public string BannerActionText => Stage switch
    {
        UpdateStage.Ready => InstallText,
        UpdateStage.Failed => _localizer["update.banner.retry"],
        _ when Release is not null && !InstallsHere => _localizer["settings.updates.page"],
        _ => _localizer["update.banner.now"],
    };

    public bool ShowsBannerAction => Stage is UpdateStage.Available or UpdateStage.Ready or UpdateStage.Failed && !IsInstalling;

    public bool ShowsBannerProgress => Stage == UpdateStage.Downloading;

    /// <summary>The download page of the new version, for a copy that cannot install itself.</summary>
    public event EventHandler<Uri>? PageRequested;

    private bool CanUpdateNow() => !IsInstalling && !IsBusy;

    /// <summary>
    /// The banner's button: downloads the new version if needed, then installs it; a copy that cannot
    /// install itself opens the download page instead.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUpdateNow))]
    private async Task UpdateNowAsync()
    {
        if (Release is not { } release)
        {
            return;
        }

        if (!InstallsHere)
        {
            PageRequested?.Invoke(this, release.Page);
            return;
        }

        IsQuickUpdate = true;
        if (Stage != UpdateStage.Ready)
        {
            await DownloadAsync();
        }

        if (Stage == UpdateStage.Ready)
        {
            await InstallAsync();
        }
    }

    [RelayCommand]
    private void PutOffUpdate()
    {
        PutOff = Release?.Version;
        IsQuickUpdate = false;
    }

    public string StatusText => Stage switch
    {
        UpdateStage.Checking => _localizer["settings.updates.status.Checking"],
        UpdateStage.UpToDate => _localizer.Format("settings.updates.status.UpToDate", ("version", Text(Current))),
        UpdateStage.Available => _localizer.Format("settings.updates.status.Available", ("latest", LatestText)),
        UpdateStage.Downloading => _localizer.Format("settings.updates.status.Downloading", ("latest", LatestText), ("percent", ProgressPercent)),
        UpdateStage.Ready when Problem == UpdateProblem.Declined => _localizer[$"settings.updates.problem.{Problem}"],
        UpdateStage.Ready => _localizer.Format($"settings.updates.status.Ready.{_updates.Style}", ("latest", LatestText)),
        UpdateStage.Failed => _localizer[$"settings.updates.problem.{Problem}"],
        _ => _localizer.Format("settings.updates.status.Idle", ("version", Text(Current))),
    };

    private string LatestText => Release is { } release ? Text(release.Version) : string.Empty;

    private static string Text(Version version) => version.ToString(3);

    /// <summary>The installer has started: Shirmail must quit for it to replace the files.</summary>
    public event EventHandler? QuitRequested;

    /// <summary>
    /// Looks for a new version a little after the start, then once a day, for as long as the preference
    /// allows it. A look that fails says nothing: the next one will tell.
    /// </summary>
    public async Task WatchAsync(CancellationToken cancellationToken)
    {
        var delay = FirstCheckDelay;
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(delay, _time, cancellationToken);
            delay = CheckInterval;
            if (_session.Current.UpdateCheckEnabled && !IsBusy && Stage != UpdateStage.Ready)
            {
                await LookAsync(quiet: true, cancellationToken);
            }
        }
    }

    private bool CanCheck() => !IsBusy;

    partial void OnStageChanged(UpdateStage value) => UpdateNowCommand.NotifyCanExecuteChanged();

    /// <summary>"Check now": the answer is always shown, a failure included.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckAsync() => LookAsync(quiet: false, CancellationToken.None);

    private async Task LookAsync(bool quiet, CancellationToken cancellationToken)
    {
        var before = Stage;
        Stage = UpdateStage.Checking;
        var check = await _updates.CheckAsync(Current, cancellationToken);
        switch (check.Status)
        {
            case UpdateCheckStatus.Available:
                Release = check.Release;
                Stage = UpdateStage.Available;
                if (_session.Current.UpdateAutoDownload && InstallsHere)
                {
                    await DownloadAsync();
                }

                break;
            case UpdateCheckStatus.UpToDate:
                Release = null;
                Stage = UpdateStage.UpToDate;
                break;
            default:
                if (quiet)
                {
                    Stage = before is UpdateStage.Checking ? UpdateStage.Idle : before;
                }
                else
                {
                    Fail(UpdateProblem.Unreachable);
                }

                break;
        }
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (Release is not { } release || Stage == UpdateStage.Downloading)
        {
            return;
        }

        ProgressPercent = 0;
        Stage = UpdateStage.Downloading;
        var progress = new Progress<double>(done => ProgressPercent = (int)Math.Round(done * 100));
        var download = await _updates.DownloadAsync(release, progress, CancellationToken.None);
        switch (download.Status)
        {
            case UpdateDownloadStatus.Ready:
                _packagePath = download.PackagePath;
                Problem = UpdateProblem.None;
                Stage = UpdateStage.Ready;
                break;
            case UpdateDownloadStatus.ChecksumMismatch:
                Fail(UpdateProblem.Checksum);
                break;
            case UpdateDownloadStatus.NoPackage:
                Stage = UpdateStage.Available;
                break;
            default:
                Fail(UpdateProblem.Download);
                break;
        }
    }

    private bool CanInstallNow() => !IsInstalling;

    /// <summary>
    /// Installs the downloaded version: Shirmail quits and comes back by itself once updated, or, on a phone,
    /// the system takes over. A refused password leaves the version ready to install.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanInstallNow))]
    private async Task InstallAsync()
    {
        if (Stage != UpdateStage.Ready || _packagePath is null)
        {
            return;
        }

        IsInstalling = true;
        try
        {
            switch (await _updates.InstallAsync(_packagePath, CancellationToken.None))
            {
                case UpdateInstallResult.Quit:
                    QuitRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case UpdateInstallResult.HandedOver:
                    break;
                case UpdateInstallResult.Declined:
                    Problem = UpdateProblem.Declined;
                    OnPropertyChanged(nameof(StatusText));
                    break;
                default:
                    Fail(UpdateProblem.Install);
                    break;
            }
        }
        finally
        {
            IsInstalling = false;
        }
    }

    private void Fail(UpdateProblem problem)
    {
        Problem = problem;
        Stage = UpdateStage.Failed;
    }

    private void RefreshTexts()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AttentionText));
        OnPropertyChanged(nameof(InstallText));
        OnPropertyChanged(nameof(BannerText));
        OnPropertyChanged(nameof(BannerHint));
        OnPropertyChanged(nameof(BannerActionText));
    }
}
