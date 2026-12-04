// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

public enum FolderDialogMode
{
    Create,
    Rename,
    Move,
}

/// <summary>A place a folder can go: the top of the account, or below a folder (indented as in the navigation).</summary>
public sealed class FolderChoiceViewModel(FolderId? id, string label, string fullLabel, int depth, IconKind icon)
{
    public FolderId? Id { get; } = id;

    public string Label { get; } = label;

    /// <summary>The name with its parents, for screen readers.</summary>
    public string FullLabel { get; } = fullLabel;

    /// <summary>Level in the tree (the view indents the row by one step per level).</summary>
    public int Depth { get; } = depth;

    public IconKind Icon { get; } = icon;
}

/// <summary>
/// New folder, rename or move: the name (checked while it is typed) and, to create or move, where it goes. The change
/// is made on the server when confirmed; a refusal is said in the dialog, which stays open.
/// </summary>
public sealed partial class FolderDialogViewModel : ObservableObject, IOverlayPage
{
    void IOverlayPage.RequestClose() => Cancel();

    private readonly ManageFolders _manage;
    private readonly Localizer _localizer;
    private readonly AccountId _account;
    private readonly MailFolder? _folder;
    private readonly char? _delimiter;
    private bool _edited;

    public FolderDialogViewModel(FolderDialogMode mode, AccountId account, MailFolder? folder, IReadOnlyList<MailFolder> folders, ManageFolders manage, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(localizer);
        Mode = mode;
        _account = account;
        _folder = folder;
        _manage = manage;
        _localizer = localizer;
        _delimiter = folder?.Delimiter ?? folders.Select(f => f.Delimiter).FirstOrDefault(d => d is not null);

        var (system, user) = FolderLayout.Arrange(folders, localizer);
        var places = system.Concat(user).ToList();
        var top = new FolderChoiceViewModel(null, localizer["folder.dialog.top"], localizer["folder.dialog.top"], 0, IconKind.Folder);
        IEnumerable<MailFolder> allowed = mode == FolderDialogMode.Move && folder is not null
            ? ManageFolders.MoveTargets(folders, folder)
            : folders.Where(f => f.Role is not (SpecialFolder.All or SpecialFolder.Flagged));
        var allowedIds = allowed.Select(f => f.Id).ToHashSet();
        var canGoTop = mode != FolderDialogMode.Move || (folder is not null && ManageFolders.HasParent(folders, folder));
        Places = [.. (canGoTop ? [top] : Array.Empty<FolderChoiceViewModel>()).Concat(places
            .Where(p => allowedIds.Contains(p.Folder.Id))
            .Select(p => new FolderChoiceViewModel(p.Folder.Id, p.Placement.Label, p.Placement.FullLabel, p.Placement.Depth + 1, FolderItemViewModel.IconFor(p.Folder.Role))))];

        var name = folder?.Name ?? string.Empty;
        switch (mode)
        {
            case FolderDialogMode.Create:
                // The folder given is where the new one goes (none: at the top).
                SelectedPlace = Places.FirstOrDefault(p => p.Id == folder?.Id) ?? Places.FirstOrDefault();
                FolderName = string.Empty;
                break;
            case FolderDialogMode.Rename or FolderDialogMode.Move:
                FolderName = places.FirstOrDefault(p => p.Folder.Id == folder?.Id)?.Placement.Label ?? name;
                break;
        }

        _edited = false;
        Subject = FolderName;
    }

    public event EventHandler? CloseRequested;

    public FolderDialogMode Mode { get; }

    /// <summary>The folder made, renamed or moved, once done.</summary>
    public MailFolder? Result { get; private set; }

    /// <summary>The folder renamed or moved, as it was named before.</summary>
    public string Subject { get; }

    public string TitleText => Mode switch
    {
        FolderDialogMode.Create => _localizer["folder.dialog.create.title"],
        FolderDialogMode.Rename => _localizer.Format("folder.dialog.rename.title", ("folder", Subject)),
        _ => _localizer.Format("folder.dialog.move.title", ("folder", Subject)),
    };

    public string HelpText => _localizer[$"folder.dialog.{Mode.ToString().ToLowerInvariant()}.help"];

    public string ConfirmText => _localizer[$"folder.dialog.{Mode.ToString().ToLowerInvariant()}.confirm"];

    public bool ShowsName => Mode != FolderDialogMode.Move;

    public bool ShowsPlaces => Mode != FolderDialogMode.Rename;

    public IReadOnlyList<FolderChoiceViewModel> Places { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyPropertyChangedFor(nameof(WhereText))]
    public partial FolderChoiceViewModel? SelectedPlace { get; set; }

    /// <summary>Where the folder will be, said in words.</summary>
    public string WhereText => SelectedPlace is not { } place
        ? string.Empty
        : place.Id is null
            ? _localizer["folder.dialog.where.top"]
            : _localizer.Format("folder.dialog.where.below", ("folder", place.FullLabel));

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string FolderName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string ProblemText { get; set; } = string.Empty;

    public bool HasProblem => ProblemText.Length > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool IsWorking { get; set; }

    partial void OnFolderNameChanged(string value)
    {
        _edited = true;
        var problem = ManageFolders.CheckName(value, _delimiter);

        // An empty field is not an error while nothing has been typed.
        ProblemText = problem is FolderProblem.None or FolderProblem.EmptyName ? string.Empty : ProblemFor(problem);
    }

    private bool CanConfirm() => !IsWorking
        && (Mode == FolderDialogMode.Move || ManageFolders.CheckName(FolderName, _delimiter) == FolderProblem.None)
        && (Mode == FolderDialogMode.Rename || SelectedPlace is not null)
        && (Mode != FolderDialogMode.Rename || _edited);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        IsWorking = true;
        ProblemText = string.Empty;
        try
        {
            var result = Mode switch
            {
                FolderDialogMode.Create => await _manage.CreateAsync(_account, SelectedPlace?.Id, FolderName, CancellationToken.None),
                FolderDialogMode.Rename => await _manage.RenameAsync(_folder!.Id, FolderName, CancellationToken.None),
                _ => await _manage.MoveAsync(_folder!.Id, SelectedPlace?.Id, CancellationToken.None),
            };
            if (!result.Succeeded)
            {
                ProblemText = result.Problem != FolderProblem.None ? ProblemFor(result.Problem) : _localizer["folder.failed"];
                return;
            }

            Result = result.Folder;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsWorking = false;
        }
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, EventArgs.Empty);

    private string ProblemFor(FolderProblem problem) => problem == FolderProblem.InvalidName && _delimiter is { } d
        ? _localizer.Format("folder.problem.InvalidName", ("character", d.ToString()))
        : _localizer[$"folder.problem.{problem}"];
}
