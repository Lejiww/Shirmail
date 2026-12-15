// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A rule in the list: its name and what it does, in words.</summary>
public sealed partial class RuleItemViewModel(MailRule rule, string summary) : ObservableObject
{
    public MailRule Rule { get; } = rule;

    public string Name => Rule.Name;

    public string Summary { get; } = summary;

    public bool Enabled => Rule.Enabled;

    public bool UsesScripts => Rule.UsesScripts;

    public bool Sends => Rule.Sends;
}

/// <summary>A message a rule being tried matches.</summary>
public sealed record RuleTestItem(string Subject, string Sender, string When);

/// <summary>
/// The "Rules" page of an account: "always do this" for new inbox mail. A rule has any number of conditions, in
/// groups that combine them (all, any, none) and nest, and a list of actions done in order; scripts can decide
/// and act. Rules can be reordered, switched off, tried on the inbox, applied to the messages already there, and
/// their journal says what they did.
/// </summary>
public sealed partial class RulesViewModel : ObservableObject, IOverlayPage
{
    /// <summary>How many of the messages a rule matches are listed by "Test".</summary>
    public const int TestListed = 50;

    void IOverlayPage.RequestClose() => Close();

    private readonly MailRules _rules;
    private readonly MailboxCleanup _cleanup;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;
    private readonly Account _account;
    private readonly Func<Task> _afterChange;
    private bool _loading;

    public RulesViewModel(MailRules rules, MailboxCleanup cleanup, IShellFeedback feedback, Localizer localizer, Account account, IReadOnlyList<MailFolder> folders, Func<Task> afterChange, IReadOnlyList<MessageTemplate>? templates = null)
    {
        _rules = rules;
        _cleanup = cleanup;
        _feedback = feedback;
        _localizer = localizer;
        _account = account;
        _afterChange = afterChange;
        _folders = [.. folders];
        var labels = FolderLayout.FullLabels(folders, localizer);
        Folders = [.. folders.Where(f => f.IsSelectable && f.Role is not (SpecialFolder.Inbox or SpecialFolder.Drafts or SpecialFolder.Sent))
            .Select(f => new CleanupChoice<FolderId>(f.Id, labels[f.Id]))];
        Choices = new RuleChoices(localizer, Folders, templates ?? [], rules.CanRunScripts, rules.CanSend)
        {
            CreateFolder = feedback.CanCreateFolder ? CreateFolderAsync : null,
        };
        _root = NewRoot(RuleGroup.Empty);
    }

    public event EventHandler? CloseRequested;

    public string AccountText => _account.EmailAddress;

    public RuleChoices Choices { get; }

    public ObservableCollection<RuleItemViewModel> Items { get; } = [];

    /// <summary>Where a rule can move mail; a folder created from the editor joins it.</summary>
    public ObservableCollection<CleanupChoice<FolderId>> Folders { get; }

    private readonly List<MailFolder> _folders;

    /// <summary>"New folder…" next to a rule's folder: the folder is created on the server and listed here.</summary>
    private async Task<CleanupChoice<FolderId>?> CreateFolderAsync()
    {
        if (await _feedback.CreateFolderAsync(_account.Id) is not { } created)
        {
            return null;
        }

        _folders.Add(created);
        var choice = new CleanupChoice<FolderId>(created.Id, FolderLayout.FullLabels(_folders, _localizer)[created.Id]);
        Folders.Add(choice);
        return choice;
    }

    /// <summary>The actions offered (scripts and sending only when they are available).</summary>
    public IReadOnlyList<CleanupChoice<RuleAction>> Actions => Choices.Actions;

    public bool CanRunScripts => _rules.CanRunScripts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(ShowsEditor))]
    public partial RuleItemViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(EditorTitle), nameof(ShowsEditor))]
    public partial bool IsNew { get; set; }

    public bool IsEditing => IsNew || SelectedItem is not null;

    public bool ShowsEditor => IsEditing && !IsJournalShown;

    public bool IsEmpty => Items.Count == 0 && !IsNew;

    public string EditorTitle => _localizer[IsNew ? "rules.new" : "rules.edit"];

    [ObservableProperty]
    public partial string EditName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool EditEnabled { get; set; } = true;

    private RuleGroupViewModel _root;

    /// <summary>The conditions of the rule shown: the group at the top, and the groups inside it.</summary>
    public RuleGroupViewModel Root
    {
        get => _root;
        private set => SetProperty(ref _root, value);
    }

    public ObservableCollection<RuleStepViewModel> Steps { get; } = [];

    /// <summary>The rule sends mail on its own (forward, answer): the editor shows its safeguards.</summary>
    public bool SendsMail => Steps.Any(s => s.Sends);

    /// <summary>The rule has no condition: it acts on every new message.</summary>
    public bool MatchesEverything => Root.IsEmpty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public ObservableCollection<RuleTestItem> TestResults { get; } = [];

    [ObservableProperty]
    public partial bool HasTestResults { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEditor))]
    public partial bool IsJournalShown { get; private set; }

    public ObservableCollection<RuleLogItemViewModel> Journal { get; } = [];

    [ObservableProperty]
    public partial bool IsJournalEmpty { get; private set; }

    [ObservableProperty]
    public partial bool IsScriptHelpShown { get; set; }

    public async Task LoadAsync(CancellationToken cancellationToken, long? select = null)
    {
        var rules = await _rules.ListAsync(_account.Id, cancellationToken);
        // Rows kept as they are when their rule did not change: the list keeps its selection and scroll position.
        ListMerge.Apply(Items, rules, i => i.Rule.Id, r => r.Id, r => new RuleItemViewModel(r, Describe(r)), (item, rule) => item.Rule.Same(rule));

        var selected = select is { } id ? Items.FirstOrDefault(i => i.Rule.Id == id) : SelectedItem is { } shown ? Items.FirstOrDefault(i => i.Rule.Id == shown.Rule.Id) ?? Items.FirstOrDefault() : Items.FirstOrDefault();
        if (selected is not null && ReferenceEquals(selected, SelectedItem))
        {
            // The same row stays selected: the form shows the rule as it was saved (trimmed).
            OnSelectedItemChanged(selected);
        }

        SelectedItem = selected;
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>"Subject contains “invoice” and 2 more: move to Invoices, star, stop".</summary>
    private string Describe(MailRule rule)
    {
        var conditions = rule.Conditions.AllConditions.ToList();
        var when = conditions.Count == 0
            ? _localizer["rules.summary.always"]
            : conditions.Count == 1
                ? DescribeCondition(conditions[0])
                : _localizer.Plural("rules.summary.more", conditions.Count - 1, ("first", DescribeCondition(conditions[0])));
        var then = DisplayText.List(_localizer, rule.Actions.Select(DescribeStep));
        return _localizer.Format("rules.summary", ("conditions", when), ("actions", then));
    }

    private string DescribeCondition(RuleCondition condition)
    {
        var field = _localizer[$"rules.field.{condition.Field}"];
        var op = _localizer[$"rules.operator.{condition.Operator}"];
        return condition switch
        {
            { Field: RuleField.Script } => _localizer["rules.summary.script"],
            { Field: RuleField.Header } => _localizer.Format("rules.summary.condition", ("field", condition.Name ?? field), ("operator", op), ("value", condition.Value)),
            _ when RuleCondition.IsYesNo(condition.Field) => _localizer.Format("rules.summary.yesNo", ("field", field), ("operator", op)),
            _ when !condition.NeedsValue => _localizer.Format("rules.summary.bare", ("field", field), ("operator", op)),
            _ => _localizer.Format("rules.summary.condition", ("field", field), ("operator", op), ("value", DisplayText.Shorten(_localizer, condition.Value, 40))),
        };
    }

    private string DescribeStep(RuleStep step) => step.Action == RuleAction.Move && Folders.FirstOrDefault(f => f.Value == step.Folder) is { } folder
        ? _localizer.Format("rules.action.moveTo", ("folder", folder.Label))
        : _localizer[$"rules.action.{step.Action}.short"];

    partial void OnSelectedItemChanged(RuleItemViewModel? value)
    {
        if (value is null)
        {
            return;
        }

        IsNew = false;
        IsJournalShown = false;
        Fill(value.Rule);
    }

    private void Fill(MailRule rule)
    {
        _loading = true;
        EditName = rule.Name;
        EditEnabled = rule.Enabled;
        Root = NewRoot(rule.Conditions);
        Steps.Clear();
        foreach (var step in rule.Actions)
        {
            Steps.Add(NewStep(step));
        }

        ClearFeedback();
        _loading = false;
        EditorChanged();
    }

    private RuleGroupViewModel NewRoot(RuleGroup group) => new(Choices, group, 0, null, EditorChanged);

    private RuleStepViewModel NewStep(RuleStep step) => new(Choices, step, MoveStep, s => Steps.Remove(s), EditorChanged);

    /// <summary>The form changed: what depends on it is told, and an old error or test no longer stands.</summary>
    private void EditorChanged()
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            Steps[i].IsFirst = i == 0;
            Steps[i].IsLast = i == Steps.Count - 1;
        }

        OnPropertyChanged(nameof(SendsMail));
        OnPropertyChanged(nameof(MatchesEverything));
        if (!_loading)
        {
            ClearFeedback();
        }
    }

    private void ClearFeedback()
    {
        ErrorText = string.Empty;
        TestResults.Clear();
        HasTestResults = false;
    }

    private void MoveStep(RuleStepViewModel step, int offset)
    {
        var index = Steps.IndexOf(step);
        var target = index + offset;
        if (index >= 0 && target >= 0 && target < Steps.Count)
        {
            Steps.Move(index, target);
            EditorChanged();
        }
    }

    [RelayCommand]
    private void AddStep()
    {
        Steps.Add(NewStep(new RuleStep(Steps.Count == 0 ? RuleAction.Move : RuleAction.MarkRead)));
        EditorChanged();
    }

    /// <summary>
    /// Leaves the rule or the journal shown for the list of rules (the Back of a narrow screen, where they are
    /// pages of their own); false when the list is already what is shown.
    /// </summary>
    public bool LeaveDetail()
    {
        if (IsJournalShown)
        {
            IsJournalShown = false;
            return true;
        }

        if (!IsEditing)
        {
            return false;
        }

        SelectedItem = null;
        IsNew = false;
        ClearFeedback();
        OnPropertyChanged(nameof(IsEmpty));
        return true;
    }

    [RelayCommand]
    private void New() => StartNew(RuleField.From, string.Empty, string.Empty);

    /// <summary>A new rule already filled (from a message: its sender).</summary>
    public void StartNew(RuleField field, string text, string name)
    {
        SelectedItem = null;
        IsNew = true;
        IsJournalShown = false;
        Fill(new MailRule(0, _account.Id, name, RuleGroup.Of(RuleMatch.All, new RuleCondition(field, RuleOperator.Contains, text)), [new RuleStep(RuleAction.Move)], true, 0));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>A copy of the rule shown, as a new rule to change.</summary>
    [RelayCommand]
    private void Duplicate()
    {
        var copy = Current() with { Id = 0, Name = _localizer.Format("rules.copyName", ("name", EditName.Trim())) };
        SelectedItem = null;
        IsNew = true;
        Fill(copy);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private MailRule Current() => (IsNew || SelectedItem is null
            ? new MailRule(0, _account.Id, string.Empty, RuleGroup.Empty, [], true, 0)
            : SelectedItem.Rule)
        with
        {
            Name = EditName,
            Conditions = Root.ToModel(),
            Actions = [.. Steps.Select(s => s.ToModel())],
            Enabled = EditEnabled,
        };

    /// <summary>The problem in words; for a script that does not compile, the engine's message too.</summary>
    private string ProblemText(RuleProblem problem, MailRule rule)
    {
        var text = _localizer[$"rules.problem.{problem}"];
        if (problem != RuleProblem.ScriptInvalid)
        {
            return text;
        }

        var scripts = rule.Conditions.AllConditions.Where(c => c.Field == RuleField.Script).Select(c => c.Value)
            .Concat(rule.Actions.Where(a => a.Action == RuleAction.RunScript).Select(a => a.Value));
        return scripts.Select(_rules.CheckScript).FirstOrDefault(m => m is not null) is { } detail ? $"{text} {detail}" : text;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var rule = Current();
        if (_rules.Validate(rule) is not RuleProblem.None and var problem)
        {
            ErrorText = ProblemText(problem, rule);
            return;
        }

        // Sending mail without the user is a decision of its own: asked once, when the rule starts sending.
        var sentBefore = !IsNew && SelectedItem is { } item && item.Rule.Sends;
        if (rule.Sends && !sentBefore && !await _feedback.ConfirmAsync(
                _localizer["rules.sends.title"], _localizer.Format("rules.sends.message", ("limit", RuleMail.MaxPerHour)), _localizer["rules.sends.confirm"], destructive: false))
        {
            return;
        }

        var (saveProblem, saved) = await _rules.SaveAsync(rule, CancellationToken.None);
        if (saveProblem != RuleProblem.None)
        {
            ErrorText = ProblemText(saveProblem, rule);
            return;
        }

        IsNew = false;
        await LoadAsync(CancellationToken.None, saved!.Id);
        StatusText = _localizer["rules.saved"];
    }

    [RelayCommand]
    private async Task ToggleAsync(RuleItemViewModel? item)
    {
        if (item is null || _loading)
        {
            return;
        }

        await _rules.SaveAsync(item.Rule with { Enabled = !item.Rule.Enabled }, CancellationToken.None);
        await LoadAsync(CancellationToken.None, item.Rule.Id);
    }

    [RelayCommand]
    private Task MoveUpAsync(RuleItemViewModel? item) => MoveRuleAsync(item, -1);

    [RelayCommand]
    private Task MoveDownAsync(RuleItemViewModel? item) => MoveRuleAsync(item, 1);

    private async Task MoveRuleAsync(RuleItemViewModel? item, int offset)
    {
        if (item is not null && await _rules.MoveAsync(_account.Id, item.Rule.Id, offset, CancellationToken.None))
        {
            await LoadAsync(CancellationToken.None, SelectedItem?.Rule.Id ?? item.Rule.Id);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (SelectedItem is not { } item || !await _feedback.ConfirmAsync(
                _localizer["rules.delete.title"], _localizer.Format("rules.delete.message", ("name", item.Name)), _localizer["rules.delete.confirm"], destructive: true))
        {
            return;
        }

        await _rules.DeleteAsync(item.Rule.Id, CancellationToken.None);
        SelectedItem = null;
        await LoadAsync(CancellationToken.None);
    }

    /// <summary>The rule as it is written (saved or not), tried on the inbox: the messages it matches, without doing anything.</summary>
    [RelayCommand]
    private async Task TestAsync()
    {
        var rule = Current();
        if (_rules.ValidateCriteria(rule) is not RuleProblem.None and var problem)
        {
            ErrorText = ProblemText(problem, rule);
            return;
        }

        ClearFeedback();
        StatusText = _localizer["rules.test.running"];
        var matches = await Task.Run(() => _rules.PreviewAsync(rule, CancellationToken.None));
        foreach (var match in matches.Take(TestListed))
        {
            var message = match.Message;
            TestResults.Add(new RuleTestItem(
                string.IsNullOrWhiteSpace(message.Subject) ? _localizer["message.subject.empty"] : message.Subject,
                message.From?.Label ?? _localizer["message.sender.unknown"],
                Services.DisplayFormat.FullDate(message.Date, _localizer)));
        }

        HasTestResults = TestResults.Count > 0;
        StatusText = matches.Count == 0
            ? _localizer["rules.test.none"]
            : _localizer.Plural("rules.test.found", matches.Count, ("window", MailRules.ExistingWindow.ToString("N0", _localizer.Culture)));
    }

    /// <summary>
    /// The rule shown, applied now to the messages already in the inbox (counted and confirmed first): on the server
    /// for a simple rule, else to the messages of the inbox on this computer. Nothing is sent and no notification
    /// is shown for them.
    /// </summary>
    [RelayCommand]
    private async Task ApplyNowAsync()
    {
        var rule = Current();
        if (_rules.ValidateCriteria(rule) is not RuleProblem.None and var problem)
        {
            ErrorText = ProblemText(problem, rule);
            return;
        }

        ClearFeedback();
        if (await _rules.ExistingTargetAsync(rule, CancellationToken.None) is { } target)
        {
            await ApplyOnServerAsync(rule, target);
            return;
        }

        StatusText = _localizer["cleanup.counting"];
        var matches = await Task.Run(() => _rules.PreviewAsync(rule, CancellationToken.None));
        if (matches.Count == 0)
        {
            StatusText = _localizer["cleanup.nothing"];
            return;
        }

        if (!await ConfirmApplyAsync(rule, matches.Count))
        {
            StatusText = string.Empty;
            return;
        }

        var done = await Task.Run(() => _rules.ApplyToExistingAsync(rule, matches, CancellationToken.None));
        StatusText = _localizer.Plural("rules.applied", done);
        await _afterChange();
    }

    private async Task ApplyOnServerAsync(MailRule rule, CleanupTarget target)
    {
        StatusText = _localizer["cleanup.counting"];
        var (status, count) = await Task.Run(() => _cleanup.CountAsync(target, CancellationToken.None));
        if (status != SyncStatus.Success || count == 0)
        {
            StatusText = status == SyncStatus.Success ? _localizer["cleanup.nothing"] : _localizer[$"cleanup.failed.{status}"];
            return;
        }

        if (!await ConfirmApplyAsync(rule, count))
        {
            StatusText = string.Empty;
            return;
        }

        var action = rule.ToCleanup()!.Value;
        var progress = new Progress<int>(n => StatusText = _localizer.Format("cleanup.applying", ("done", n.ToString("N0", _localizer.Culture)), ("total", count.ToString("N0", _localizer.Culture))));
        var result = await Task.Run(() => _cleanup.ApplyAsync(target, action, progress, CancellationToken.None));
        StatusText = result.MissingFolder ? _localizer["rules.problem.FolderMissing"] : _localizer.Plural("rules.applied", result.Done);
        await _afterChange();
    }

    private Task<bool> ConfirmApplyAsync(MailRule rule, int count)
    {
        var message = _localizer.Format("rules.apply.message", ("count", _localizer.Plural("cleanup.messages", count)), ("rule", Describe(rule)));
        if (rule.Sends || rule.Actions.Any(a => a.Action is RuleAction.Notify or RuleAction.Silence))
        {
            message += " " + _localizer["rules.apply.newOnly"];
        }

        return _feedback.ConfirmAsync(_localizer["rules.apply.title"], message, _localizer["rules.apply.confirm"], destructive: rule.Actions.Any(a => a.Action is RuleAction.Trash or RuleAction.Spam));
    }

    /// <summary>The journal of the rules: what they did lately, and what their scripts said.</summary>
    [RelayCommand]
    private async Task ShowJournalAsync()
    {
        var entries = await _rules.ListJournalAsync(_account.Id, CancellationToken.None);
        Journal.Clear();
        foreach (var entry in entries)
        {
            Journal.Add(new RuleLogItemViewModel(entry, _localizer));
        }

        IsJournalEmpty = Journal.Count == 0;
        IsJournalShown = true;
    }

    [RelayCommand]
    private void HideJournal() => IsJournalShown = false;

    [RelayCommand]
    private async Task ClearJournalAsync()
    {
        if (!await _feedback.ConfirmAsync(_localizer["rules.journal.clear.title"], _localizer["rules.journal.clear.message"], _localizer["rules.journal.clear.confirm"], destructive: true))
        {
            return;
        }

        await _rules.ClearJournalAsync(_account.Id, CancellationToken.None);
        Journal.Clear();
        IsJournalEmpty = true;
    }

    [RelayCommand]
    private void ToggleScriptHelp() => IsScriptHelpShown = !IsScriptHelpShown;

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
