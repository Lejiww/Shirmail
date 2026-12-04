// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A level of detail of the new-mail notifications, in the settings: its name, what it shows, and an example of the
/// notification it gives, made by the same code as the real notifications from an invented message.
/// </summary>
public sealed partial class NotificationDetailOption : ObservableObject, IDisposable
{
    private readonly Localizer _localizer;

    public NotificationDetailOption(NotificationDetail value, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        Value = value;
        _localizer = localizer;
        _localizer.PropertyChanged += OnLocalizerChanged;
    }

    public NotificationDetail Value { get; }

    public string Label => _localizer[$"settings.notifications.detail.{Value}"];

    public string Description => _localizer[$"settings.notifications.detail.{Value}.text"];

    /// <summary>The example notification: the address of an invented account...</summary>
    public string PreviewTitle => Example.Title;

    /// <summary>...and what the notification says of an invented message.</summary>
    public string PreviewBody => Example.Body;

    public string AccessibleName => DisplayText.List(_localizer, Label, Description, _localizer.Format("settings.notifications.example", ("title", PreviewTitle), ("body", PreviewBody.Replace('\n', ' '))));

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    private (string Title, string Body) Example => NewMailNotification.Compose(
        _localizer["settings.notifications.example.address"],
        1,
        [new NewMailSample(
            _localizer["settings.notifications.example.sender"],
            _localizer["settings.notifications.example.subject"],
            _localizer["settings.notifications.example.preview"])],
        Value,
        _localizer);

    public void Dispose()
    {
        _localizer.PropertyChanged -= OnLocalizerChanged;
        GC.SuppressFinalize(this);
    }

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(PreviewTitle));
        OnPropertyChanged(nameof(PreviewBody));
        OnPropertyChanged(nameof(AccessibleName));
    }
}
