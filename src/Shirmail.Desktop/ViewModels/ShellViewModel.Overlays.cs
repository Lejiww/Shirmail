// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The pages and questions shown over the main window: one at a time, a question can be asked over a page (the page
/// comes back once it is answered), and nothing waits for an answer forever.
/// </summary>
public sealed partial class ShellViewModel
{
    // Each question still waiting, and what was shown below it (shown again once it is answered).
    private readonly Dictionary<ObservableObject, ObservableObject?> _questionsBelow = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Escape, or the shell closing the page shown: the page closes the way its own Close or Cancel button does
    /// (a question gets its safe answer, unsaved changes are asked about first, a step back is taken first).
    /// </summary>
    [RelayCommand]
    private void CloseOverlay()
    {
        switch (Overlay)
        {
            // A message open in place of the list: Escape goes back to the list.
            case null when IsSinglePane && IsMailShown && Mailbox is { HasSelection: true, HasMultipleSelection: false } mailbox:
                mailbox.CloseReadingCommand.Execute(null);
                return;
            // The Stacks page: Escape closes the card of a stack, then leaves the page.
            case null when IsStacksShown && StacksPage is { } stacks:
                stacks.Escape();
                return;
            case null:
                return;
            case IOverlayPage page:
                page.RequestClose();
                return;
            default:
                RemoveOverlay(Overlay);
                return;
        }
    }

    /// <summary>A page asked to close: it goes (and is released) if it is still the one shown.</summary>
    private void RemoveOverlay(ObservableObject page)
    {
        if (!ReferenceEquals(Overlay, page))
        {
            return;
        }

        (page as IDisposable)?.Dispose();
        Overlay = null;
    }

    /// <summary>Shows <paramref name="previous"/> again, unless it is a question that was answered meanwhile.</summary>
    private void ShowAgain(ObservableObject? previous) =>
        Overlay = previous is IOverlayQuestion { IsAnswered: true } ? null : previous;

    /// <summary>Asks <paramref name="dialog"/> over what is shown, and shows that again once it is answered.</summary>
    internal async Task<T> AskAsync<T>(ObservableObject dialog, Action<EventHandler> onClosed, Task<T> answer)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(onClosed);
        var previous = Overlay;
        _questionsBelow[dialog] = previous;
        onClosed((_, _) =>
        {
            _questionsBelow.Remove(dialog);
            if (ReferenceEquals(Overlay, dialog))
            {
                ShowAgain(previous);
            }
        });
        Overlay = dialog;
        return await answer;
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmLabel, bool destructive)
    {
        var dialog = new ConfirmViewModel(title, message, confirmLabel, _services.Localizer["action.cancel"], destructive);
        return AskAsync(dialog, h => dialog.Closed += h, dialog.Answer);
    }

    /// <summary>A confirmation with a check box: null when refused, otherwise whether the box was checked.</summary>
    public async Task<bool?> ConfirmWithOptionAsync(string title, Func<bool, string> message, string optionLabel, bool optionChecked, string confirmLabel, bool destructive)
    {
        var dialog = new ConfirmViewModel(title, message, optionLabel, optionChecked, confirmLabel, _services.Localizer["action.cancel"], destructive);
        return await AskAsync(dialog, h => dialog.Closed += h, dialog.Answer) ? dialog.OptionChecked : null;
    }

    /// <summary>A question that closes by itself (as refused) after <paramref name="timeout"/> or when <paramref name="cancellationToken"/> stops.</summary>
    public async Task<bool> ConfirmAsync(string title, string message, string confirmLabel, bool destructive, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var dialog = new ConfirmViewModel(title, message, confirmLabel, _services.Localizer["action.cancel"], destructive);
        var answer = AskAsync(dialog, h => dialog.Closed += h, dialog.Answer);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using var closing = limit.Token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(((IOverlayPage)dialog).RequestClose));
        return await answer;
    }

    partial void OnOverlayChanged(ObservableObject? oldValue, ObservableObject? newValue)
    {
        // A question replaced by anything but a question asked over it gets its safe answer: whoever waits for it goes on.
        if (oldValue is IOverlayQuestion { IsAnswered: false } question
            && !(newValue is not null && _questionsBelow.TryGetValue(newValue, out var below) && ReferenceEquals(below, oldValue)))
        {
            question.RequestClose();
        }
    }
}
