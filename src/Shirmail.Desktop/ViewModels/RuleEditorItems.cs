// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The choices the rule editor offers, translated once for the page.</summary>
public sealed class RuleChoices
{
    /// <summary>The groups nest this deep at most (the root is level 0).</summary>
    public const int MaxDepth = 4;

    public RuleChoices(Localizer localizer, IReadOnlyList<CleanupChoice<FolderId>> folders, IReadOnlyList<MessageTemplate> templates, bool scripts, bool sending)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        Localizer = localizer;
        Fields = [.. Enum.GetValues<RuleField>().Where(f => scripts || f != RuleField.Script).Select(f => new CleanupChoice<RuleField>(f, localizer[$"rules.field.{f}"]))];
        Operators = Enum.GetValues<RuleOperator>().ToDictionary(o => o, o => new CleanupChoice<RuleOperator>(o, localizer[$"rules.operator.{o}"]));
        Matches = [.. Enum.GetValues<RuleMatch>().Select(m => new CleanupChoice<RuleMatch>(m, localizer[$"rules.match.{m}"]))];
        Actions = [.. Enum.GetValues<RuleAction>()
            .Where(a => (scripts || a != RuleAction.RunScript) && (sending || a is not (RuleAction.Forward or RuleAction.ReplyWithTemplate)))
            .Select(a => new CleanupChoice<RuleAction>(a, localizer[$"rules.action.{a}"]))];
        Folders = folders;
        Templates = [.. templates.Select(t => new CleanupChoice<long>(t.Id.Value, t.Name))];
        SnoozeHours = [.. new[] { 1, 3, 8, 24, 48, 24 * 7 }.Select(h => new CleanupChoice<int>(h, h % 24 == 0 ? localizer.Plural("rules.snooze.days", h / 24) : localizer.Plural("rules.snooze.hours", h)))];
    }

    public Localizer Localizer { get; }

    public IReadOnlyList<CleanupChoice<RuleField>> Fields { get; }

    public IReadOnlyDictionary<RuleOperator, CleanupChoice<RuleOperator>> Operators { get; }

    public IReadOnlyList<CleanupChoice<RuleMatch>> Matches { get; }

    public IReadOnlyList<CleanupChoice<RuleAction>> Actions { get; }

    public IReadOnlyList<CleanupChoice<FolderId>> Folders { get; }

    /// <summary>Creates a folder and lists it among <see cref="Folders"/> (null: folders cannot be created here).</summary>
    public Func<Task<CleanupChoice<FolderId>?>>? CreateFolder { get; init; }

    public IReadOnlyList<CleanupChoice<long>> Templates { get; }

    public IReadOnlyList<CleanupChoice<int>> SnoozeHours { get; }
}

/// <summary>One condition in the editor: a field, an operator that suits it, and its value.</summary>
public sealed partial class RuleConditionViewModel : ObservableObject
{
    private readonly RuleChoices _choices;
    private readonly Action<RuleConditionViewModel> _remove;
    private readonly Action _changed;

    public RuleConditionViewModel(RuleChoices choices, RuleCondition condition, Action<RuleConditionViewModel> remove, Action changed)
    {
        _choices = choices;
        _remove = remove;
        _changed = changed;
        _field = choices.Fields.FirstOrDefault(f => f.Value == condition.Field) ?? choices.Fields[0];
        Operators = Available(_field.Value);
        _operator = Operators.FirstOrDefault(o => o.Value == condition.Operator) ?? Operators[0];
        _value = condition.Value;
        _headerName = condition.Name ?? string.Empty;
    }

    public IReadOnlyList<CleanupChoice<RuleField>> Fields => _choices.Fields;

    [ObservableProperty]
    public partial IReadOnlyList<CleanupChoice<RuleOperator>> Operators { get; private set; }

    private CleanupChoice<RuleField> _field;

    public CleanupChoice<RuleField> Field
    {
        get => _field;
        set
        {
            if (value is null || !SetProperty(ref _field, value))
            {
                return;
            }

            // The operator stays when the new field has it ("contains" from the sender to the subject).
            var kept = _operator.Value;
            Operators = Available(value.Value);
            Operator = Operators.FirstOrDefault(o => o.Value == kept) ?? Operators[0];
            OnPropertyChanged(nameof(IsHeader));
            OnPropertyChanged(nameof(IsScript));
            OnPropertyChanged(nameof(ShowsValue));
            OnPropertyChanged(nameof(ShowsOperator));
            OnPropertyChanged(nameof(ValueHint));
            _changed();
        }
    }

    private CleanupChoice<RuleOperator> _operator;

    public CleanupChoice<RuleOperator> Operator
    {
        get => _operator;
        set
        {
            if (value is not null && SetProperty(ref _operator, value))
            {
                OnPropertyChanged(nameof(ShowsValue));
                OnPropertyChanged(nameof(ValueHint));
                _changed();
            }
        }
    }

    private string _value;

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? string.Empty))
            {
                _changed();
            }
        }
    }

    private string _headerName;

    public string HeaderName
    {
        get => _headerName;
        set
        {
            if (SetProperty(ref _headerName, value ?? string.Empty))
            {
                _changed();
            }
        }
    }

    public bool IsHeader => Field.Value == RuleField.Header;

    public bool IsScript => Field.Value == RuleField.Script;

    /// <summary>A script condition has no operator to choose: it is true when the script returns true.</summary>
    public bool ShowsOperator => !IsScript;

    public bool ShowsValue => !IsScript && ToModel().NeedsValue;

    /// <summary>What to type: a text (several separated by ";"), a regular expression, kilobytes, days or a count.</summary>
    public string ValueHint => _choices.Localizer[Operator.Value == RuleOperator.Matches ? "rules.value.pattern" : Field.Value switch
    {
        RuleField.Size => "rules.value.kb",
        RuleField.AgeDays => "rules.value.days",
        RuleField.AttachmentCount => "rules.value.count",
        _ => "rules.value.text",
    }];

    [RelayCommand]
    private void Remove() => _remove(this);

    public RuleCondition ToModel() => new(Field.Value, IsScript ? RuleOperator.IsTrue : Operator.Value, Value, IsHeader ? HeaderName : null);

    private IReadOnlyList<CleanupChoice<RuleOperator>> Available(RuleField field) =>
        [.. RuleCondition.OperatorsFor(field).Select(o => _choices.Operators[o])];
}

/// <summary>
/// A group of conditions in the editor: how they combine (all, any, none), its conditions, and groups inside
/// (up to <see cref="RuleChoices.MaxDepth"/> levels).
/// </summary>
public sealed partial class RuleGroupViewModel : ObservableObject
{
    private readonly RuleChoices _choices;
    private readonly Action<RuleGroupViewModel>? _remove;
    private readonly Action _changed;

    public RuleGroupViewModel(RuleChoices choices, RuleGroup group, int depth, Action<RuleGroupViewModel>? remove, Action changed)
    {
        ArgumentNullException.ThrowIfNull(group);
        _choices = choices;
        _remove = remove;
        _changed = changed;
        Depth = depth;
        _match = choices.Matches.First(m => m.Value == group.Match);
        foreach (var condition in group.Conditions)
        {
            Conditions.Add(NewCondition(condition));
        }

        foreach (var inner in group.Groups.Take(depth < RuleChoices.MaxDepth ? int.MaxValue : 0))
        {
            Groups.Add(NewGroup(inner));
        }

        Conditions.CollectionChanged += (_, _) => Changed();
        Groups.CollectionChanged += (_, _) => Changed();
    }

    public int Depth { get; }

    public bool IsRoot => Depth == 0;

    public bool CanRemove => !IsRoot;

    public bool CanAddGroup => Depth < RuleChoices.MaxDepth;

    public IReadOnlyList<CleanupChoice<RuleMatch>> Matches => _choices.Matches;

    private CleanupChoice<RuleMatch> _match;

    public CleanupChoice<RuleMatch> Match
    {
        get => _match;
        set
        {
            if (value is not null && SetProperty(ref _match, value))
            {
                _changed();
            }
        }
    }

    public ObservableCollection<RuleConditionViewModel> Conditions { get; } = [];

    public ObservableCollection<RuleGroupViewModel> Groups { get; } = [];

    /// <summary>Nothing in the group: it matches every message.</summary>
    public bool IsEmpty => Conditions.Count == 0 && Groups.Count == 0;

    [RelayCommand]
    private void AddCondition() => Conditions.Add(NewCondition(new RuleCondition(RuleField.Subject, RuleOperator.Contains)));

    [RelayCommand]
    private void AddGroup()
    {
        if (CanAddGroup)
        {
            Groups.Add(NewGroup(RuleGroup.Of(RuleMatch.Any, new RuleCondition(RuleField.Subject, RuleOperator.Contains))));
        }
    }

    [RelayCommand]
    private void Remove() => _remove?.Invoke(this);

    public RuleGroup ToModel() => new(Match.Value, [.. Conditions.Select(c => c.ToModel())], [.. Groups.Select(g => g.ToModel())]);

    /// <summary>Every condition, those of the groups inside included.</summary>
    public IEnumerable<RuleConditionViewModel> AllConditions => Conditions.Concat(Groups.SelectMany(g => g.AllConditions));

    private RuleConditionViewModel NewCondition(RuleCondition condition) => new(_choices, condition, c => Conditions.Remove(c), _changed);

    private RuleGroupViewModel NewGroup(RuleGroup group) => new(_choices, group, Depth + 1, g => Groups.Remove(g), _changed);

    private void Changed()
    {
        OnPropertyChanged(nameof(IsEmpty));
        _changed();
    }
}

/// <summary>One action in the editor, with what it needs: a folder, hours, a text, an address, a template or a script.</summary>
public sealed partial class RuleStepViewModel : ObservableObject
{
    private readonly RuleChoices _choices;
    private readonly Action<RuleStepViewModel, int> _move;
    private readonly Action<RuleStepViewModel> _remove;
    private readonly Action _changed;

    public RuleStepViewModel(RuleChoices choices, RuleStep step, Action<RuleStepViewModel, int> move, Action<RuleStepViewModel> remove, Action changed)
    {
        ArgumentNullException.ThrowIfNull(step);
        _choices = choices;
        _move = move;
        _remove = remove;
        _changed = changed;
        _action = choices.Actions.FirstOrDefault(a => a.Value == step.Action) ?? choices.Actions[0];
        _folder = choices.Folders.FirstOrDefault(f => f.Value == step.Folder);
        _value = step.Value;
        _template = choices.Templates.FirstOrDefault(t => long.TryParse(step.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && t.Value == id);
        _hours = choices.SnoozeHours.FirstOrDefault(h => h.Value.ToString(CultureInfo.InvariantCulture) == step.Value.Trim())
            ?? (step.Action == RuleAction.Snooze ? choices.SnoozeHours[2] : null);
    }

    public IReadOnlyList<CleanupChoice<RuleAction>> Actions => _choices.Actions;

    public IReadOnlyList<CleanupChoice<FolderId>> Folders => _choices.Folders;

    public bool CanCreateFolder => _choices.CreateFolder is not null;

    /// <summary>"New folder…": the folder made becomes the one this step moves mail to.</summary>
    [RelayCommand]
    private async Task NewFolderAsync()
    {
        if (_choices.CreateFolder is { } create && await create() is { } folder)
        {
            Folder = folder;
        }
    }

    public IReadOnlyList<CleanupChoice<long>> Templates => _choices.Templates;

    public IReadOnlyList<CleanupChoice<int>> SnoozeHours => _choices.SnoozeHours;

    private CleanupChoice<RuleAction> _action;

    public CleanupChoice<RuleAction> Action
    {
        get => _action;
        set
        {
            if (value is null || !SetProperty(ref _action, value))
            {
                return;
            }

            Hours ??= _choices.SnoozeHours[2];
            foreach (var name in new[] { nameof(NeedsFolder), nameof(NeedsHours), nameof(NeedsText), nameof(NeedsAddress), nameof(NeedsTemplate), nameof(IsScript), nameof(Sends), nameof(Hint) })
            {
                OnPropertyChanged(name);
            }

            _changed();
        }
    }

    public bool NeedsFolder => Action.Value == RuleAction.Move;

    public bool NeedsHours => Action.Value == RuleAction.Snooze;

    public bool NeedsText => Action.Value == RuleAction.Notify;

    public bool NeedsAddress => Action.Value == RuleAction.Forward;

    public bool NeedsTemplate => Action.Value == RuleAction.ReplyWithTemplate;

    public bool IsScript => Action.Value == RuleAction.RunScript;

    /// <summary>The action sends mail on its own: the editor says so, with its safeguards.</summary>
    public bool Sends => Action.Value is RuleAction.Forward or RuleAction.ReplyWithTemplate;

    /// <summary>A line under the action that says what it does (notification placeholders, stop).</summary>
    public string Hint => Action.Value switch
    {
        RuleAction.Notify => _choices.Localizer["rules.action.Notify.hint"],
        RuleAction.Silence => _choices.Localizer["rules.action.Silence.hint"],
        RuleAction.StopRules => _choices.Localizer["rules.action.StopRules.hint"],
        RuleAction.Snooze => _choices.Localizer["rules.action.Snooze.hint"],
        _ => string.Empty,
    };

    public bool HasHint => Hint.Length > 0;

    [ObservableProperty]
    public partial bool IsFirst { get; set; }

    [ObservableProperty]
    public partial bool IsLast { get; set; }

    private CleanupChoice<FolderId>? _folder;

    public CleanupChoice<FolderId>? Folder
    {
        get => _folder;
        set
        {
            if (SetProperty(ref _folder, value))
            {
                _changed();
            }
        }
    }

    private CleanupChoice<int>? _hours;

    public CleanupChoice<int>? Hours
    {
        get => _hours;
        set
        {
            if (SetProperty(ref _hours, value))
            {
                _changed();
            }
        }
    }

    private CleanupChoice<long>? _template;

    public CleanupChoice<long>? Template
    {
        get => _template;
        set
        {
            if (SetProperty(ref _template, value))
            {
                _changed();
            }
        }
    }

    private string _value;

    /// <summary>The text of a notification, the address of a forward, or the script.</summary>
    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? string.Empty))
            {
                _changed();
            }
        }
    }

    [RelayCommand]
    private void MoveUp() => _move(this, -1);

    [RelayCommand]
    private void MoveDown() => _move(this, 1);

    [RelayCommand]
    private void Remove() => _remove(this);

    public RuleStep ToModel() => Action.Value switch
    {
        RuleAction.Move => new RuleStep(RuleAction.Move, Folder?.Value),
        RuleAction.Snooze => new RuleStep(RuleAction.Snooze, Value: (Hours?.Value ?? 0).ToString(CultureInfo.InvariantCulture)),
        RuleAction.ReplyWithTemplate => new RuleStep(RuleAction.ReplyWithTemplate, Value: Template?.Value.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
        RuleAction.Notify or RuleAction.Forward or RuleAction.RunScript => new RuleStep(Action.Value, Value: Value),
        _ => new RuleStep(Action.Value),
    };
}

/// <summary>A line of the rules' journal, in words.</summary>
public sealed class RuleLogItemViewModel(RuleLogEntry entry, Localizer localizer)
{
    public RuleLogEntry Entry { get; } = entry;

    public string When { get; } = DisplayFormat.FullDate(entry.At, localizer);

    public string Rule => Entry.RuleName;

    public string Message { get; } = localizer.Format(
        "rules.journal.message",
        ("subject", string.IsNullOrWhiteSpace(entry.Subject) ? localizer["message.subject.empty"] : entry.Subject),
        ("sender", string.IsNullOrWhiteSpace(entry.Sender) ? localizer["message.sender.unknown"] : entry.Sender));

    public string Done { get; } = entry.Done.Count == 0
        ? localizer["rules.journal.nothing"]
        : DisplayText.List(localizer, entry.Done.Distinct().Select(a => localizer[$"rules.action.{a}"]));

    public string Kind { get; } = localizer[$"rules.journal.kind.{entry.Kind}"];

    public bool IsProblem => Entry.Kind != RuleLogKind.Applied;

    /// <summary>What the scripts logged or why they failed: technical, as written by the script or the engine.</summary>
    public string Notes { get; } = string.Join("\n", entry.Notes);

    public bool HasNotes => Entry.Notes.Count > 0;
}
