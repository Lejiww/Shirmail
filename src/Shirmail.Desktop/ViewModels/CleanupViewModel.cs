// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

public enum CleanupTab
{
    Senders,
    OldMail,
    Large,
    Report,
    Automatic,
}

/// <summary>A choice of a list (an age, a size, a folder), with its label.</summary>
/// <summary>The order of the senders list.</summary>
public enum SenderSort
{
    Count,
    Size,
    Unread,
}

public sealed record CleanupChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A sender of the analysis, with what it takes and what can be done about it.</summary>
public sealed partial class SenderRowViewModel : ObservableObject
{
    public SenderRowViewModel(SenderStats stats, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(localizer);
        Stats = stats;
        Unsubscribe = UnsubscribeOptions.Parse(stats.ListUnsubscribe, stats.OneClickUnsubscribe);
        Title = string.IsNullOrWhiteSpace(stats.Name) ? stats.Address : stats.Name;
        Detail = localizer.Format(
            "cleanup.sender.detail",
            ("count", localizer.Plural("cleanup.messages", stats.Count)),
            ("size", DisplayFormat.FileSize(stats.Size, localizer)),
            ("unread", stats.Unread.ToString(localizer.Culture)),
            ("date", stats.Last.ToLocalTime().ToString("d", localizer.Culture)));
        AccessibleName = DisplayText.List(localizer, Title, Detail);
    }

    public SenderStats Stats { get; }

    public UnsubscribeOptions Unsubscribe { get; }

    public string Title { get; }

    public string Address => Stats.Address;

    public bool ShowsAddress => !string.Equals(Title, Address, StringComparison.Ordinal);

    public string Detail { get; }

    /// <summary>A mailing list: it can be left.</summary>
    public bool IsList => Unsubscribe.Best != UnsubscribeWay.None;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsDone { get; set; }

    /// <summary>An action of this sender waits its turn or runs in the background.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsBusy { get; set; }

    /// <summary>Another action can be chosen for this sender.</summary>
    public bool CanAct => !IsDone && !IsBusy;

    public string AccessibleName { get; }
}

/// <summary>One of the largest messages, to send to the Trash alone.</summary>
public sealed partial class LargeRowViewModel(FolderDigest item, Localizer localizer) : ObservableObject
{
    public FolderDigest Item { get; } = item;

    public string Subject { get; } = string.IsNullOrWhiteSpace(item.Digest.Subject) ? localizer["message.subject.empty"] : item.Digest.Subject;

    public string Detail { get; } = localizer.Format(
        "cleanup.large.detail",
        ("sender", item.Digest.From?.Name ?? item.Digest.From?.Address ?? string.Empty),
        ("date", item.Digest.Date.ToLocalTime().ToString("d", localizer.Culture)));

    public string SizeText { get; } = DisplayFormat.FileSize(item.Digest.Size, localizer);

    [ObservableProperty]
    public partial bool IsGone { get; set; }
}

/// <summary>An automatic clean-up of a folder, in words, with its switch.</summary>
public sealed record PolicyRowViewModel(CleanupPolicy Policy, string Text, string LastRunText);

/// <summary>A bar of the report (a month, an age): its label, its value and its share of the largest.</summary>
public sealed record ReportBar(string Label, string Value, double Ratio);

/// <summary>
/// The "Clean-up" page: what fills the mailbox (senders, old mail, large mail, a report) read from the server, and
/// actions that apply to every matching message there, not only the downloaded ones. Each action is counted on the
/// server and confirmed with that number first; deleting moves to the Trash; starred messages are spared by default.
/// </summary>
public sealed partial class CleanupViewModel : ObservableObject, IDisposable, IOverlayPage
{
    void IOverlayPage.RequestClose() => Close();

    private static readonly int[] AgesInMonths = [6, 12, 24, 60];
    private static readonly int[] SizesInMegabytes = [5, 10, 25];
    private static readonly int[] PolicyDays = [30, 90, 180, 365];
    private static readonly CleanupAction[] PolicyKinds = [CleanupAction.Trash, CleanupAction.Archive, CleanupAction.MarkRead];
    /// <summary>Rows built at once; the search and the order always look at every sender analysed.</summary>
    internal const int SendersShown = 300;

    private readonly MailboxCleanup _cleanup;
    private readonly SenderLists? _senders;
    private readonly Unsubscriber? _unsubscriber;

    /// <summary>Rules and automatic clean-up (the Automatic tab), when available.</summary>
    public MailRules? Rules { get; init; }

    public bool HasAutomatic => Rules is not null;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;
    private readonly TimeProvider _time;
    private readonly Func<Task> _afterChange;
    private IReadOnlyList<SenderStats> _allSenders = [];
    private readonly Dictionary<string, SenderRowViewModel> _senderRows = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<FolderId> _receivedFolders = [];
    private IReadOnlyList<MailFolder> _received = [];
    private CancellationTokenSource? _work;

    public CleanupViewModel(MailboxCleanup cleanup, SenderLists? senders, Unsubscriber? unsubscriber, IShellFeedback feedback, Localizer localizer, TimeProvider time, IReadOnlyList<Account> accounts, Account current, Func<Task> afterChange)
    {
        _cleanup = cleanup;
        _senders = senders;
        _unsubscriber = unsubscriber;
        _feedback = feedback;
        _localizer = localizer;
        _time = time;
        _afterChange = afterChange;
        Accounts = accounts;
        AccountChoices = [.. accounts.Select(a => new CleanupChoice<Account>(a, a.EmailAddress))];
        Ages = [.. AgesInMonths.Select(m => new CleanupChoice<int>(m, localizer.Plural(m % 12 == 0 ? "cleanup.age.years" : "cleanup.age.months", m % 12 == 0 ? m / 12 : m)))];
        SenderSorts = [.. Enum.GetValues<SenderSort>().Select(s => new CleanupChoice<SenderSort>(s, localizer[$"cleanup.sender.sort.{s}"]))];
        SelectedSenderSort = SenderSorts[0];
        Sizes = [.. SizesInMegabytes.Select(s => new CleanupChoice<int>(s, localizer.Format("cleanup.size.over", ("size", DisplayFormat.FileSize(s * 1024L * 1024, localizer)))))];
        PolicyAges = [.. PolicyDays.Select(d => new CleanupChoice<int>(d, localizer.Plural("cleanup.auto.days", d)))];
        PolicyActions = [.. PolicyKinds.Select(a => new CleanupChoice<CleanupAction>(a, localizer[$"cleanup.auto.action.{a}"]))];
        SelectedAge = Ages[1];
        SelectedSize = Sizes[1];
        _selectedAccount = current;
    }

    public event EventHandler? CloseRequested;

    /// <summary>A web page to open in the browser, already confirmed (an unsubscribe page).</summary>
    public event EventHandler<Uri>? OpenWebRequested;

    public IReadOnlyList<Account> Accounts { get; }

    /// <summary>The accounts as the list shows them, and as a screen reader says them: by their address.</summary>
    public IReadOnlyList<CleanupChoice<Account>> AccountChoices { get; }

    public CleanupChoice<Account>? SelectedAccountChoice
    {
        get => AccountChoices.FirstOrDefault(c => c.Value.Id == _selectedAccount.Id);
        set
        {
            if (value is not null)
            {
                SelectedAccount = value.Value;
            }
        }
    }

    public bool HasSeveralAccounts => Accounts.Count > 1;

    private Account _selectedAccount;

    public Account SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (value is not null && value.Id != _selectedAccount.Id && SetProperty(ref _selectedAccount, value))
            {
                OnPropertyChanged(nameof(SelectedAccountChoice));
                // The analysis or count of the previous account stops: its result would not be this account's.
                _work?.Cancel();
                UiTasks.Observe(LoadAsync(CancellationToken.None));
            }
        }
    }

    // ---- Tabs ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSendersTab), nameof(IsOldMailTab), nameof(IsLargeTab), nameof(IsReportTab), nameof(IsAutomaticTab))]
    public partial CleanupTab Tab { get; set; }

    public bool IsSendersTab => Tab == CleanupTab.Senders;

    public bool IsOldMailTab => Tab == CleanupTab.OldMail;

    public bool IsLargeTab => Tab == CleanupTab.Large;

    public bool IsReportTab => Tab == CleanupTab.Report;

    public bool IsAutomaticTab => Tab == CleanupTab.Automatic;

    [RelayCommand]
    private void ShowTab(CleanupTab tab) => Tab = tab;

    /// <summary>The result of a task belongs to its section: another section opens without it.</summary>
    partial void OnTabChanged(CleanupTab value)
    {
        if (!IsWorking)
        {
            ResultText = string.Empty;
        }
    }

    // ---- Work in progress and results ----

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyseCommand), nameof(FindOldCommand), nameof(FindLargeCommand))]
    public partial bool IsWorking { get; set; }

    [ObservableProperty]
    public partial string WorkText { get; set; } = string.Empty;

    /// <summary>What the last action did (or why it could not).</summary>
    [ObservableProperty]
    public partial string ResultText { get; set; } = string.Empty;

    [RelayCommand]
    private void CancelWork() => _work?.Cancel();

    private bool CanStart() => !IsWorking;

    // ---- Quota ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuota), nameof(QuotaText), nameof(QuotaRatio), nameof(IsQuotaHigh))]
    public partial MailQuota? Quota { get; set; }

    public bool HasQuota => Quota is not null;

    public double QuotaRatio => Quota?.Ratio ?? 0;

    /// <summary>Share of the space used from which the bar warns that the mailbox is nearly full.</summary>
    public const double HighQuotaRatio = 0.85;

    public bool IsQuotaHigh => QuotaRatio >= HighQuotaRatio;

    public string QuotaText => Quota is { } q
        ? _localizer.Format("cleanup.quota", ("used", DisplayFormat.FileSize(q.UsedBytes, _localizer)), ("limit", DisplayFormat.FileSize(q.LimitBytes, _localizer)), ("percent", Math.Round(q.Ratio * 100).ToString(_localizer.Culture)))
        : _localizer["cleanup.quota.unknown"];

    // ---- Analysis (senders, largest, report) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnalysis), nameof(NeedsAnalysis))]
    public partial MailboxAnalysis? Analysis { get; set; }

    public bool HasAnalysis => Analysis is not null;

    public bool NeedsAnalysis => Analysis is null;

    public ObservableCollection<SenderRowViewModel> Senders { get; } = [];

    [ObservableProperty]
    public partial string SenderSearch { get; set; } = string.Empty;

    public ObservableCollection<LargeRowViewModel> Largest { get; } = [];

    public ObservableCollection<ReportBar> Months { get; } = [];

    public ObservableCollection<ReportBar> UnreadAges { get; } = [];

    [ObservableProperty]
    public partial string ReportSummary { get; set; } = string.Empty;

    // The load of the account chosen: choosing another one stops it.
    private CancellationTokenSource? _loading;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        _loading?.Cancel();
        var loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loading = loading;
        var token = loading.Token;
        var account = SelectedAccount;
        Analysis = null;
        _allSenders = [];
        Senders.Clear();
        Largest.Clear();
        Months.Clear();
        UnreadAges.Clear();
        ResultText = string.Empty;
        OldCount = null;
        LargeCount = null;
        try
        {
            var folders = await _cleanup.DefaultFoldersAsync(account.Id, token);
            token.ThrowIfCancellationRequested();
            _received = folders;
            _receivedFolders = [.. folders.Select(f => f.Id)];
            Folders = [new CleanupChoice<FolderId?>(null, _localizer["cleanup.folder.all"]), .. FolderLayout.InTreeOrder(folders, _localizer).Select(f => new CleanupChoice<FolderId?>(f.Folder.Id, f.Placement.FullLabel))];
            SelectedFolder = Folders[0];
            PolicyFolders = [.. Folders.Where(f => f.Value is not null).Select(f => new CleanupChoice<FolderId>(f.Value!.Value, f.Label))];
            PolicyFolder = PolicyFolders.FirstOrDefault();
            await LoadPoliciesAsync(token);
            var quota = await _cleanup.GetQuotaAsync(account.Id, token);
            token.ThrowIfCancellationRequested();
            Quota = quota;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Another account was chosen meanwhile: its own load shows it.
        }
        finally
        {
            if (ReferenceEquals(_loading, loading))
            {
                _loading = null;
            }

            loading.Dispose();
        }
    }

    // ---- Automatic clean-up ----

    public ObservableCollection<PolicyRowViewModel> Policies { get; } = [];

    public ObservableCollection<string> Journal { get; } = [];

    public bool HasNoPolicy => Policies.Count == 0;

    public bool HasJournal => Journal.Count > 0;

    [ObservableProperty]
    public partial IReadOnlyList<CleanupChoice<FolderId>> PolicyFolders { get; set; } = [];

    [ObservableProperty]
    public partial CleanupChoice<FolderId>? PolicyFolder { get; set; }

    public IReadOnlyList<CleanupChoice<int>> PolicyAges { get; }

    [ObservableProperty]
    public partial CleanupChoice<int>? PolicyAge { get; set; }

    public IReadOnlyList<CleanupChoice<CleanupAction>> PolicyActions { get; }

    [ObservableProperty]
    public partial CleanupChoice<CleanupAction>? PolicyAction { get; set; }

    private async Task LoadPoliciesAsync(CancellationToken cancellationToken)
    {
        Policies.Clear();
        Journal.Clear();
        if (Rules is null)
        {
            return;
        }

        PolicyAge ??= PolicyAges[1];
        PolicyAction ??= PolicyActions[0];
        string FolderName(FolderId id) => Folders.FirstOrDefault(f => f.Value == id)?.Label ?? string.Empty;
        var account = SelectedAccount;
        var policies = await Rules.ListPoliciesAsync(account.Id, cancellationToken);
        var log = await Rules.ListLogAsync(account.Id, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (account.Id != SelectedAccount.Id)
        {
            return;
        }

        foreach (var policy in policies)
        {
            Policies.Add(new PolicyRowViewModel(
                policy,
                _localizer.Format("cleanup.auto.rule", ("folder", FolderName(policy.Folder)), ("days", _localizer.Plural("cleanup.auto.days", policy.OlderThanDays)), ("action", _localizer[$"cleanup.auto.action.{policy.Action}"])),
                policy.LastRun is { } last ? _localizer.Format("cleanup.auto.lastRun", ("date", last.ToLocalTime().ToString("g", _localizer.Culture))) : _localizer["cleanup.auto.never"]));
        }

        foreach (var entry in log)
        {
            Journal.Add(_localizer.Format("cleanup.auto.logLine", ("date", entry.At.ToLocalTime().ToString("g", _localizer.Culture)), ("folder", FolderName(entry.Folder)), ("result", _localizer.Plural($"cleanup.done.{entry.Action}", entry.Count))));
        }

        OnPropertyChanged(nameof(HasNoPolicy));
        OnPropertyChanged(nameof(HasJournal));
    }

    /// <summary>Adds an automatic clean-up (on, starred spared): it first runs at the next synchronization.</summary>
    [RelayCommand]
    private async Task AddPolicyAsync()
    {
        if (Rules is null || PolicyFolder is null || PolicyAge is null || PolicyAction is null)
        {
            return;
        }

        await Rules.SavePolicyAsync(new CleanupPolicy(0, SelectedAccount.Id, PolicyFolder.Value, PolicyAge.Value, PolicyAction.Value, true, null), CancellationToken.None);
        await LoadPoliciesAsync(CancellationToken.None);
        ResultText = _localizer["cleanup.auto.added"];
    }

    [RelayCommand]
    private async Task TogglePolicyAsync(PolicyRowViewModel? row)
    {
        if (Rules is null || row is null)
        {
            return;
        }

        await Rules.SavePolicyAsync(row.Policy with { Enabled = !row.Policy.Enabled }, CancellationToken.None);
        await LoadPoliciesAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task DeletePolicyAsync(PolicyRowViewModel? row)
    {
        if (Rules is null || row is null)
        {
            return;
        }

        await Rules.DeletePolicyAsync(row.Policy.Id, CancellationToken.None);
        await LoadPoliciesAsync(CancellationToken.None);
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task AnalyseAsync()
    {
        var work = Begin(_localizer["cleanup.analysis.starting"]);
        var account = SelectedAccount;
        var folders = _receivedFolders;
        try
        {
            var progress = new Progress<AnalysisProgress>(p => WorkText = _localizer.Format("cleanup.analysis.progress", ("read", p.Read.ToString("N0", _localizer.Culture)), ("total", p.Total.ToString("N0", _localizer.Culture))));
            var (status, analysis) = await Task.Run(() => _cleanup.AnalyzeAsync(account.Id, folders, progress, work.Token), work.Token);
            if (account.Id != SelectedAccount.Id)
            {
                // The analysis of the account left: not shown on the one chosen since.
                return;
            }

            if (analysis is null)
            {
                ResultText = _localizer[$"cleanup.failed.{status}"];
                return;
            }

            Show(analysis);
        }
        catch (OperationCanceledException)
        {
            ResultText = account.Id == SelectedAccount.Id ? _localizer["cleanup.cancelled"] : string.Empty;
        }
        finally
        {
            End(work);
        }
    }

    private void Show(MailboxAnalysis analysis)
    {
        Analysis = analysis;
        _allSenders = analysis.Senders;
        _senderRows.Clear();
        FilterSenders();
        Largest.Clear();
        foreach (var item in analysis.Largest)
        {
            Largest.Add(new LargeRowViewModel(item, _localizer));
        }

        ReportSummary = _localizer.Format(
            "cleanup.report.summary",
            ("count", analysis.Total.ToString("N0", _localizer.Culture)),
            ("size", DisplayFormat.FileSize(analysis.Size, _localizer)),
            ("unread", analysis.Unread.ToString("N0", _localizer.Culture)),
            ("senders", analysis.Senders.Count.ToString("N0", _localizer.Culture)));
        Months.Clear();
        var months = analysis.PerMonth.OrderByDescending(m => m.Key).Take(24).OrderBy(m => m.Key).ToList();
        var top = Math.Max(1, months.Select(m => m.Value).DefaultIfEmpty(1).Max());
        foreach (var (month, count) in months)
        {
            Months.Add(new ReportBar(month.ToDateTime(TimeOnly.MinValue).ToString(MonthPattern, _localizer.Culture), count.ToString("N0", _localizer.Culture), (double)count / top));
        }

        UnreadAges.Clear();
        var ages = Enumerable.Range(0, 6).Select(y => (Years: y, Count: analysis.UnreadByAgeYears.GetValueOrDefault(y))).ToList();
        var most = Math.Max(1, ages.Max(a => a.Count));
        foreach (var (years, count) in ages)
        {
            UnreadAges.Add(new ReportBar(_localizer[$"cleanup.report.age.{years}"], count.ToString("N0", _localizer.Culture), (double)count / most));
        }
    }

    /// <summary>Month and year in the order of the language, the month abbreviated ("Nov 2026", "nov. 2026").</summary>
    private string MonthPattern => _localizer.Culture.DateTimeFormat.YearMonthPattern.Replace("MMMM", "MMM", StringComparison.Ordinal);

    public IReadOnlyList<CleanupChoice<SenderSort>> SenderSorts { get; }

    [ObservableProperty]
    public partial CleanupChoice<SenderSort> SelectedSenderSort { get; set; }

    /// <summary>Said when more senders match than are shown: the search finds the others.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreSenders))]
    public partial string MoreSendersText { get; private set; } = string.Empty;

    public bool HasMoreSenders => MoreSendersText.Length > 0;

    /// <summary>
    /// Every sender analysed is searched and sorted (space used, messages, unread messages); only the first rows
    /// are built. A row keeps its state (an action under way) when the search or the order changes.
    /// </summary>
    private void FilterSenders()
    {
        Senders.Clear();
        var search = SenderSearch.Trim();
        var matching = _allSenders.Where(s => search.Length == 0 || s.Address.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (s.Name?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false));
        var sorted = (SelectedSenderSort?.Value ?? SenderSort.Count) switch
        {
            SenderSort.Size => matching.OrderByDescending(s => s.Size).ThenByDescending(s => s.Count),
            SenderSort.Unread => matching.OrderByDescending(s => s.Unread).ThenByDescending(s => s.Count),
            _ => matching.OrderByDescending(s => s.Count).ThenByDescending(s => s.Size),
        };
        var total = 0;
        foreach (var sender in sorted)
        {
            if (++total <= SendersShown)
            {
                if (!_senderRows.TryGetValue(sender.Address, out var row))
                {
                    row = new SenderRowViewModel(sender, _localizer);
                    _senderRows[sender.Address] = row;
                }

                Senders.Add(row);
            }
        }

        MoreSendersText = total > SendersShown
            ? _localizer.Format("cleanup.sender.more", ("shown", SendersShown.ToString("N0", _localizer.Culture)), ("total", total.ToString("N0", _localizer.Culture)))
            : string.Empty;
    }

    partial void OnSenderSearchChanged(string value) => FilterSenders();

    partial void OnSelectedSenderSortChanged(CleanupChoice<SenderSort> value) => FilterSenders();

    // ---- Sender actions ----

    private CleanupTarget SenderTarget(SenderRowViewModel row) => new(SelectedAccount.Id, _receivedFolders, new MailSearch { From = row.Address, FromExact = true });

    // The actions on senders are queued: each one is chosen in a moment and runs in the background while the next is
    // chosen; nothing waits for them. The server takes the work of one account in turn (its lock, shared with the
    // synchronization), the accounts side by side. They go on when the page is closed.

    /// <summary>
    /// A sender's action is confirmed in a dialog with its count on the server (a computer, where it is a single
    /// click). On a phone, the action is chosen in a list and Apply confirms it: it goes to the queue at once.
    /// </summary>
    public bool AsksBeforeSenderActions { get; set; } = !DeviceTraits.IsPhone;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task TrashSenderAsync(SenderRowViewModel? row) => SenderActionAsync(row, CleanupAction.Trash, block: false);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ArchiveSenderAsync(SenderRowViewModel? row) => SenderActionAsync(row, CleanupAction.Archive, block: false);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task MarkSenderReadAsync(SenderRowViewModel? row) => SenderActionAsync(row, CleanupAction.MarkRead, block: false);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task BlockSenderAsync(SenderRowViewModel? row) => SenderActionAsync(row, CleanupAction.Trash, block: true);

    /// <summary>Queues an action on every message of a sender; the task ends when it has run (the page does not wait for it).</summary>
    private async Task SenderActionAsync(SenderRowViewModel? row, CleanupAction action, bool block)
    {
        if (row is not { CanAct: true })
        {
            return;
        }

        var target = SenderTarget(row);
        row.IsBusy = true;
        try
        {
            if (AsksBeforeSenderActions && !await ConfirmSenderActionAsync(row, target, action))
            {
                return;
            }

            row.StatusText = _localizer["cleanup.sender.queued"];
            var result = await RunQueuedAsync(row, target, action);
            if (result is null)
            {
                return;
            }

            if (block && _senders is not null)
            {
                await _senders.AddAsync(row.Address, SenderListKind.Blocked, CancellationToken.None);
            }

            if (action != CleanupAction.MarkRead && result.Succeeded)
            {
                row.IsDone = true;
            }

            row.StatusText = result.MissingFolder ? _localizer[$"cleanup.missing.{action}"]
                : !result.Succeeded ? _localizer.Format("cleanup.partial", ("done", result.Done.ToString("N0", _localizer.Culture)), ("reason", _localizer[$"cleanup.failed.{result.Status}"]))
                : _localizer.Plural(block ? "cleanup.sender.blocked" : $"cleanup.done.{action}", result.Done);
        }
        finally
        {
            row.IsBusy = false;
        }
    }

    /// <summary>Counts the sender's messages on the server (on its row, the page stays free) and asks with that number.</summary>
    private async Task<bool> ConfirmSenderActionAsync(SenderRowViewModel row, CleanupTarget target, CleanupAction action)
    {
        row.StatusText = _localizer["cleanup.counting"];
        var (status, count) = await Task.Run(() => _cleanup.CountAsync(target, CancellationToken.None));
        row.StatusText = string.Empty;
        if (status != SyncStatus.Success)
        {
            row.StatusText = _localizer[$"cleanup.failed.{status}"];
            return false;
        }

        if (count == 0)
        {
            row.StatusText = _localizer["cleanup.nothing"];
            return false;
        }

        return await _feedback.ConfirmAsync(
            _localizer[$"cleanup.confirm.title.{action}"],
            _localizer.Format($"cleanup.confirm.{action}", ("count", _localizer.Plural("cleanup.messages", count)), ("what", _localizer.Format("cleanup.what.sender", ("sender", row.Address)))),
            _localizer[$"cleanup.confirm.button.{action}"],
            destructive: action == CleanupAction.Trash);
    }

    /// <summary>Runs an action in the background, its progress on the row; null when it could not run at all.</summary>
    private async Task<CleanupResult?> RunQueuedAsync(SenderRowViewModel row, CleanupTarget target, CleanupAction action)
    {
        var progress = new Progress<int>(done => row.StatusText = _localizer.Format("cleanup.sender.progress", ("done", done.ToString("N0", _localizer.Culture))));
        try
        {
            return await Task.Run(() => _cleanup.ApplyAsync(target, action, progress, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            row.StatusText = _localizer["cleanup.failed.ServerError"];
            return null;
        }
        finally
        {
            // What was done shows in the mailbox (once for several actions ending together).
            await RefreshMailboxAsync();
        }
    }

    private Task? _refresh;
    private bool _refreshAgain;

    private async Task RefreshMailboxAsync()
    {
        if (_refresh is { IsCompleted: false })
        {
            _refreshAgain = true;
            await _refresh;
            return;
        }

        _refresh = RefreshUntilQuietAsync();
        await _refresh;
    }

    private async Task RefreshUntilQuietAsync()
    {
        do
        {
            _refreshAgain = false;
            await _afterChange();
        }
        while (_refreshAgain);
    }

    /// <summary>Leaves a mailing list the best way it offers; an email or a web page only once confirmed.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task UnsubscribeAsync(SenderRowViewModel? row)
    {
        if (row is not { CanAct: true } || _unsubscriber is null)
        {
            return;
        }

        var options = row.Unsubscribe;
        row.IsBusy = true;
        try
        {
            switch (options.Best)
            {
                case UnsubscribeWay.OneClick:
                    if (AsksBeforeSenderActions && !await _feedback.ConfirmAsync(_localizer["cleanup.unsubscribe.title"], _localizer.Format("cleanup.unsubscribe.oneClick", ("sender", row.Address)), _localizer["cleanup.unsubscribe.confirm"], destructive: false))
                    {
                        return;
                    }

                    row.StatusText = _localizer["cleanup.sender.queued"];
                    var oneClick = await Task.Run(() => _unsubscriber.OneClickAsync(options, CancellationToken.None));
                    row.StatusText = _localizer[oneClick.Done ? "cleanup.unsubscribe.done" : "cleanup.unsubscribe.failed"];
                    break;
                case UnsubscribeWay.Mail:
                    // An email goes out in the user's name: always said and confirmed first.
                    if (!await _feedback.ConfirmAsync(_localizer["cleanup.unsubscribe.title"], _localizer.Format("cleanup.unsubscribe.mail", ("address", options.MailTo ?? string.Empty), ("account", SelectedAccount.EmailAddress)), _localizer["cleanup.unsubscribe.send"], destructive: false))
                    {
                        return;
                    }

                    row.StatusText = _localizer["cleanup.sender.queued"];
                    var account = SelectedAccount;
                    var mail = await Task.Run(() => _unsubscriber.SendMailAsync(account, options, _localizer["cleanup.unsubscribe.subject"], CancellationToken.None));
                    row.StatusText = _localizer[mail.Done ? "cleanup.unsubscribe.sent" : "cleanup.unsubscribe.failed"];
                    break;
                case UnsubscribeWay.Web when options.Web is { } page:
                    if (await _feedback.ConfirmAsync(_localizer["cleanup.unsubscribe.title"], _localizer.Format("cleanup.unsubscribe.web", ("address", page.AbsoluteUri)), _localizer["reading.link.open"], destructive: false))
                    {
                        OpenWebRequested?.Invoke(this, page);
                        row.StatusText = _localizer["cleanup.unsubscribe.opened"];
                    }

                    break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            row.StatusText = _localizer["cleanup.unsubscribe.failed"];
        }
        finally
        {
            row.IsBusy = false;
        }
    }

    // ---- Old mail ----

    [ObservableProperty]
    public partial IReadOnlyList<CleanupChoice<FolderId?>> Folders { get; set; } = [];

    [ObservableProperty]
    public partial CleanupChoice<FolderId?>? SelectedFolder { get; set; }

    public IReadOnlyList<CleanupChoice<int>> Ages { get; }

    [ObservableProperty]
    public partial CleanupChoice<int> SelectedAge { get; set; }

    [ObservableProperty]
    public partial bool OnlyRead { get; set; }

    /// <summary>Starred messages are left alone (on by default).</summary>
    [ObservableProperty]
    public partial bool KeepStarred { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOldCount), nameof(OldCountText))]
    public partial int? OldCount { get; set; }

    public bool HasOldCount => OldCount is > 0;

    public string OldCountText => OldCount is { } count ? _localizer.Plural("cleanup.old.count", count) : string.Empty;

    partial void OnSelectedFolderChanged(CleanupChoice<FolderId?>? value)
    {
        OldCount = null;
        OnPropertyChanged(nameof(CanIncludeSubfolders));
    }

    /// <summary>The folder chosen counts with every folder below it (on by default).</summary>
    [ObservableProperty]
    public partial bool IncludeSubfolders { get; set; } = true;

    partial void OnIncludeSubfoldersChanged(bool value) => OldCount = null;

    /// <summary>The folder chosen has subfolders (the option is shown).</summary>
    public bool CanIncludeSubfolders => SelectedFolder?.Value is { } id && _received.FirstOrDefault(f => f.Id == id) is { } chosen
        && _received.Any(f => f.Id != id && FolderTree.IsWithin(f, chosen));

    private IReadOnlyList<FolderId> ChosenFolders() => SelectedFolder?.Value is not { } id
        ? _receivedFolders
        : IncludeSubfolders && _received.FirstOrDefault(f => f.Id == id) is { } chosen
            ? [.. _received.Where(f => FolderTree.IsWithin(f, chosen)).Select(f => f.Id)]
            : [id];

    partial void OnSelectedAgeChanged(CleanupChoice<int> value) => OldCount = null;

    partial void OnOnlyReadChanged(bool value) => OldCount = null;

    partial void OnKeepStarredChanged(bool value) => OldCount = null;

    private CleanupTarget OldTarget() => new(
        SelectedAccount.Id,
        ChosenFolders(),
        new MailSearch { Before = _time.GetLocalNow().AddMonths(-SelectedAge.Value), ReadOnly = OnlyRead, ExcludeFlagged = KeepStarred });

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task FindOldAsync() => OldCount = await CountAsync(OldTarget());

    [RelayCommand]
    private Task OldArchiveAsync() => OldActionAsync(CleanupAction.Archive);

    [RelayCommand]
    private Task OldTrashAsync() => OldActionAsync(CleanupAction.Trash);

    [RelayCommand]
    private Task OldMarkReadAsync() => OldActionAsync(CleanupAction.MarkRead);

    private async Task OldActionAsync(CleanupAction action)
    {
        if (!IsWorking && await RunAsync(OldTarget(), action, _localizer.Format("cleanup.what.old", ("age", SelectedAge.Label))) is not null)
        {
            OldCount = null;
        }
    }

    // ---- Large mail ----

    public IReadOnlyList<CleanupChoice<int>> Sizes { get; }

    [ObservableProperty]
    public partial CleanupChoice<int> SelectedSize { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLargeCount), nameof(LargeCountText))]
    public partial int? LargeCount { get; set; }

    public bool HasLargeCount => LargeCount is > 0;

    public string LargeCountText => LargeCount is { } count ? _localizer.Plural("cleanup.large.count", count) : string.Empty;

    partial void OnSelectedSizeChanged(CleanupChoice<int> value) => LargeCount = null;

    /// <summary>Starred messages are left alone by the large-mail clean-up (on by default), shown on its own tab.</summary>
    [ObservableProperty]
    public partial bool LargeKeepStarred { get; set; } = true;

    partial void OnLargeKeepStarredChanged(bool value) => LargeCount = null;

    private CleanupTarget LargeTarget() => new(SelectedAccount.Id, _receivedFolders, new MailSearch { LargerThan = SelectedSize.Value * 1024L * 1024, ExcludeFlagged = LargeKeepStarred });

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task FindLargeAsync() => LargeCount = await CountAsync(LargeTarget());

    [RelayCommand]
    private async Task LargeTrashAsync()
    {
        if (!IsWorking && await RunAsync(LargeTarget(), CleanupAction.Trash, SelectedSize.Label) is not null)
        {
            LargeCount = null;
            Quota = await _cleanup.GetQuotaAsync(SelectedAccount.Id, CancellationToken.None);
        }
    }

    [RelayCommand]
    private async Task TrashOneAsync(LargeRowViewModel? row)
    {
        if (row is null || row.IsGone || IsWorking)
        {
            return;
        }

        var result = await _cleanup.ApplyToAsync(SelectedAccount.Id, row.Item.FolderId, row.Item.UidValidity, [row.Item.Digest.Uid], CleanupAction.Trash, CancellationToken.None);
        if (result.MissingFolder || !result.Succeeded)
        {
            ResultText = result.MissingFolder ? _localizer["cleanup.missing.Trash"]
                : result.Stale ? _localizer["cleanup.stale"]
                : _localizer[$"cleanup.failed.{result.Status}"];
            return;
        }

        row.IsGone = true;
        ResultText = _localizer.Plural("cleanup.done.Trash", 1);
        await _afterChange();
    }

    // ---- The common path: count, confirm with that number, apply with progress ----

    private async Task<int?> CountAsync(CleanupTarget target)
    {
        var work = Begin(_localizer["cleanup.counting"]);
        try
        {
            var (status, total) = await Task.Run(() => _cleanup.CountAsync(target, work.Token), work.Token);
            if (target.AccountId != SelectedAccount.Id)
            {
                // Counted for the account left: nothing is asked or done on the one chosen since.
                return null;
            }

            if (status != SyncStatus.Success)
            {
                ResultText = _localizer[$"cleanup.failed.{status}"];
                return null;
            }

            ResultText = total == 0 ? _localizer["cleanup.nothing"] : string.Empty;
            return total;
        }
        catch (OperationCanceledException)
        {
            ResultText = target.AccountId == SelectedAccount.Id ? _localizer["cleanup.cancelled"] : string.Empty;
            return null;
        }
        finally
        {
            End(work);
        }
    }

    /// <summary>Counts, asks with the exact number, applies; the number of messages done, or null when nothing happened.</summary>
    private async Task<int?> RunAsync(CleanupTarget target, CleanupAction action, string what)
    {
        var count = await CountAsync(target);
        if (count is not > 0)
        {
            return null;
        }

        if (!await _feedback.ConfirmAsync(
                _localizer[$"cleanup.confirm.title.{action}"],
                _localizer.Format($"cleanup.confirm.{action}", ("count", _localizer.Plural("cleanup.messages", count.Value)), ("what", what)),
                _localizer[$"cleanup.confirm.button.{action}"],
                destructive: action == CleanupAction.Trash))
        {
            return null;
        }

        var work = Begin(_localizer.Format("cleanup.applying", ("done", "0"), ("total", count.Value.ToString("N0", _localizer.Culture))));
        int? done = null;
        try
        {
            var progress = new Progress<int>(n => WorkText = _localizer.Format("cleanup.applying", ("done", n.ToString("N0", _localizer.Culture)), ("total", count.Value.ToString("N0", _localizer.Culture))));
            var result = await Task.Run(() => _cleanup.ApplyAsync(target, action, progress, work.Token), work.Token);
            if (result.MissingFolder)
            {
                ResultText = _localizer[$"cleanup.missing.{action}"];
            }
            else
            {
                ResultText = result.Succeeded
                    ? _localizer.Plural($"cleanup.done.{action}", result.Done)
                    : _localizer.Format("cleanup.partial", ("done", result.Done.ToString("N0", _localizer.Culture)), ("reason", _localizer[$"cleanup.failed.{result.Status}"]));
                done = result.Done;
            }
        }
        catch (OperationCanceledException)
        {
            ResultText = _localizer["cleanup.cancelled.partway"];
        }
        finally
        {
            End(work);
        }

        // What was done (all of it, or part of it before Cancel) shows in the mailbox.
        await _afterChange();
        return done;
    }

    private CancellationTokenSource Begin(string text)
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        IsWorking = true;
        WorkText = text;
        ResultText = string.Empty;
        return _work;
    }

    /// <summary>The work started with <paramref name="work"/> is over; a newer one keeps the working state.</summary>
    private void End(CancellationTokenSource work)
    {
        work.Dispose();
        if (!ReferenceEquals(_work, work))
        {
            return;
        }

        _work = null;
        IsWorking = false;
        WorkText = string.Empty;
    }

    [RelayCommand]
    private void Close()
    {
        _work?.Cancel();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _work?.Cancel();
        _work = null;
        _loading?.Cancel();
        _loading = null;
    }
}
