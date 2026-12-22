// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// Another message of the conversation shown in the reading pane: collapsed to its sender, date and
/// preview; expanded, it loads and shows its content like the main message (safe HTML, attachments).
/// </summary>
public sealed partial class ConversationEntryViewModel : ObservableObject, IDisposable
{
    private readonly Func<ReadingViewModel> _createReading;

    public ConversationEntryViewModel(MessageItemViewModel item, string dateText, Func<ReadingViewModel> createReading)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(createReading);
        Item = item;
        DateText = dateText;
        _createReading = createReading;
    }

    public MessageItemViewModel Item { get; }

    public string Sender => Item.Sender;

    public string Initial => Item.Initial;

    public string AvatarBrushKey => Item.AvatarBrushKey;

    public string DateText { get; }

    public string Preview => Item.Preview;

    public string AccessibleName => DisplayText.List(Item.Localizer, Sender, DateText, Preview);

    /// <summary>The contacts of the device changed: the sender is named again, and the recipients once unfolded.</summary>
    public void RefreshSender()
    {
        Item.RefreshSender();
        OnPropertyChanged(nameof(Sender));
        OnPropertyChanged(nameof(Initial));
        OnPropertyChanged(nameof(AccessibleName));
        Reading?.RefreshNames();
    }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    /// <summary>Content of the message, created the first time it is expanded.</summary>
    [ObservableProperty]
    public partial ReadingViewModel? Reading { get; set; }

    [RelayCommand]
    private async Task ToggleAsync()
    {
        IsExpanded = !IsExpanded;
        if (IsExpanded && Reading is null)
        {
            Reading = _createReading();
            await Reading.ShowAsync(Item, CancellationToken.None);
        }
    }

    public void Dispose() => Reading?.Dispose();
}
