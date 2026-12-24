// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class SettingsView : UserControl, IStepBack
{
    private SettingsViewModel? _viewModel;
    private bool _paged;
    private bool _sectionShown;

    // A phone: the pages of the sections not opened yet, out of the view.
    private readonly Dictionary<SettingsSection, Control> _waitingPages = [];

    // The theme tiles: as many as fit on a line in a window, all three sharing the width of a phone.
    private static readonly Avalonia.Controls.Templates.FuncTemplate<Panel?> ThemesWrapped = new(() => new WrapPanel());
    private static readonly Avalonia.Controls.Templates.FuncTemplate<Panel?> ThemesInOneRow = new(() => new Avalonia.Controls.Primitives.UniformGrid { Rows = 1 });

    public SettingsView()
    {
        InitializeComponent();
        if (DeviceTraits.IsPhone)
        {
            Entrance.Skip(this);
            HoldPages();
        }

        // Recording a shortcut: the keys pressed are the shortcut, never an action nor typing (Escape cancels).
        AddHandler(KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnCaptureText, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// A phone opens on the list of the sections, then shows one at a time: each page joins the view when it is
    /// first opened, so that the settings do not wait for all of them to be styled and bound.
    /// </summary>
    public void HoldPages()
    {
        foreach (var (section, page) in new (SettingsSection, Control)[]
        {
            (SettingsSection.General, GeneralPage),
            (SettingsSection.Appearance, AppearancePage),
            (SettingsSection.Notifications, NotificationsPage),
            (SettingsSection.Permissions, PermissionsPage),
            (SettingsSection.Reading, ReadingPage),
            (SettingsSection.Writing, WritingPage),
            (SettingsSection.Shortcuts, ShortcutsSection),
            (SettingsSection.Organize, OrganizePage),
            (SettingsSection.Downloads, DownloadsPage),
            (SettingsSection.Accounts, AccountsPage),
            (SettingsSection.Assistants, AssistantsPage),
            (SettingsSection.About, AboutPage),
        })
        {
            SectionBody.Children.Remove(page);
            _waitingPages[section] = page;
        }
    }

    /// <summary>
    /// A phone, before the settings are opened: the next page not opened yet joins the view and is the one shown, to be
    /// laid out out of sight, so that touching its section shows it at once. False when every page has joined.
    /// </summary>
    public bool PrepareNextPage()
    {
        if (_viewModel?.Sections.FirstOrDefault(s => _waitingPages.ContainsKey(s.Section)) is not { } next)
        {
            return false;
        }

        _viewModel.Show(next.Section);
        return true;
    }

    private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel?.Shortcuts is { IsCapturing: true } shortcuts && !shortcuts.HasConflict)
        {
            shortcuts.CaptureKey(e.Key, e.KeyModifiers);
            e.Handled = ShortcutCaptureKeyEndsHere(e.Key, e.KeyModifiers);
        }
    }

    // A printable key alone waits for the character it types; anything else is used here.
    private static bool ShortcutCaptureKeyEndsHere(Key key, KeyModifiers modifiers) =>
        (modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0 || !Shortcuts.ShortcutRules.IsPrintable(key);

    private void OnCaptureText(object? sender, TextInputEventArgs e)
    {
        if (_viewModel?.Shortcuts is { IsCapturing: true } shortcuts && e.Text is { } text)
        {
            shortcuts.CaptureText(text);
            e.Handled = true;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.OpenWebRequested -= OnOpenWeb;
            _viewModel.OpenFolderRequested -= OnOpenFolder;
            _viewModel.SectionRequested -= OnSectionRequested;
            _viewModel.PropertyChanged -= OnViewModelChanged;
        }

        _viewModel = DataContext as SettingsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.OpenWebRequested += OnOpenWeb;
            _viewModel.OpenFolderRequested += OnOpenFolder;
            _viewModel.SectionRequested += OnSectionRequested;
            _viewModel.PropertyChanged += OnViewModelChanged;
            _sectionShown = _viewModel.OpensOnSection;
            ShowStep();
        }
    }

    /// <summary>Copies the configuration for an assistant and says so for a moment.</summary>
    private async void OnCopyAssistantConfig(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel settings || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(settings.AssistantConfigText);
        var copied = this.FindControl<TextBlock>("AssistantCopied");
        if (copied is not null)
        {
            copied.IsVisible = true;
            await Task.Delay(TimeSpan.FromSeconds(3));
            copied.IsVisible = false;
        }
    }

    /// <summary>A section asked for by name is shown as its page, not as a line of the list; closed, the settings go back to the list.</summary>
    private void OnSectionRequested(object? sender, EventArgs e)
    {
        _sectionShown = _viewModel?.OpensOnSection == true;
        ShowStep();
        SettingsPages.Offset = default;
        if (!_sectionShown)
        {
            SectionsScroll.Offset = default;
        }
    }

    /// <summary>A fixed project page (the donation page): opened in the browser.</summary>
    private void OnOpenFolder(object? sender, string folder)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            UiTasks.Observe(launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)));
        }
    }

    private void OnOpenWeb(object? sender, Uri page)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            UiTasks.Observe(launcher.LaunchUriAsync(page));
        }
    }

    /// <summary>
    /// Narrow (a phone): one column. The sections are a list; a tap opens the section as a page, Back returns
    /// to the list. Wide: the sections beside the chosen one, as designed.
    /// </summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var paged = e.NewSize.Width < WelcomeView.PagedWidth;
        if (paged == _paged)
        {
            return;
        }

        _paged = paged;
        Classes.Set("paged", paged);
        SettingsSections.Classes.Set("paged", paged);
        ThemeBox.Classes.Set("paged", paged);
        ThemeBox.ItemsPanel = paged ? ThemesInOneRow : ThemesWrapped;
        ThemeBox.Margin = paged ? new Thickness(-3, 0) : default;
        NotificationDetailChoices.Classes.Set("paged", paged);
        ReminderDetailChoices.Classes.Set("paged", paged);
        SettingsColumns.ColumnDefinitions = paged ? new ColumnDefinitions("*") : new ColumnDefinitions("272,*");
        Grid.SetColumn(SectionPane, paged ? 0 : 1);
        if (paged)
        {
            SectionsPane.BorderThickness = default;
            // The list is the page itself on a phone: same surface as the section pages, no grey panel.
            SectionsPane.Bind(Border.BackgroundProperty, SectionsPane.GetResourceObservable("Brush.Surface.Card"));
            SectionsContent.Margin = new Thickness(12, 4, 12, 12);
            SectionHeader.Margin = new Thickness(20, 4, 12, 6);
            SectionBody.Margin = new Thickness(16, 8, 16, 24);
        }
        else
        {
            SectionsPane.BorderThickness = new Thickness(0, 0, 1, 0);
            SectionsPane.Bind(Border.BackgroundProperty, SectionsPane.GetResourceObservable("Brush.Surface.App"));
            SectionsContent.Margin = new Thickness(14, 20, 14, 14);
            SectionHeader.Margin = new Thickness(32, 22, 18, 6);
            SectionBody.Margin = new Thickness(32, 12, 32, 28);
        }

        ShowStep();
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.SelectedSection))
        {
            ShowStep();
        }
    }

    private void ShowStep()
    {
        if ((!_paged || _sectionShown) && _viewModel?.SelectedSection is { } chosen && _waitingPages.Remove(chosen.Section, out var page))
        {
            SectionBody.Children.Add(page);
        }

        SectionsPane.IsVisible = !_paged || !_sectionShown;
        SectionPane.IsVisible = !_paged || _sectionShown;
    }

    private void OnSectionTapped(object? sender, TappedEventArgs e)
    {
        if (_paged && e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
        {
            _sectionShown = true;
            ShowStep();
            SettingsPages.Offset = default;
        }
    }

    public bool GoBack()
    {
        if (!_paged || !_sectionShown)
        {
            return false;
        }

        _sectionShown = false;
        ShowStep();
        return true;
    }

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (!_paged)
        {
            ThemeBox.Focus();
        }
    }
}
