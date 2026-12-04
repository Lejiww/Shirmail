// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Calendar;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Asks whether a change of a repeating event is for this date only or for the whole series.</summary>
public sealed partial class SeriesScopeViewModel : ObservableObject, IOverlayQuestion
{
    private readonly TaskCompletionSource<EditScope?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SeriesScopeViewModel(Localizer localizer, bool deleting)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var prefix = deleting ? "calendar.scope.delete" : "calendar.scope.change";
        Title = localizer[$"{prefix}.title"];
        Message = localizer[$"{prefix}.message"];
        ThisLabel = localizer[$"{prefix}.this"];
        AllLabel = localizer[$"{prefix}.all"];
        CancelLabel = localizer["action.cancel"];
        IsDeleting = deleting;
    }

    public event EventHandler? Closed;

    public string Title { get; }

    public string Message { get; }

    public string ThisLabel { get; }

    public string AllLabel { get; }

    public string CancelLabel { get; }

    public bool IsDeleting { get; }

    public Task<EditScope?> Answer => _answer.Task;

    [RelayCommand]
    private void ThisOccurrence() => Complete(EditScope.ThisOccurrence);

    [RelayCommand]
    private void WholeSeries() => Complete(EditScope.WholeSeries);

    [RelayCommand]
    private void Cancel() => Complete(null);

    internal void Complete(EditScope? value)
    {
        if (_answer.TrySetResult(value))
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    void IOverlayPage.RequestClose() => Complete(null);

    bool IOverlayQuestion.IsAnswered => _answer.Task.IsCompleted;
}
