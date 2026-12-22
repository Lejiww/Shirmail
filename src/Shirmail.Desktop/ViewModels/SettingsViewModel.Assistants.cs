// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Application.Preferences;
using Shirmail.Mcp;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A choice of the access given to assistants, with its explanation.</summary>
public sealed record AssistantAccessOption(AssistantAccess Value, string Label, string Text)
{
    public override string ToString() => Label;
}

/// <summary>A choice of what assistants may do with one account: the general access, less, or nothing.</summary>
public sealed record AssistantAccountOption(bool Follows, AssistantAccess? Access, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One account in the Assistants section, with the access chosen for it.</summary>
public sealed partial class AssistantAccountRow(Guid account, string address, IReadOnlyList<AssistantAccountOption> options, AssistantAccountOption selected, Action<AssistantAccountRow> changed) : ObservableObject
{
    public Guid Account { get; } = account;

    public string Address { get; } = address;

    public IReadOnlyList<AssistantAccountOption> Options { get; } = options;

    [ObservableProperty]
    public partial AssistantAccountOption? Selected { get; set; } = selected;

    partial void OnSelectedChanged(AssistantAccountOption? value)
    {
        if (value is not null)
        {
            changed(this);
        }
    }
}

/// <summary>One call of an assistant as the settings list it.</summary>
public sealed record AssistantActivityRow(string Time, string Tool, string Outcome, bool IsRefused);

/// <summary>
/// The Assistants section: whether AI assistants may use Shirmail through MCP, what they may do, whether sending
/// waits for the user's approval, how to connect one (the command and a configuration to copy), and what the
/// assistants did lately.
/// </summary>
public sealed partial class SettingsViewModel
{
    private AssistantActivity? _activity;

    /// <summary>The command an assistant starts (the program of this copy of Shirmail); empty when unknown.</summary>
    public string AssistantProgram { get; init; } = string.Empty;

    /// <summary>The calls of the assistants, shown while the settings are open.</summary>
    public AssistantActivity? AssistantActivity
    {
        get => _activity;
        set
        {
            if (_activity is not null)
            {
                _activity.Changed -= OnAssistantActivityChanged;
            }

            _activity = value;
            if (value is not null)
            {
                value.Changed += OnAssistantActivityChanged;
            }

            RefreshAssistantActivity();
        }
    }

    public IReadOnlyList<AssistantAccessOption> AssistantAccessOptions { get; private set; } = [];

    [ObservableProperty]
    public partial bool AssistantsEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AssistantAccessText), nameof(ShowsAssistantConfirm))]
    public partial AssistantAccessOption? SelectedAssistantAccess { get; set; }

    [ObservableProperty]
    public partial bool AssistantConfirmsSending { get; set; }

    /// <summary>The accounts, each with what assistants may do with it (shown with several accounts).</summary>
    public ObservableCollection<AssistantAccountRow> AssistantAccounts { get; } = [];

    public bool HasAssistantAccounts => AssistantAccounts.Count > 1 || (AssistantAccounts.Count == 1 && Preferences.AssistantAccountLimits.Count > 0);

    public string AssistantAccessText => SelectedAssistantAccess?.Text ?? string.Empty;

    /// <summary>Sending is possible only with the full access: the approval option is shown then.</summary>
    public bool ShowsAssistantConfirm => SelectedAssistantAccess?.Value == AssistantAccess.Full;

    /// <summary>The command line to give an assistant.</summary>
    public string AssistantCommandText => AssistantProgram.Length == 0 ? string.Empty
        : (AssistantProgram.Contains(' ', StringComparison.Ordinal) ? $"\"{AssistantProgram}\"" : AssistantProgram) + " mcp";

    /// <summary>The configuration most assistants read (an "mcpServers" entry), ready to paste.</summary>
    public string AssistantConfigText => AssistantProgram.Length == 0 ? string.Empty : new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            ["shirmail"] = new JsonObject { ["command"] = AssistantProgram, ["args"] = new JsonArray("mcp") },
        },
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    public ObservableCollection<AssistantActivityRow> AssistantActivityRows { get; } = [];

    [ObservableProperty]
    public partial string AssistantStatusText { get; private set; } = string.Empty;

    public bool HasAssistantActivity => AssistantActivityRows.Count > 0;

    private void LoadAssistants()
    {
        AssistantAccessOptions = [.. Enum.GetValues<AssistantAccess>().Select(a => new AssistantAccessOption(a, _localizer[$"settings.assistants.access.{a}"], _localizer[$"settings.assistants.access.{a}.text"]))];
        OnPropertyChanged(nameof(AssistantAccessOptions));
        AssistantsEnabled = Preferences.AssistantsEnabled;
        SelectedAssistantAccess = AssistantAccessOptions.First(o => o.Value == Preferences.AssistantAccess);
        AssistantConfirmsSending = Preferences.AssistantConfirmsSending;
        RefreshAssistantActivity();
    }

    private void StopAssistants() => AssistantActivity = null;

    partial void OnAssistantsEnabledChanged(bool value)
    {
        Update(p => p with { AssistantsEnabled = value });
        RefreshAssistantActivity();
    }

    partial void OnSelectedAssistantAccessChanged(AssistantAccessOption? value)
    {
        if (value is not null)
        {
            Update(p => p with { AssistantAccess = value.Value });
            RefreshAssistantAccounts();
        }
    }

    partial void OnAccountsSectionChanged(AccountsSettingsViewModel? oldValue, AccountsSettingsViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.ItemsLoaded -= OnAccountsLoaded;
        }

        if (newValue is not null)
        {
            newValue.ItemsLoaded += OnAccountsLoaded;
        }

        OnAccountsLoaded(newValue, EventArgs.Empty);
    }

    private void OnAccountsLoaded(object? sender, EventArgs e)
    {
        RefreshAssistantAccounts();
        RefreshNotificationScopes();
        OnPropertyChanged(nameof(HasAccountsSection));
    }

    /// <summary>The choices of an account: the general access, each access below it, and none.</summary>
    private void RefreshAssistantAccounts()
    {
        var general = Preferences.AssistantAccess;
        var options = new List<AssistantAccountOption> { new(true, general, _localizer["settings.assistants.account.same"]) };
        options.AddRange(Enum.GetValues<AssistantAccess>().Where(a => a < general).OrderByDescending(a => a)
            .Select(a => new AssistantAccountOption(false, a, _localizer[$"settings.assistants.access.{a}"])));
        options.Add(new AssistantAccountOption(false, null, _localizer["settings.assistants.account.none"]));

        AssistantAccounts.Clear();
        foreach (var item in AccountsSection?.Items ?? [])
        {
            var limit = Preferences.AssistantAccountLimits.FirstOrDefault(l => l.Account == item.Account.Id.Value);
            var selected = limit is null ? options[0] : options.FirstOrDefault(o => !o.Follows && o.Access == limit.Access) ?? options[0];
            AssistantAccounts.Add(new AssistantAccountRow(item.Account.Id.Value, item.Account.EmailAddress, options, selected, OnAssistantAccountChosen));
        }

        OnPropertyChanged(nameof(HasAssistantAccounts));
    }

    private void OnAssistantAccountChosen(AssistantAccountRow row)
    {
        if (row.Selected is not { } choice)
        {
            return;
        }

        var limits = Preferences.AssistantAccountLimits.Where(l => l.Account != row.Account).ToList();
        if (!choice.Follows)
        {
            limits.Add(new AssistantAccountLimit(row.Account, choice.Access));
        }

        Update(p => p with { AssistantAccountLimits = limits });
    }

    partial void OnAssistantConfirmsSendingChanged(bool value) => Update(p => p with { AssistantConfirmsSending = value });

    private void OnAssistantActivityChanged(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(RefreshAssistantActivity);

    private void RefreshAssistantActivity()
    {
        AssistantActivityRows.Clear();
        foreach (var entry in _activity?.Entries ?? [])
        {
            AssistantActivityRows.Add(new AssistantActivityRow(
                entry.At.ToString("t", _localizer.Culture),
                entry.Tool,
                _localizer[$"settings.assistants.outcome.{entry.Outcome}"],
                entry.Outcome != ActivityOutcome.Done));
        }

        var connections = _activity?.Connections ?? 0;
        AssistantStatusText = !AssistantsEnabled
            ? _localizer["settings.assistants.status.Off"]
            : connections == 0 ? _localizer["settings.assistants.status.Waiting"] : _localizer.Plural("settings.assistants.status.Connected", connections);
        OnPropertyChanged(nameof(HasAssistantActivity));
    }

    private void RefreshAssistantTexts()
    {
        var selected = SelectedAssistantAccess?.Value ?? Preferences.AssistantAccess;
        var loading = _loading;
        _loading = true;
        AssistantAccessOptions = [.. Enum.GetValues<AssistantAccess>().Select(a => new AssistantAccessOption(a, _localizer[$"settings.assistants.access.{a}"], _localizer[$"settings.assistants.access.{a}.text"]))];
        OnPropertyChanged(nameof(AssistantAccessOptions));
        SelectedAssistantAccess = AssistantAccessOptions.First(o => o.Value == selected);
        _loading = loading;
        RefreshAssistantActivity();
    }
}
