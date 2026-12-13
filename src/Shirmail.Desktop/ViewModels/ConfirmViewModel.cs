// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Modal confirmation shown in the shell overlay. Cancel is the default and safe answer.</summary>
public sealed partial class ConfirmViewModel : ObservableObject, IOverlayQuestion
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ConfirmViewModel(string title, string message, string confirmLabel, string cancelLabel, bool destructive)
    {
        Title = title;
        Message = message;
        ConfirmLabel = confirmLabel;
        CancelLabel = cancelLabel;
        IsDestructive = destructive;
    }

    /// <summary>A confirmation with a choice: a check box under the text, which may change what the text says.</summary>
    public ConfirmViewModel(string title, Func<bool, string> message, string optionLabel, bool optionChecked, string confirmLabel, string cancelLabel, bool destructive)
        : this(title, message(optionChecked), confirmLabel, cancelLabel, destructive)
    {
        _messageFor = message;
        OptionLabel = optionLabel;
        OptionChecked = optionChecked;
    }

    private readonly Func<bool, string>? _messageFor;

    public event EventHandler? Closed;

    public string Title { get; }

    [ObservableProperty]
    public partial string Message { get; private set; }

    /// <summary>Text of the check box, when the question comes with a choice.</summary>
    public string? OptionLabel { get; }

    public bool HasOption => OptionLabel is not null;

    [ObservableProperty]
    public partial bool OptionChecked { get; set; }

    partial void OnOptionCheckedChanged(bool value)
    {
        if (_messageFor is { } message)
        {
            Message = message(value);
        }
    }

    public string ConfirmLabel { get; }

    public string CancelLabel { get; }

    public bool IsDestructive { get; }

    public Task<bool> Answer => _answer.Task;

    [RelayCommand]
    private void Confirm() => Complete(true);

    [RelayCommand]
    private void Cancel() => Complete(false);

    internal void Complete(bool value)
    {
        if (_answer.TrySetResult(value))
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    void IOverlayPage.RequestClose() => Complete(false);

    bool IOverlayQuestion.IsAnswered => _answer.Task.IsCompleted;
}
