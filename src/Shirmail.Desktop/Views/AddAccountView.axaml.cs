// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class AddAccountView : UserControl
{
    /// <summary>A status text that changes glides up while it fades in, so each step reads as new.</summary>
    private static readonly Animation TextIn = new()
    {
        Duration = TimeSpan.FromMilliseconds(180),
        Easing = new CubicEaseOut(),
        FillMode = FillMode.Forward,
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0d), new Setter(TranslateTransform.YProperty, 6d) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1d), new Setter(TranslateTransform.YProperty, 0d) } },
        },
    };

    private AddAccountViewModel? _viewModel;
    private string? _shownPrimaryText;

    public AddAccountView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.OpenWebRequested -= OnOpenWeb;
            _viewModel.AppPasswordRequested -= OnAppPasswordRequested;
        }

        _viewModel = DataContext as AddAccountViewModel;
        _shownPrimaryText = _viewModel?.PrimaryText;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.OpenWebRequested += OnOpenWeb;
            _viewModel.AppPasswordRequested += OnAppPasswordRequested;
        }
    }

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (_viewModel is not null)
        {
            // Unloaded detaches the handler: attach it again whenever the view comes back.
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        EmailBox.Focus();
    }

    protected override void OnUnloaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
    }

    /// <summary>An app password replaces the browser sign-in: the password field takes the focus once shown.</summary>
    private void OnAppPasswordRequested(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => PasswordBox.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);

    /// <summary>A fixed provider page (Google's app passwords): opened in the browser.</summary>
    private void OnOpenWeb(object? sender, Uri page)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            UiTasks.Observe(launcher.LaunchUriAsync(page));
        }
    }

    private static void Glide(TextBlock text)
    {
        if (text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text))
        {
            _ = TextIn.RunAsync(text);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AddAccountViewModel.DiscoveryText):
                Glide(DiscoveryStatus);
                break;
            case nameof(AddAccountViewModel.SignInText):
                Glide(SignInStatus);
                break;
            case nameof(AddAccountViewModel.StatusText):
                Glide(StatusText);
                break;
            case nameof(AddAccountViewModel.PrimaryText) when _viewModel is not null && _viewModel.PrimaryText != _shownPrimaryText:
                // Raised on every keystroke in the address: animate only a real change of label.
                _shownPrimaryText = _viewModel.PrimaryText;
                Glide(PrimaryLabel);
                break;
            case nameof(AddAccountViewModel.IsSettingsVisible) when _viewModel?.IsSettingsVisible == true && !IncomingHostBox.IsEffectivelyVisible:
                // Settings opened because nothing was found: show them and go to the first empty server field.
                Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (_viewModel?.IsSettingsVisible == true && string.IsNullOrEmpty(_viewModel.IncomingHost))
                        {
                            IncomingHostBox.Focus();
                            SettingsSection.BringIntoView();
                        }
                    },
                    DispatcherPriority.Loaded);
                break;
            case nameof(AddAccountViewModel.IsBusy) when _viewModel?.IsBusy == false:
                // The fields were locked during the search: put the keyboard where the next action is.
                Dispatcher.UIThread.Post(() => FocusNextAction(attempt: 0), DispatcherPriority.Background);
                break;
        }
    }

    private void FocusNextAction(int attempt)
    {
        if (_viewModel is null || _viewModel.IsBusy)
        {
            return;
        }

        if (_viewModel.IsPasswordRejected && PasswordBox.IsEffectivelyVisible)
        {
            PasswordBox.Focus();
            PasswordBox.SelectAll();
        }
        else if (_viewModel.IsSettingsVisible)
        {
            // Nothing usable was found: the server fields are the next thing to check.
            IncomingHostBox.Focus();
            IncomingHostBox.BringIntoView();
        }
        else if (_viewModel.IsVerified)
        {
            // The button comes back once the Continue command has fully ended: wait a little for it.
            if (!SaveButton.IsEffectivelyEnabled && attempt < 10)
            {
                Dispatcher.UIThread.Post(() => FocusNextAction(attempt + 1), DispatcherPriority.Background);
                return;
            }

            SaveButton.Focus();
        }
        else if (FocusManagerOf()?.GetFocusedElement() is null)
        {
            EmailBox.Focus();
        }
    }

    private Avalonia.Input.IFocusManager? FocusManagerOf() => TopLevel.GetTopLevel(this)?.FocusManager;
}
