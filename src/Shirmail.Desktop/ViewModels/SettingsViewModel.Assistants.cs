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
        }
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
