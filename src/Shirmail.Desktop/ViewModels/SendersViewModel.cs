// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A blocked or allowed sender in the list: the address or domain, what it covers, since when.</summary>
public sealed class SenderRuleItemViewModel(SenderRule rule, Localizer localizer)
{
    public SenderRule Rule { get; } = rule;

    public string Pattern => Rule.Pattern;

    /// <summary>"Whole domain, since Oct 31" or "Address, since Oct 31".</summary>
    public string Detail { get; } = localizer.Format(
        rule.IsDomain ? "senders.detail.domain" : "senders.detail.address",
        ("date", rule.AddedAt.ToLocalTime().ToString("d", localizer.Culture)));

    public string MoveLabel { get; } = localizer[rule.Kind == SenderListKind.Blocked ? "senders.moveToAllowed" : "senders.moveToBlocked"];

    public string AccessibleName { get; } = DisplayText.List(localizer, rule.Pattern, localizer.Format(
        rule.IsDomain ? "senders.detail.domain" : "senders.detail.address",
        ("date", rule.AddedAt.ToLocalTime().ToString("d", localizer.Culture))));
}

/// <summary>
/// The "Blocked and allowed senders" page: the two lists, searched, added to (an address or a whole domain),
/// moved from one to the other and emptied. After each change the mail is sorted again.
/// </summary>
public sealed partial class SendersViewModel : ObservableObject, IOverlayPage
{
    void IOverlayPage.RequestClose() => Close();

    private readonly SenderLists _senders;
    private readonly Localizer _localizer;
    private readonly Func<Task> _afterChange;
    private IReadOnlyList<SenderRule> _all = [];

    public SendersViewModel(SenderLists senders, Localizer localizer, Func<Task> afterChange)
    {
        _senders = senders;
        _localizer = localizer;
        _afterChange = afterChange;
    }

    public event EventHandler? CloseRequested;

    public ObservableCollection<SenderRuleItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlockedShown), nameof(IsAllowedShown), nameof(ListHint), nameof(EmptyText))]
    public partial SenderListKind Shown { get; set; }

    public bool IsBlockedShown => Shown == SenderListKind.Blocked;

    public bool IsAllowedShown => Shown == SenderListKind.Allowed;

    public string BlockedTabText => _localizer.Format("senders.tab.blocked", ("count", _all.Count(r => r.Kind == SenderListKind.Blocked)));

    public string AllowedTabText => _localizer.Format("senders.tab.allowed", ("count", _all.Count(r => r.Kind == SenderListKind.Allowed)));

    /// <summary>What the list shown does with mail.</summary>
    public string ListHint => _localizer[IsBlockedShown ? "senders.hint.blocked" : "senders.hint.allowed"];

    public string EmptyText => _localizer[IsBlockedShown ? "senders.empty.blocked" : "senders.empty.allowed"];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPattern { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    public bool IsEmpty => Items.Count == 0 && string.IsNullOrWhiteSpace(SearchText);

    public bool HasNoMatch => Items.Count == 0 && !string.IsNullOrWhiteSpace(SearchText);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        _all = await _senders.ListAsync(cancellationToken);
        Filter();
        OnPropertyChanged(nameof(BlockedTabText));
        OnPropertyChanged(nameof(AllowedTabText));
    }

    private void Filter()
    {
        var search = SearchText.Trim();
        var shown = _all.Where(r => r.Kind == Shown && (search.Length == 0 || r.Pattern.Contains(search, StringComparison.OrdinalIgnoreCase))).ToList();

        // Rows still listed keep their instance (selection and focus stay while typing or after a change).
        ListMerge.Apply(Items, shown, i => i.Rule.Id, r => r.Id, r => new SenderRuleItemViewModel(r, _localizer), (item, rule) => item.Rule == rule);

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasNoMatch));
    }

    partial void OnShownChanged(SenderListKind value)
    {
        ErrorText = string.Empty;
        Filter();
    }

    partial void OnSearchTextChanged(string value) => Filter();

    partial void OnNewPatternChanged(string value) => ErrorText = string.Empty;

    [RelayCommand]
    private void ShowBlocked() => Shown = SenderListKind.Blocked;

    [RelayCommand]
    private void ShowAllowed() => Shown = SenderListKind.Allowed;

    /// <summary>Adds an address or a domain to the list shown (moving it from the other list if it was there).</summary>
    [RelayCommand]
    private async Task AddAsync()
    {
        var result = await _senders.AddAsync(NewPattern, Shown, CancellationToken.None);
        if (result.Problem != SenderRuleProblem.None)
        {
            ErrorText = _localizer["senders.error.invalid"];
            return;
        }

        NewPattern = string.Empty;
        SearchText = string.Empty;
        await ChangedAsync();
    }

    [RelayCommand]
    private async Task MoveAsync(SenderRuleItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        await _senders.MoveAsync(item.Rule, item.Rule.Kind == SenderListKind.Blocked ? SenderListKind.Allowed : SenderListKind.Blocked, CancellationToken.None);
        await ChangedAsync();
    }

    [RelayCommand]
    private async Task RemoveAsync(SenderRuleItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        await _senders.RemoveAsync(item.Rule.Id, CancellationToken.None);
        await ChangedAsync();
    }

    private async Task ChangedAsync()
    {
        await LoadAsync(CancellationToken.None);
        await _afterChange();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
