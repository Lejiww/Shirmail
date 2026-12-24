// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Mobile.Controls;

namespace Shirmail.Mobile.Views;

/// <summary>
/// View glue of the phone: the navigation drawer, the system's Back, the pages opened on their own.
/// Every decision stays in <see cref="ShellViewModel"/>; nothing here holds mail data.
/// </summary>
public sealed partial class PhoneShellView : UserControl
{
    private ShellViewModel? _shell;
    private TopLevel? _topLevel;

    public PhoneShellView()
    {
        DialogFit.FillsScreen = true;
        PhonePages.Install();
        InitializeComponent();
        ListFoot.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
            {
                KeepComposeButtonClear();
            }
        };
        // A keyboard plugged into the phone: the shortcuts of the list, as set on a computer (the on-screen keyboard
        // only types in fields, which keep every character).
        Shirmail.Desktop.Shortcuts.ShortcutInput.Attach(MessageList, () => (DataContext as ShellViewModel)?.Shortcuts, () => DataContext,
            scope => (DataContext as ShellViewModel)?.IsShortcutScopeActive(scope, listFocused: true) == true,
            () => DataContext is ShellViewModel { Overlay: null });
        // The page shrinks above the keyboard before the keyboard reports itself open: a field being typed in
        // is brought back into sight on every change of size.
        Root.SizeChanged += (_, _) =>
        {
            if (_topLevel?.FocusManager?.GetFocusedElement() is TextBox)
            {
                BringFocusedIntoView();
            }
        };
        DataContextChanged += (_, _) => Attach(DataContext as ShellViewModel);
        // A folder of the account shown, touched in the menu: its messages, and the menu out of the way.
        foreach (var folders in new[] { SystemFolderList, UserFolderList })
        {
            folders.SelectionChanged += OnFolderSelectionChanged;
            folders.AddHandler(TappedEvent, OnFolderTapped);
        }

        AddHandler(PointerReleasedEvent, OnAnyPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        // Menus and pop-ups open as full-screen pages (template in Phone.axaml): the screen's size, its safe area.
        Control.LoadedEvent.AddClassHandler<MenuFlyoutPresenter>((menu, _) => OnMenuPageLoaded(menu), RoutingStrategies.Direct);
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<MenuFlyoutPresenter>((menu, _) => SizeMenuPage(menu), RoutingStrategies.Direct);
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<ContextMenu>((menu, _) => SizeMenuPage(menu), RoutingStrategies.Direct);
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<FlyoutPresenter>((menu, _) => SizeMenuPage(menu), RoutingStrategies.Direct);
        Control.LoadedEvent.AddClassHandler<ContextMenu>((menu, _) =>
        {
            // Opened by holding a finger down: lifting that finger does not also open what was held.
            _holdOpenedMenu = true;
            // The menu of a row acts on that row, without opening it.
            if (menu.DataContext is MessageItemViewModel row && _shell?.Mailbox is { } mailbox)
            {
                mailbox.MenuTarget = row;
            }
            OnMenuPageLoaded(menu);
        }, RoutingStrategies.Direct);
        // A sub-menu (Move to: the folders) opens as a full-screen page of its own, with Back and a scroll.
        MenuItem.SubmenuOpenedEvent.AddClassHandler<MenuItem>((item, e) =>
        {
            if (ReferenceEquals(e.Source, item))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowSubmenuPage(item));
            }
        }, RoutingStrategies.Bubble);
        AddHandler(PointerPressedEvent, (_, _) => _holdOpenedMenu = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        // What is prepared ahead waits until the fingers and the list are still.
        AddHandler(PointerPressedEvent, (_, _) => NoteMovement(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => NoteMovement(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => NoteMovement(), handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_holdOpenedMenu)
            {
                _holdOpenedMenu = false;
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        // Rows ticked: a tap on another row ticks it too instead of opening it (a sweep still scrolls the list).
        MessageList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _tapStart = e.GetPosition(MessageList);
            if (_shell?.Mailbox is { } mailbox)
            {
                mailbox.MenuTarget = null;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        MessageList.AddHandler(PointerReleasedEvent, OnListReleased, RoutingStrategies.Tunnel);
        Control.LoadedEvent.AddClassHandler<FlyoutPresenter>((flyout, _) => OnMenuPageLoaded(flyout), RoutingStrategies.Direct);
        // From one field to the next with the keyboard already open (Next key, a tap): the new field comes into sight.
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox && _topLevel?.InputPane?.State == InputPaneState.Open)
            {
                BringFocusedIntoView();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The button of a new message goes above what the list says at its foot (what can be undone, a first download): it would cover it.</summary>
    private void KeepComposeButtonClear()
    {
        ComposeFab.ClearValue(MarginProperty);
        if (ListFoot.Bounds.Height > 0)
        {
            var usual = ComposeFab.Margin;
            ComposeFab.Margin = new Thickness(usual.Left, usual.Top, usual.Right, usual.Bottom + ListFoot.Bounds.Height);
        }
    }

    public bool IsDrawerOpen => Drawer.IsVisible;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            // The views shared with the desktop look for the shell on their top level (the window there).
            _topLevel.DataContext = DataContext;
            // No bubble of help under a finger held down: on a phone every button says what it is, and a held
            // finger means "the menu of this", not "what is this".
            ToolTip.SetServiceEnabled(_topLevel, false);
            _topLevel.BackRequested += OnBackRequested;
            if (_topLevel.InsetsManager is { } insets)
            {
                // Content stays clear of the status bar, the camera cut-out and the gesture bar.
                insets.SafeAreaChanged += OnSafeAreaChanged;
                _topLevel.ScalingChanged += OnScalingChanged;
                ApplySafeArea();
            }

            if (_topLevel.InputPane is { } keyboard)
            {
                keyboard.StateChanged += OnKeyboardChanged;
                _topLevel.SizeChanged += OnTopLevelSizeChanged;
            }

            ApplyBarColor();
        }

        PrepareSettingsSoon();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            ApplyBarColor();
        }
    }

    /// <summary>The status and navigation bars take the colour of Shirmail's bars, in the light or the dark theme.</summary>
    private void ApplyBarColor()
    {
        if (_topLevel?.InsetsManager is { } insets
            && this.TryFindResource("Brush.Surface.Card", ActualThemeVariant, out var value) && value is Avalonia.Media.ISolidColorBrush brush)
        {
            insets.SystemBarColor = brush.Color;
        }
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) => ApplySafeArea();

    private void OnScalingChanged(object? sender, EventArgs e) => ApplySafeArea();

    /// <summary>The window took another size (turned, or shrunk above the keyboard by older Android): what is typed stays in sight.</summary>
    private void OnTopLevelSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ApplySafeArea();
        if (_topLevel?.InputPane?.State == InputPaneState.Open)
        {
            BringFocusedIntoView();
        }
    }

    /// <summary>
    /// A touch outside the field being typed in (a button, a box to tick, the page) ends the typing, as on any
    /// phone: the field loses the focus and the keyboard goes away, instead of coming back after every tap.
    /// </summary>
    private void OnAnyPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_topLevel?.FocusManager?.GetFocusedElement() is not TextBox
            || (e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
        {
            return;
        }

        // Once the touch has done its work (a click, a tick): the page itself takes the focus, and with no text
        // field focused the system puts the keyboard away.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Root.Focusable = true;
            Root.Focus();
        });
    }

    private void OnKeyboardChanged(object? sender, InputPaneStateEventArgs e)
    {
        Classes.Set("typing", e.NewState == InputPaneState.Open);
        ApplySafeArea();
        if (e.NewState == InputPaneState.Open)
        {
            BringFocusedIntoView();
        }
        else if (e.NewState == InputPaneState.Closed)
        {
            ReleaseKeyboardRoom();
        }
    }

    /// <summary>
    /// The field being typed in is kept in sight above the keyboard, as soon as the keyboard shows and again once
    /// the page has settled (the page shrinks in a few steps, and the keyboard may report itself late).
    /// </summary>
    private void BringFocusedIntoView()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(RevealFocused, Avalonia.Threading.DispatcherPriority.Background);
        Avalonia.Threading.DispatcherTimer.RunOnce(RevealFocused, TimeSpan.FromMilliseconds(250));
    }

    private void RevealFocused()
    {
        if (_topLevel?.FocusManager?.GetFocusedElement() is TextBox field && field.IsEffectivelyVisible)
        {
            Reveal(field);
        }
    }

    /// <summary>Room left between the field and the top of the keyboard.</summary>
    private const double KeyboardRoom = 24;

    /// <summary>Scroll viewers given room at the bottom while the keyboard is open, with their own padding.</summary>
    private readonly Dictionary<ScrollViewer, Thickness> _keyboardRoom = [];

    /// <summary>
    /// Scrolls the page around the field so that it sits just above the keyboard. Not BringIntoView: a scroll
    /// viewer with nothing to scroll takes that request and stops it there.
    /// </summary>
    private void Reveal(TextBox field)
    {
        var scroller = field.FindAncestorOfType<ScrollViewer>();
        while (scroller?.FindAncestorOfType<ScrollViewer>() is { } outer && scroller.Extent.Height <= scroller.Viewport.Height + 0.5
               && outer.Extent.Height > outer.Viewport.Height + 0.5)
        {
            scroller = outer;
        }

        if (scroller is null || _topLevel is null)
        {
            return;
        }

        // The keyboard's top edge, in the scroll viewer: the page may run under the keyboard, or end above it.
        var keyboardTop = _topLevel.Bounds.Height - KeyboardOverPage();
        var visibleBottom = Math.Min(
            scroller.Viewport.Height,
            _topLevel.TranslatePoint(new Point(0, keyboardTop), scroller)?.Y ?? scroller.Viewport.Height);

        ScrollTo(field, scroller, visibleBottom, _keyboardRoom);
    }

    /// <summary>
    /// Scrolls until the field is above <paramref name="visibleBottom"/>. A short page, whose content fits, gets the
    /// room it lacks at its bottom to scroll its last fields up, and no more: a scroll viewer as tall as its content
    /// grows with that room, and would push what follows it (the text of a message, Send) under the keyboard.
    /// </summary>
    internal static void ScrollTo(TextBox field, ScrollViewer scroller, double visibleBottom, IDictionary<ScrollViewer, Thickness> rooms)
    {
        if (field.TranslatePoint(default, scroller) is not { } at)
        {
            return;
        }

        var bottom = Math.Min(at.Y + field.Bounds.Height, at.Y + visibleBottom - 2 * KeyboardRoom);
        var shift = bottom + KeyboardRoom > visibleBottom ? bottom + KeyboardRoom - visibleBottom
            : at.Y - KeyboardRoom < 0 ? at.Y - KeyboardRoom
            : 0;
        if (shift != 0)
        {
            var missing = scroller.Offset.Y + shift - Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            if (missing > 0.5)
            {
                rooms.TryAdd(scroller, scroller.Padding);
                scroller.Padding += new Thickness(0, 0, 0, missing);
                scroller.UpdateLayout();
            }

            var maximum = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            scroller.Offset = new Vector(scroller.Offset.X, Math.Clamp(scroller.Offset.Y + shift, 0, maximum));
        }
    }

    /// <summary>The keyboard is gone: the pages lose the room they were given for it.</summary>
    private void ReleaseKeyboardRoom()
    {
        foreach (var (scroller, padding) in _keyboardRoom)
        {
            scroller.Padding = padding;
        }

        _keyboardRoom.Clear();
    }

    /// <summary>
    /// The screen Shirmail uses: clear of the system bars and of the keyboard. With the keyboard open, the page
    /// ends at its top edge, so the bar at the bottom of the page (Continue, Send) stays glued just above it.
    /// </summary>
    private void ApplySafeArea()
    {
        if (_topLevel is null)
        {
            return;
        }

        // Drawn under the system bars only when the view covers them (edge to edge); otherwise the system keeps them out.
        var padding = _topLevel.InsetsManager is { DisplayEdgeToEdgePreference: true } insets ? insets.SafeAreaPadding : default;
        Root.Margin = new Thickness(padding.Left, padding.Top, padding.Right, Math.Max(padding.Bottom, KeyboardOverPage()));
    }

    /// <summary>How much of the bottom of the view the open keyboard covers.</summary>
    private double KeyboardOverPage() =>
        _topLevel is { InputPane: { State: InputPaneState.Open } keyboard }
            ? CoveredBottom(_topLevel.Bounds.Height, keyboard.OccludedRect, RunsUnderKeyboard)
            : 0;

    /// <summary>
    /// Whether the view covers the whole screen, the keyboard's place included. Android 15 and later always do so.
    /// Before, the system shrinks the window above the keyboard, unless the view was asked to go edge to edge.
    /// </summary>
    private bool RunsUnderKeyboard =>
        !OperatingSystem.IsAndroid() || OperatingSystem.IsAndroidVersionAtLeast(35)
        || _topLevel?.InsetsManager is { DisplayEdgeToEdgePreference: true };

    /// <summary>
    /// The room to keep at the bottom of a page for the keyboard. In a window already shrunk above it, none: the place
    /// reported for the keyboard is counted from the shrunk window, and would be taken twice.
    /// </summary>
    internal static double CoveredBottom(double pageHeight, Rect keyboard, bool runsUnderKeyboard) =>
        runsUnderKeyboard && keyboard.Height > 0 && keyboard.Top >= 0 ? Math.Max(0, pageHeight - keyboard.Top) : 0;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.BackRequested -= OnBackRequested;
            if (_topLevel.InsetsManager is { } insets)
            {
                insets.SafeAreaChanged -= OnSafeAreaChanged;
                _topLevel.ScalingChanged -= OnScalingChanged;
            }

            if (_topLevel.InputPane is { } keyboard)
            {
                keyboard.StateChanged -= OnKeyboardChanged;
                _topLevel.SizeChanged -= OnTopLevelSizeChanged;
            }

            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// The system's Back (Android button or gesture): the topmost thing closes, one at a time. False when
    /// there is nothing left to close, so that the system sends Shirmail to the background.
    /// </summary>
    public bool GoBack()
    {
        if (_shell is not { } shell)
        {
            return false;
        }

        if (_menuPages.LastOrDefault() is { } menuPage)
        {
            CloseMenuPage(menuPage);
            return true;
        }

        // An open drop-down list closes first, and only it: the page under it stays.
        if (this.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(list => list.IsDropDownOpen) is { } dropDown)
        {
            dropDown.IsDropDownOpen = false;
            return true;
        }

        if (ListSheet.IsVisible)
        {
            CloseListSheet();
            return true;
        }

        if (shell.Mailbox is { IsPicking: true } picking)
        {
            picking.StopPickingCommand.Execute(null);
            return true;
        }

        if (IsDrawerOpen)
        {
            CloseDrawer();
            return true;
        }

        if (shell.HasOverlay)
        {
            GoBackInOverlay(shell);
            return true;
        }

        if (ComposePages.GetVisualDescendants().OfType<PhoneComposePage>().LastOrDefault() is { } compose)
        {
            return compose.GoBack();
        }

        if (shell.MessageWindows.LastOrDefault() is { } message)
        {
            message.CloseCommand.Execute(null);
            return true;
        }

        if (shell.Mailbox is { HasSelection: true } reading)
        {
            reading.CloseReadingCommand.Execute(null);
            return true;
        }

        if (shell.Mailbox is { IsSearchActive: true } searching)
        {
            searching.ClearSearchCommand.Execute(null);
            return true;
        }

        if (shell.IsCalendarShown)
        {
            shell.ShowMailCommand.Execute(null);
            return true;
        }

        return false;
    }

    /// <summary>A page with steps (welcome, settings) goes one step back first; then the page closes.</summary>
    private void GoBackInOverlay(ShellViewModel shell)
    {
        // The settings stay in the view behind the other pages: the page in sight is the one that goes back.
        if (OverlayHost.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c is IStepBack && c.IsEffectivelyVisible) is IStepBack steps && steps.GoBack())
        {
            return;
        }

        shell.CloseOverlayCommand.Execute(null);
    }

    private void OnOverlayBackClick(object? sender, RoutedEventArgs e)
    {
        if (_shell is { HasOverlay: true } shell)
        {
            GoBackInOverlay(shell);
        }
    }

    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (GoBack())
        {
            e.Handled = true;
        }
    }

    private void OnOpenWebRequested(object? sender, Uri page)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            Shirmail.Desktop.Services.UiTasks.Observe(launcher.LaunchUriAsync(page));
        }
    }

    private void Attach(ShellViewModel? shell)
    {
        if (_shell is { } previous)
        {
            previous.PropertyChanged -= OnShellChanged;
            previous.MessageWindows.CollectionChanged -= OnMessageWindowsChanged;
            previous.ComposeWindows.CollectionChanged -= OnPagesChanged;
            previous.OpenWebRequested -= OnOpenWebRequested;
            previous.ActivateRequested -= OnActivateRequested;
        }

        _shell = shell;
        if (shell is null)
        {
            return;
        }

        // One page at a time: the reading page has its Back button, the list fills the screen.
        shell.IsNarrow = true;
        shell.PropertyChanged += OnShellChanged;
        shell.MessageWindows.CollectionChanged += OnMessageWindowsChanged;
        shell.ComposeWindows.CollectionChanged += OnPagesChanged;
        shell.OpenWebRequested += OnOpenWebRequested;
        shell.ActivateRequested += OnActivateRequested;
        if (shell.Mailbox is { } mailbox)
        {
            mailbox.PropertyChanged -= OnMailboxChanged;
            mailbox.PropertyChanged += OnMailboxChanged;
            ShowSelectedFolder(mailbox);
        }

        UpdateLayers();
        ShowOverlay();
        PrepareSettingsSoon();
        if (_topLevel is not null)
        {
            _topLevel.DataContext = shell;
        }
    }

    /// <summary>
    /// Shirmail is asked to show something (a notification was pressed): the menu, the sheet of the list and the
    /// menu pages left open give way, so that what is asked for is in sight.
    /// </summary>
    private void OnActivateRequested(object? sender, EventArgs e)
    {
        foreach (var page in _menuPages.ToList())
        {
            CloseMenuPage(page);
        }

        foreach (var list in this.GetVisualDescendants().OfType<ComboBox>().Where(list => list.IsDropDownOpen).ToList())
        {
            list.IsDropDownOpen = false;
        }

        CloseListSheet();
        CloseDrawer();
    }

    /// <summary>The drawer gets out of the way once the user has gone somewhere.</summary>
    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.IsNarrow) && _shell is { IsNarrow: false } shell)
        {
            shell.IsNarrow = true;
            return;
        }

        if (e.PropertyName is nameof(ShellViewModel.Overlay))
        {
            ShowOverlay();
            PrepareSettingsSoon();
        }

        if (e.PropertyName is nameof(ShellViewModel.ReadySettings) or nameof(ShellViewModel.IsStarting))
        {
            PrepareSettingsSoon();
        }

        if (e.PropertyName is nameof(ShellViewModel.Overlay) or nameof(ShellViewModel.IsCalendarShown) or nameof(ShellViewModel.CurrentAccount))
        {
            CloseDrawer();
        }

        if (e.PropertyName is nameof(ShellViewModel.Mailbox) && _shell?.Mailbox is { } mailbox)
        {
            mailbox.PropertyChanged -= OnMailboxChanged;
            mailbox.PropertyChanged += OnMailboxChanged;
            ShowSelectedFolder(mailbox);
            CloseDrawer();
        }
    }

    /// <summary>
    /// The page asked for: the settings as kept ready, any other one built now. A page gets the Back arrow; a short
    /// question is a dialog over a scrim; the welcome has its own steps.
    /// </summary>
    private void ShowOverlay()
    {
        var overlay = _shell?.Overlay;
        var alert = PhonePages.IsAlert(overlay);
        if (overlay is SettingsViewModel settings)
        {
            FillSettingsPage(settings);
        }

        // Nothing over the list: the host is hidden as a whole, and the settings in it stay as laid out.
        SettingsHost.IsVisible = overlay is null or SettingsViewModel;
        OverlayContent.Content = overlay is null or SettingsViewModel ? null : BuildPage(overlay, alert);
        OverlayHost.Classes.Set("alert", alert);
        OverlayBar.IsVisible = !alert && overlay is not WelcomeViewModel;
    }

    private void OnMailboxChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MailboxViewModel.SelectedFolder) or nameof(MailboxViewModel.ShowUnsent))
        {
            if (sender is MailboxViewModel mailbox)
            {
                ShowSelectedFolder(mailbox);
            }

            CloseDrawer();
        }
    }

    private void OnFolderSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_shell?.Mailbox is not { } mailbox || e.AddedItems.Count == 0 || e.AddedItems[0] is not FolderItemViewModel folder)
        {
            return;
        }

        // Only one list holds the selection at a time.
        (ReferenceEquals(sender, SystemFolderList) ? UserFolderList : SystemFolderList).SelectedItem = null;
        Open(mailbox, folder);
    }

    // The folder already open, touched again: the list shows it (and the menu closes), as for any other folder.
    private void OnFolderTapped(object? sender, TappedEventArgs e)
    {
        if (_shell?.Mailbox is { } mailbox && e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is FolderItemViewModel folder)
        {
            Open(mailbox, folder);
            CloseDrawer();
        }
    }

    private static void Open(MailboxViewModel mailbox, FolderItemViewModel folder)
    {
        if (!ReferenceEquals(mailbox.SelectedFolder, folder))
        {
            mailbox.SelectedFolder = folder;
        }
        else if (mailbox.ShowUnsent)
        {
            mailbox.ShowUnsent = false;
        }
    }

    // The folder open is the one highlighted in the menu.
    private void ShowSelectedFolder(MailboxViewModel mailbox)
    {
        var folder = mailbox.ShowUnsent ? null : mailbox.SelectedFolder;
        SystemFolderList.SelectedItem = folder is { IsSystem: true } ? folder : null;
        UserFolderList.SelectedItem = folder is { IsSystem: false } ? folder : null;
    }

    private void OnPagesChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        // Once the pages' containers exist.
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateLayers, Avalonia.Threading.DispatcherPriority.Loaded);

    /// <summary>
    /// Only the page on top is shown. Pages fill the screen, so nothing under them is lost; and a web view of
    /// the system (a message, the editor) draws over everything of the application while its page is shown.
    /// </summary>
    private void UpdateLayers()
    {
        if (_shell is not { } shell)
        {
            return;
        }

        var composing = shell.ComposeWindows.Count > 0;
        BaseLayer.IsVisible = !composing && shell.MessageWindows.Count == 0;
        MessagePages.IsVisible = !composing;
        ShowLastOnly(MessagePages);
        ShowLastOnly(ComposePages);
    }

    private static void ShowLastOnly(ItemsControl pages)
    {
        var containers = pages.GetRealizedContainers().ToList();
        for (var i = 0; i < containers.Count; i++)
        {
            containers[i].IsVisible = i == containers.Count - 1;
        }
    }

    /// <summary>A message page asked to close (Back, or its own button): it leaves the stack and is released.</summary>
    private void OnMessageWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPagesChanged(sender, e);
        foreach (var item in e.NewItems?.OfType<MessageWindowViewModel>() ?? [])
        {
            item.CloseRequested += OnMessageCloseRequested;
        }
    }

    private void OnMessageCloseRequested(object? sender, EventArgs e)
    {
        if (sender is MessageWindowViewModel model && _shell is { } shell)
        {
            model.CloseRequested -= OnMessageCloseRequested;
            shell.MessageWindows.Remove(model);
            model.Dispose();
        }
    }

    private void OnMenuClick(object? sender, RoutedEventArgs e) => OpenDrawer();

    /// <summary>A context menu opened during the touch now under way.</summary>
    private bool _holdOpenedMenu;
    private Point _tapStart;

    private void OnListReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_shell?.Mailbox is not { IsPicking: true } mailbox || e.Source is not Visual source
            || source.FindAncestorOfType<PhoneMessageRow>(includeSelf: true) is not { HoldsPart: false, Item: { } item })
        {
            return;
        }

        var moved = e.GetPosition(MessageList) - _tapStart;
        if (Math.Abs(moved.X) < 12 && Math.Abs(moved.Y) < 12)
        {
            e.Handled = true;
            mailbox.TogglePickCommand.Execute(item);
        }
    }

    private void OnPickMoveClick(object? sender, RoutedEventArgs e)
    {
        PickMoveTargets.IsVisible = !PickMoveTargets.IsVisible;
        PickMoveChevron.RenderTransform = PickMoveTargets.IsVisible ? new Avalonia.Media.RotateTransform(180) : null;
    }

    /// <summary>Move, in the bottom bar of the rows ticked: the sheet shows only the folders they can go to.</summary>
    private void OnBottomMoveClick(object? sender, RoutedEventArgs e)
    {
        PickQuickActions.IsVisible = false;
        PickMove.IsVisible = false;
        PickMoveCaption.IsVisible = true;
        PickMoveTargets.IsVisible = true;
        ListSheet.IsVisible = true;
        ListSheetBack.Focus();
    }

    /// <summary>Menus and pop-ups shown as pages, the last one on top.</summary>
    private readonly List<Control> _menuPages = [];

    private void OnMenuPageLoaded(Control page)
    {
        if (_topLevel is null || IsFieldMenu(page))
        {
            return;
        }

        page.Width = _topLevel.Bounds.Width;
        page.Height = _topLevel.Bounds.Height;
        page.MaxWidth = double.PositiveInfinity;
        page.MaxHeight = double.PositiveInfinity;
        ((TemplatedControl)page).Padding = MenuPagePadding();
        // Each opening starts at the top of the menu, not where the last one was left scrolled.
        if (page.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroller)
        {
            scroller.Offset = default;
        }

        GuardAgainstSweeps(page);
        ShowMenuHeader(page);
        if (!_menuPages.Contains(page))
        {
            if (_menuPages.Count == 0)
            {
                HideNativeViews();
            }

            _menuPages.Add(page);
            page.Unloaded += (_, _) =>
            {
                _menuPages.Remove(page);
                if (_menuPages.Count == 0)
                {
                    ShowNativeViews();
                }
            };
        }

        if (page.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PhoneMenuBack") is { } back)
        {
            back.Click -= OnMenuPageBack;
            back.Click += OnMenuPageBack;
        }
    }

    /// <summary>
    /// A menu page starts under the status bar but runs down behind the gesture bar (or the buttons), whatever the
    /// shell's own margins: its last entry stays clear of it.
    /// </summary>
    private Thickness MenuPagePadding()
    {
        var margin = Root.Margin;
        var bars = _topLevel?.InsetsManager?.SafeAreaPadding ?? default;
        return new Thickness(margin.Left, margin.Top, margin.Right, Math.Max(margin.Bottom, bars.Bottom));
    }

    // The head of a menu page: the message, the messages ticked, the folder or the account its entries act on.
    private static void ShowMenuHeader(Control page)
    {
        if (page.GetVisualDescendants().OfType<ContentControl>().FirstOrDefault(c => c.Name == "PhoneMenuHeader") is not { } header)
        {
            return;
        }

        var owner = page switch
        {
            ContextMenu menu => menu.Parent as Control ?? menu.PlacementTarget,
            _ => page.GetLogicalAncestors().OfType<Popup>().FirstOrDefault()?.PlacementTarget
                ?? (page.Parent as Popup)?.PlacementTarget,
        };
        var content = MenuHeaders.For(page.DataContext, owner);
        header.Content = content;
        header.IsVisible = content is not null;
    }

    /// <summary>The bar of a field held down (cut, copy, paste) keeps its own size, above the field.</summary>
    private static bool IsFieldMenu(Control page) => page.Classes.Contains("textEdit");

    /// <summary>
    /// The size of the screen given to a menu as soon as its template is applied, before it is first drawn: never a
    /// small box beside the finger, even for one frame.
    /// </summary>
    private void SizeMenuPage(Control page)
    {
        if (_topLevel is null || IsFieldMenu(page))
        {
            return;
        }

        page.Width = _topLevel.Bounds.Width;
        page.Height = _topLevel.Bounds.Height;
        page.MaxWidth = double.PositiveInfinity;
        page.MaxHeight = double.PositiveInfinity;
        if (page is FlyoutPresenter { Content: Control content })
        {
            FillMenuPage(content, page.Width);
            if (content is ScrollViewer { Content: Control scrolled } scroller)
            {
                scroller.MaxHeight = double.PositiveInfinity;
                FillMenuPage(scrolled, page.Width);
            }
        }
    }

    /// <summary>
    /// What a computer shows in a box of a fixed width, often wider than a phone: it takes the width of the page,
    /// which scrolls it.
    /// </summary>
    private static void FillMenuPage(Control content, double pageWidth)
    {
        if (content.Width > pageWidth / 2)
        {
            content.Width = double.NaN;
        }
    }

    /// <summary>
    /// The entries of a sub-menu shown as a page of their own: its title on top, one row per entry. Choosing a row
    /// runs the entry and closes the page and the menu it came from.
    /// </summary>
    private void ShowSubmenuPage(MenuItem item)
    {
        var entries = Enumerable.Range(0, item.ItemCount).Select(item.ContainerFromIndex).OfType<MenuItem>().ToList();
        item.IsSubMenuOpen = false;
        if (entries.Count == 0)
        {
            return;
        }

        var rows = new StackPanel { Spacing = 0 };
        if (MenuHeaders.ForChoices(item.Header as string, _shell?.Mailbox) is { } head)
        {
            // Under the page's own padding: the head spans the width, as on the other menu pages.
            head.Margin = new Thickness(-16, -8, -16, 4);
            rows.Children.Add(head);
        }

        var page = new Flyout { Content = rows, Placement = PlacementMode.Center };
        foreach (var entry in entries)
        {
            var label = new TextBlock { Text = entry.Header?.ToString(), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            var line = new DockPanel();
            if (entry.DataContext is FolderItemViewModel folder)
            {
                var icon = new Shirmail.Desktop.Icons.IconView { Kind = folder.Icon, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
                // Each folder in its colour, as in the Move list of a computer's toolbar.
                Shirmail.Desktop.Controls.ThemeBrush.SetForeground(icon, folder.IconBrushKey);
                line.Children.Add(icon);
            }

            line.Children.Add(label);
            var row = new Button
            {
                Classes = { "sheetRow" },
                Content = line,
                Margin = new Thickness(-16, 0),
                IsEnabled = entry.IsEnabled,
            };
            AutomationProperties.SetName(row, entry.Header?.ToString());
            row.Click += (_, _) =>
            {
                page.Hide();
                CloseMenusOf(item);
                if (entry.Command is { } command && command.CanExecute(entry.CommandParameter))
                {
                    command.Execute(entry.CommandParameter);
                }
            };
            rows.Children.Add(row);
        }

        page.ShowAt(Root);
    }

    /// <summary>
    /// The title of the list, touched: a page with every inbox (all of them together, then each address), the one
    /// shown ticked. One touch shows another, without going through the menu.
    /// </summary>
    private void OnListSwitchClick(object? sender, RoutedEventArgs e)
    {
        if (_shell is not { } shell || Localizer.Current is not { } localizer)
        {
            return;
        }

        var mailbox = shell.Mailbox;
        var rows = new StackPanel();
        var head = MenuHeaders.Head(null, localizer["list.switch.title"], localizer["list.switch.detail"]);
        head.Margin = new Thickness(-16, -8, -16, 4);
        rows.Children.Add(head);
        var page = new Flyout { Content = rows, Placement = PlacementMode.Center };

        void Add(Control badge, string title, string detail, bool current, Action choose)
        {
            badge.Margin = new Thickness(0, 0, 14, 0);
            var lines = new StackPanel { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            lines.Children.Add(new TextBlock { Text = title, FontWeight = current ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
            if (detail.Length > 0)
            {
                lines.Children.Add(new TextBlock { Text = detail, Classes = { "caption" } });
            }

            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            line.Children.Add(badge);
            Grid.SetColumn(lines, 1);
            line.Children.Add(lines);
            if (current)
            {
                var tick = new Shirmail.Desktop.Icons.IconView { Kind = Shirmail.Desktop.Icons.IconKind.Check, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                Shirmail.Desktop.Controls.ThemeBrush.SetForeground(tick, "Brush.Primary");
                Grid.SetColumn(tick, 2);
                line.Children.Add(tick);
            }

            var row = new Button { Classes = { "sheetRow" }, Content = line, Margin = new Thickness(-16, 0), MinHeight = 64 };
            AutomationProperties.SetName(row, detail.Length > 0 ? title + localizer["menu.header.separator"] + detail : title);
            row.Click += (_, _) =>
            {
                page.Hide();
                choose();
            };
            rows.Children.Add(row);
        }

        if (shell.HasSeveralAccounts)
        {
            Add(
                MenuHeaders.FolderBadge(Shirmail.Desktop.Icons.IconKind.Inbox, "Brush.Primary"),
                localizer["nav.allInboxes"],
                shell.AllInboxesUnreadText,
                mailbox is { IsUnified: true } && mailbox.TitleIcon == Shirmail.Desktop.Icons.IconKind.Inbox && !mailbox.IsSearchActive,
                () => shell.ShowAllInboxesCommand.Execute(null));
        }

        foreach (var account in shell.Accounts)
        {
            var inbox = mailbox is { IsUnified: false } && mailbox.Account.Id == account.Account.Id
                ? mailbox.SystemFolders.FirstOrDefault(f => f.Folder.Role == Shirmail.Domain.Mail.SpecialFolder.Inbox)
                : null;
            Add(
                MenuHeaders.Avatar(account.Initial, account.AvatarBrushKey),
                account.Address,
                account.UnreadText,
                inbox is not null && ReferenceEquals(mailbox!.SelectedFolder, inbox) && !mailbox.ShowUnsent && !mailbox.IsSearchActive,
                () =>
                {
                    if (inbox is not null)
                    {
                        // The address shown: back to its inbox, from any of its folders or a search.
                        if (mailbox!.IsSearchActive)
                        {
                            mailbox.ClearSearchCommand.Execute(null);
                        }

                        mailbox.ShowUnsent = false;
                        mailbox.SelectedFolder = inbox;
                    }
                    else
                    {
                        shell.SelectAccountCommand.Execute(account);
                    }
                });
        }

        page.ShowAt(Root);
    }

    // The menus a sub-menu came from close with it.
    private static void CloseMenusOf(MenuItem item)
    {
        foreach (var menu in item.GetLogicalAncestors().OfType<MenuBase>())
        {
            menu.Close();
        }
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> _sweepGuarded = [];

    /// <summary>
    /// A finger that scrolled a menu page and is lifted over an entry does not choose that entry: only a tap does.
    /// </summary>
    private void GuardAgainstSweeps(Control page)
    {
        if (_sweepGuarded.TryGetValue(page, out _))
        {
            return;
        }

        _sweepGuarded.Add(page, new object());
        var start = default(Point);
        page.AddHandler(PointerPressedEvent, (_, e) => start = e.GetPosition(page), RoutingStrategies.Tunnel, handledEventsToo: true);
        page.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var moved = e.GetPosition(page) - start;
            if ((Math.Abs(moved.X) > 12 || Math.Abs(moved.Y) > 12)
                && e.Source is Visual source && source.FindAncestorOfType<MenuItem>(includeSelf: true) is not null)
            {
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Web views hidden while a menu page covers them, with what to undo.</summary>
    private readonly List<IDisposable> _hiddenNativeViews = [];

    /// <summary>A native view paints over everything Shirmail draws: it steps aside under a menu page.</summary>
    private void HideNativeViews()
    {
        if (_topLevel is null)
        {
            return;
        }

        foreach (var web in _topLevel.GetVisualDescendants().OfType<NativeWebView.Controls.NativeWebView>().Where(w => w.IsVisible))
        {
            if (web.SetValue(IsVisibleProperty, false, Avalonia.Data.BindingPriority.Animation) is { } undo)
            {
                _hiddenNativeViews.Add(undo);
            }
        }
    }

    private void ShowNativeViews()
    {
        foreach (var undo in _hiddenNativeViews)
        {
            undo.Dispose();
        }

        _hiddenNativeViews.Clear();
    }

    private void OnMenuPageBack(object? sender, RoutedEventArgs e)
    {
        if (sender is Control back && _menuPages.LastOrDefault(p => p.IsVisualAncestorOf(back)) is { } page)
        {
            CloseMenuPage(page);
        }
    }

    /// <summary>Closes a menu page (its flyout or context menu); a sub-menu goes back to its menu.</summary>
    private static void CloseMenuPage(Control page)
    {
        switch (page)
        {
            case MenuBase menu:
                menu.Close();
                break;
            case FlyoutPresenter flyout when flyout.FindLogicalAncestorOfType<Popup>() is { } popup:
                popup.IsOpen = false;
                break;
        }
    }

    private void OnListMoreClick(object? sender, RoutedEventArgs e)
    {
        ListSheet.IsVisible = true;
        ListSortNewest.Focus();
    }

    /// <summary>A choice is made: the sheet goes away (the command of the row runs on its own).</summary>
    private void OnListSheetChoice(object? sender, RoutedEventArgs e) => CloseListSheet();

    private void CloseListSheet()
    {
        if (ListSheet.IsVisible)
        {
            ListSheet.IsVisible = false;
            PickMoveTargets.IsVisible = false;
            PickMoveChevron.RenderTransform = null;
            PickQuickActions.IsVisible = true;
            PickMove.IsVisible = true;
            PickMoveCaption.IsVisible = false;
            ListMoreButton.Focus(NavigationMethod.Directional);
        }
    }

    private void OnDrawerBackClick(object? sender, RoutedEventArgs e) => CloseDrawer();

    private void OnListSheetBackClick(object? sender, RoutedEventArgs e) => CloseListSheet();

    private void OpenDrawer()
    {
        Drawer.IsVisible = true;
        NavigationPane.Focus(NavigationMethod.Directional);
    }

    private void CloseDrawer()
    {
        if (Drawer.IsVisible)
        {
            Drawer.IsVisible = false;
            MenuButton.Focus(NavigationMethod.Directional);
        }
    }
}
