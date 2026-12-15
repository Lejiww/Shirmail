// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>
/// View glue only: selection forwarding between the two folder lists, infinite scrolling, and one
/// child window per message editor or opened message listed by the shell.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const double LoadMoreThreshold = 400;

    private readonly Dictionary<object, Window> _children = [];
    private bool _closingChildren;

    public MainWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS())
        {
            // The title starts where it does in the other windows, after the system's buttons.
            HeaderTitle.Margin = new Thickness(WindowBar.MacTitleInset(), 0, 0, 0);
            HeaderTitle.Padding = default;
        }

        SystemFolderList.SelectionChanged += OnFolderSelectionChanged;
        UserFolderList.SelectionChanged += OnFolderSelectionChanged;
        MessageList.AddHandler(ScrollViewer.ScrollChangedEvent, OnMessageListScrolled);
        MessageList.Items.CollectionChanged += OnMessagesChanged;
        MessageList.Items.CollectionChanged += OnMessagesRemoved;
        AddHandler(GotFocusEvent, (_, e) => _listHadFocus = e.Source is Visual source && (ReferenceEquals(source, MessageList) || MessageList.IsVisualAncestorOf(source)), handledEventsToo: true);
        MessageList.DoubleTapped += OnMessageDoubleTapped;
        MessageList.AddHandler(Button.ClickEvent, OnRowCheckClicked);
        MessageList.AddHandler(PointerPressedEvent, OnMessagePressed, RoutingStrategies.Tunnel);
        MessageList.AddHandler(PointerMovedEvent, OnMessagePointerMoved, RoutingStrategies.Tunnel);
        MessageList.AddHandler(PointerReleasedEvent, (_, _) => _dragPress = null, RoutingStrategies.Tunnel);
        foreach (var folders in new[] { SystemFolderList, UserFolderList })
        {
            DragDrop.SetAllowDrop(folders, true);
            folders.AddHandler(DragDrop.DragEnterEvent, OnFolderDragOver);
            folders.AddHandler(DragDrop.DragOverEvent, OnFolderDragOver);
            folders.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HighlightDropTarget(null));
            folders.AddHandler(DragDrop.DropEvent, OnFolderDrop);
            folders.AddHandler(KeyDownEvent, OnFolderKeyDown, RoutingStrategies.Tunnel);
        }

        // Under the loading screen nothing answers the keyboard either: no shortcut, no focused button.
        AddHandler(KeyDownEvent, (_, e) => e.Handled |= Shell is { IsStarting: true }, RoutingStrategies.Tunnel);
        // A letter typed outside any field (a field takes its text and stops it there) is a shortcut of the mail.
        AddHandler(TextInputEvent, OnShortcutTyped, RoutingStrategies.Bubble);

        // Folders of the other accounts are buttons: Right and Left unfold and fold them, as in the lists.
        NavigationContent.AddHandler(KeyDownEvent, OnOtherFolderKeyDown);

        MessageList.SelectionChanged += (_, _) => Shell?.Mailbox?.SetSelection([.. MessageList.SelectedItems?.OfType<MessageItemViewModel>() ?? []]);
        DataContextChanged += (_, _) =>
        {
            Follow(Shell);
            FollowLayout();
        };
        ContentGrid.SizeChanged += (_, _) => ApplyMessageListWidth();
        ListSplitter.DragCompleted += (_, _) => KeepListSize();
        ListSplitter.KeyUp += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
            {
                KeepListSize();
            }
        };
        SizeChanged += (_, e) =>
        {
            Shell?.OnWidthChanged(e.NewSize.Width);
            ApplyMessageListWidth();
        };
        Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(WarmUpHtmlRenderer, Avalonia.Threading.DispatcherPriority.ApplicationIdle);
        Activated += (_, _) => SetActive(true);
        Deactivated += (_, _) => SetActive(false);
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    private ShellViewModel? _layoutSource;

    private void FollowLayout()
    {
        if (_layoutSource is { } previous)
        {
            previous.LayoutChanged -= OnShellLayoutChanged;
        }

        _layoutSource = Shell;
        if (_layoutSource is { } shell)
        {
            shell.LayoutChanged += OnShellLayoutChanged;
        }

        ApplyLayout();
    }

    private void OnShellLayoutChanged(object? sender, EventArgs e) => ApplyLayout();

    private void KeepListSize()
    {
        if (Shell is not { } shell)
        {
            return;
        }

        if (shell.IsReadingBelow && ContentGrid.RowDefinitions.Count == 2)
        {
            shell.OnMessageListHeightResized(ContentGrid.RowDefinitions[0].ActualHeight);
        }
        else
        {
            shell.OnMessageListResized(ContentGrid.ColumnDefinitions[0].ActualWidth);
        }
    }

    // The message under the list: two rows instead of two columns, the edge between them dragged up or down.
    // Every other layout uses the columns (styles put one pane over both when they alternate).
    private void ApplyLayout()
    {
        var below = Shell?.IsReadingBelow == true;
        if (below)
        {
            if (ContentGrid.RowDefinitions.Count != 2)
            {
                ContentGrid.RowDefinitions.Clear();
                ContentGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                ContentGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
            }

            Grid.SetColumnSpan(MessageListPane, 2);
            Grid.SetRow(ListSplitter, 1);
            Grid.SetColumn(ListSplitter, 0);
            Grid.SetColumnSpan(ListSplitter, 2);
            ListSplitter.ResizeDirection = GridResizeDirection.Rows;
            ListSplitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            ListSplitter.VerticalAlignment = VerticalAlignment.Top;
            ListSplitter.Width = double.NaN;
            ListSplitter.Height = 6;
            ListSplitter.Margin = new Thickness(0, -3, 0, 0);
            Grid.SetRow(ReadingPane, 1);
            Grid.SetColumn(ReadingPane, 0);
            Grid.SetColumnSpan(ReadingPane, 2);
            ReadingPane.BorderThickness = new Thickness(0, 1, 0, 0);
        }
        else
        {
            ContentGrid.RowDefinitions.Clear();
            MessageListPane.ClearValue(Grid.ColumnSpanProperty);
            foreach (var property in new AvaloniaProperty[] { Grid.RowProperty, Grid.ColumnProperty, Grid.ColumnSpanProperty, GridSplitter.ResizeDirectionProperty,
                         HorizontalAlignmentProperty, VerticalAlignmentProperty, WidthProperty, HeightProperty, MarginProperty })
            {
                ListSplitter.ClearValue(property);
            }

            ListSplitter.SetValue(Grid.ColumnProperty, 1);
            ListSplitter.ResizeDirection = GridResizeDirection.Columns;
            ListSplitter.HorizontalAlignment = HorizontalAlignment.Left;
            ListSplitter.Width = 6;
            ListSplitter.Margin = new Thickness(-3, 0, 0, 0);
            ReadingPane.ClearValue(Grid.RowProperty);
            ReadingPane.ClearValue(Grid.ColumnProperty);
            ReadingPane.ClearValue(Grid.ColumnSpanProperty);
            ReadingPane.ClearValue(Border.BorderThicknessProperty);
        }

        ApplyMessageListTemplate();
        ApplyMessageListWidth();
    }

    // The width the user gave the list, kept inside the window: the reading pane never falls under its minimum.
    // In the narrow layout one pane fills both columns, so no minimum applies there.
    private void ApplyMessageListWidth()
    {
        var list = ContentGrid.ColumnDefinitions[0];
        var reading = ContentGrid.ColumnDefinitions[1];
        if (Shell is not { } shell || shell.IsSinglePane || shell.IsReadingBelow)
        {
            list.MinWidth = 0;
            reading.MinWidth = 0;
            list.Width = new GridLength(1, GridUnitType.Star);
            if (Shell?.IsReadingBelow == true && ContentGrid.RowDefinitions.Count == 2)
            {
                ApplyMessageListHeight(Shell);
            }

            return;
        }

        var listMin = Resource("Width.MessageList.Min");
        var readingMin = Resource("Width.ReadingPane.Min");
        list.MinWidth = listMin;
        reading.MinWidth = readingMin;
        var wanted = shell.MessageListWidth > 0
            ? shell.MessageListWidth
            : this.TryFindResource("Width.MessageList", ActualThemeVariant, out var design) && design is GridLength length ? length.Value : listMin;
        var available = ContentGrid.Bounds.Width - readingMin;
        list.Width = new GridLength(Math.Max(listMin, available > 0 ? Math.Min(wanted, available) : wanted));
    }

    // The height the user gave the list above the message, kept inside the window like its width.
    private void ApplyMessageListHeight(ShellViewModel shell)
    {
        var list = ContentGrid.RowDefinitions[0];
        var listMin = Resource("Height.MessageList.Min");
        var readingMin = Resource("Height.ReadingPane.Min");
        list.MinHeight = listMin;
        ContentGrid.RowDefinitions[1].MinHeight = readingMin;
        var wanted = shell.MessageListHeight > 0 ? shell.MessageListHeight : Resource("Height.MessageList");
        var available = ContentGrid.Bounds.Height - readingMin;
        list.Height = new GridLength(Math.Max(listMin, available > 0 ? Math.Min(wanted, available) : wanted));
    }

    private IDataTemplate? _cardTemplate;

    // The table layout shows one line per message, in columns: another row template, and the header of the columns.
    private void ApplyMessageListTemplate()
    {
        _cardTemplate ??= MessageList.ItemTemplate;
        var table = Shell?.IsTable == true;
        var wanted = table && this.TryFindResource("TableRowTemplate", out var resource) && resource is IDataTemplate tableTemplate ? tableTemplate : _cardTemplate;
        if (!ReferenceEquals(MessageList.ItemTemplate, wanted))
        {
            MessageList.ItemTemplate = wanted;
        }
    }

    private double Resource(string key) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is double number ? number : 0;

    // Folder tree from the keyboard: → unfolds (or goes to the first subfolder), ← folds (or goes to the parent).
    private void OnFolderKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not FolderItemViewModel folder || e.KeyModifiers != KeyModifiers.None
            || Shell?.Mailbox is not { } mailbox)
        {
            return;
        }

        var rows = list.Items.OfType<FolderItemViewModel>().ToList();
        if (e.Key == Key.Right && folder.HasChildren)
        {
            if (!folder.IsExpanded)
            {
                folder.ToggleExpandedCommand.Execute(null);
            }
            else if (rows.FirstOrDefault(r => r.Placement.Parent == folder.Folder.Id) is { } child)
            {
                mailbox.SelectedFolder = child;
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            if (folder.HasChildren && folder.IsExpanded)
            {
                folder.ToggleExpandedCommand.Execute(null);
                e.Handled = true;
            }
            else if (folder.Placement.Parent is { } parentId && rows.FirstOrDefault(r => r.Folder.Id == parentId) is { } parent)
            {
                mailbox.SelectedFolder = parent;
                e.Handled = true;
            }
        }
    }

    private void OnOtherFolderKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Source is not Button { DataContext: FolderItemViewModel { HasChildren: true } folder } button
            || !button.Classes.Contains("otherFolder"))
        {
            return;
        }

        if ((e.Key == Key.Right && !folder.IsExpanded) || (e.Key == Key.Left && folder.IsExpanded))
        {
            folder.ToggleExpandedCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// The first HTML message laid out paid for loading the HTML renderer (style sheet parser, fonts):
    /// done once off screen, when the window is idle, on a sample that is never shown.
    /// </summary>
    private void WarmUpHtmlRenderer()
    {
        var label = new TheArtOfDev.HtmlRenderer.Avalonia.HtmlLabel { AutoSize = false, AutoSizeHeightOnly = true, Text = "<table><tr><td><p><b>a</b> b</p></td></tr></table>" };
        if (this.TryFindResource("Html.BaseStylesheet", ActualThemeVariant, out var sheet) && sheet is string css)
        {
            label.BaseStylesheet = css;
        }

        label.Measure(new Avalonia.Size(600, double.PositiveInfinity));
    }

    private void SetActive(bool active)
    {
        if (Shell is { } shell)
        {
            shell.IsWindowActive = active;
        }
    }

    /// <summary>Editors and message windows currently open (for tests and closing).</summary>
    internal IReadOnlyCollection<Window> ChildWindows => _children.Values;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // With the notification-area icon, the close button hides the window: Shirmail keeps running.
        // Quitting from the icon, or the system shutting down, closes it for real.
        if (Shell is { KeepsRunningWhenClosed: true, IsQuitting: false } background
            && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown))
        {
            e.Cancel = true;
            Hide();
            background.OnHiddenToTray();
            base.OnClosing(e);
            return;
        }

        // A move or delete still waiting to be undone is applied before the window closes.
        if (Shell?.Mailbox is { HasPendingRemoval: true } mailbox)
        {
            e.Cancel = true;
            UiTasks.Observe(CloseAfterAsync(mailbox.CommitPendingRemovalAsync()));
            base.OnClosing(e);
            return;
        }

        // Editors close first so their drafts are saved; the main window closes when none is left.
        if (Shell is { ComposeWindows.Count: > 0 } shell)
        {
            e.Cancel = true;
            if (!_closingChildren)
            {
                _closingChildren = true;
                foreach (var editor in shell.ComposeWindows.ToList())
                {
                    UiTasks.Observe(editor.Compose.CloseCommand.ExecuteAsync(null));
                }
            }
        }

        base.OnClosing(e);
    }

    private async Task CloseAfterAsync(Task pending)
    {
        await pending;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        foreach (var child in _children.Values.ToList())
        {
            child.Close();
        }

        Shell?.Dispose();
        base.OnClosed(e);
    }

    private void OnComposeWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnChildrenChanged(e, item =>
    {
        var host = (ComposeWindowViewModel)item;
        var window = new ComposeWindow { DataContext = host };
        host.ActivateRequested += (_, _) => window.Activate();
        return window;
    });

    private void OnEventWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnChildrenChanged(e, item =>
    {
        var model = (EventWindowViewModel)item;
        var window = new EventWindow { DataContext = model };
        model.ActivateRequested += (_, _) => window.Activate();
        return window;
    });

    private void OnMessageWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnChildrenChanged(e, item =>
    {
        var model = (MessageWindowViewModel)item;
        var window = new MessageWindow { DataContext = model };
        model.ActivateRequested += (_, _) => window.Activate();
        return window;
    });

    private void OnSettingsWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnChildrenChanged(e, item =>
    {
        var settings = (SettingsViewModel)item;
        var window = new SettingsWindow { DataContext = settings };
        settings.ActivateRequested += (_, _) =>
        {
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            window.Activate();
        };
        return window;
    });

    /// <summary>A system notification pressed: the main window comes back, even minimized.</summary>
    private void OnShellActivateRequested(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void OnChildrenChanged(NotifyCollectionChangedEventArgs e, Func<object, Window> create)
    {
        foreach (var item in e.OldItems ?? Array.Empty<object>())
        {
            if (_children.Remove(item, out var window))
            {
                switch (window)
                {
                    case ComposeWindow editor:
                        editor.CloseFromEditor();
                        break;
                    case MessageWindow message:
                        message.CloseFromModel();
                        break;
                    case EventWindow eventWindow:
                        eventWindow.CloseFromModel();
                        break;
                    case SettingsWindow settingsWindow:
                        settingsWindow.CloseFromModel();
                        break;
                }
            }
        }

        foreach (var item in e.NewItems ?? Array.Empty<object>())
        {
            var window = create(item);
            _children[item] = window;
            window.Show();
        }

        if (_closingChildren && Shell is { ComposeWindows.Count: 0 })
        {
            Close();
        }
    }

    /// <summary>
    /// The round avatar of a row ticks or unticks that row, keeping the others: a click on it never replaces the
    /// selection, so several messages can be picked with the mouse alone for the actions of the selection.
    /// </summary>
    private void OnRowCheckClicked(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Button { Name: "RowCheck", DataContext: MessageItemViewModel item })
        {
            return;
        }

        e.Handled = true;
        ToggleRowCheck(item);
    }

    /// <summary>Ticks or unticks a row of the message list without touching the other selected rows.</summary>
    internal void ToggleRowCheck(MessageItemViewModel item)
    {
        var index = MessageList.Items.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        if (MessageList.Selection.IsSelected(index))
        {
            MessageList.Selection.Deselect(index);
        }
        else
        {
            MessageList.Selection.Select(index);
        }
    }

    private void OnMessageDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (e.Source is Control { DataContext: MessageItemViewModel item } && Shell is { } shell)
        {
            shell.OpenMessageWindowCommand.Execute(item);
        }
    }

    private void OnFolderSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Shell?.Mailbox is not { } mailbox || e.AddedItems.Count == 0 || e.AddedItems[0] is not FolderItemViewModel folder)
        {
            return;
        }

        // Only one list holds the selection at a time.
        var other = ReferenceEquals(sender, SystemFolderList) ? UserFolderList : SystemFolderList;
        other.SelectedItem = null;

        // Picked by the user (not shown from the mailbox): the mail view shows it, leaving Stacks if it was open.
        if (!_showingFolder)
        {
            Shell?.OnNavigated();
        }

        if (!ReferenceEquals(mailbox.SelectedFolder, folder))
        {
            mailbox.SelectedFolder = folder;
        }
        else if (mailbox.ShowUnsent)
        {
            mailbox.ShowUnsent = false;
        }
    }

    private ShellViewModel? _shell;
    private MailboxViewModel? _mailbox;

    /// <summary>Listens to the shell shown (and its mailbox), and stops listening to the one before.</summary>
    private void Follow(ShellViewModel? shell)
    {
        if (ReferenceEquals(shell, _shell))
        {
            return;
        }

        if (_shell is { } previous)
        {
            previous.ComposeWindows.CollectionChanged -= OnComposeWindowsChanged;
            previous.EventWindows.CollectionChanged -= OnEventWindowsChanged;
            previous.MessageWindows.CollectionChanged -= OnMessageWindowsChanged;
            previous.SettingsWindows.CollectionChanged -= OnSettingsWindowsChanged;
            previous.ActivateRequested -= OnShellActivateRequested;
            previous.SearchFocusRequested -= OnSearchFocusRequested;
            previous.OpenWebRequested -= OnOpenWebRequested;
            previous.PropertyChanged -= OnShellChanged;
        }

        _shell = shell;
        if (shell is not null)
        {
            shell.ComposeWindows.CollectionChanged += OnComposeWindowsChanged;
            shell.EventWindows.CollectionChanged += OnEventWindowsChanged;
            shell.MessageWindows.CollectionChanged += OnMessageWindowsChanged;
            shell.SettingsWindows.CollectionChanged += OnSettingsWindowsChanged;
            shell.ActivateRequested += OnShellActivateRequested;
            shell.SearchFocusRequested += OnSearchFocusRequested;
            shell.OpenWebRequested += OnOpenWebRequested;
            shell.PropertyChanged += OnShellChanged;
        }

        FollowMailbox(shell?.Mailbox);
    }

    private void FollowMailbox(MailboxViewModel? mailbox)
    {
        if (ReferenceEquals(mailbox, _mailbox))
        {
            return;
        }

        if (_mailbox is { } previous)
        {
            previous.PropertyChanged -= OnMailboxChanged;
        }

        _mailbox = mailbox;
        if (mailbox is not null)
        {
            mailbox.PropertyChanged += OnMailboxChanged;
            ShowSelectedFolder(mailbox);
        }
    }

    /// <summary>Subscriptions currently held on the shell and the mailbox (tests).</summary>
    internal (ShellViewModel? Shell, MailboxViewModel? Mailbox) Followed => (_shell, _mailbox);

    private void OnShortcutTyped(object? sender, TextInputEventArgs e)
    {
        if (e.Source is not TextBox && e.Text is { Length: 1 } typed && Shell is { IsStarting: false } shell)
        {
            e.Handled = shell.TryRunShortcut(typed);
        }
    }

    private void OnOpenWebRequested(object? sender, Uri page) => UiTasks.Observe(Launcher.LaunchUriAsync(page));

    private void OnSearchFocusRequested(object? sender, EventArgs e)
    {
        var box = _shell?.IsCalendarShown == true ? CalendarSearchBox : SearchBox;
        box.Focus();
        box.SelectAll();
    }

    private void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Mailbox))
        {
            FollowMailbox(_shell?.Mailbox);
        }
        else if (e.PropertyName == nameof(ShellViewModel.IsStacksShown) && _mailbox is { } mailbox)
        {
            // Stacks is not a folder: no folder looks selected while it is shown, so that any folder clicked
            // (the one shown before included) leads back to the mail.
            ShowSelectedFolder(mailbox);
        }
    }

    private void OnMailboxChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MailboxViewModel.ShowUnsent) && _mailbox is { ShowUnsent: true })
        {
            // "Unsent" picked in the navigation: shown in the mail view.
            _shell?.OnNavigated();
        }

        if (e.PropertyName is nameof(MailboxViewModel.SelectedFolder) or nameof(MailboxViewModel.ShowUnsent) && _mailbox is { } mailbox)
        {
            ShowSelectedFolder(mailbox);
        }
    }

    private bool _showingFolder;

    private void ShowSelectedFolder(MailboxViewModel mailbox)
    {
        var folder = mailbox.ShowUnsent || _shell is { IsStacksShown: true } ? null : mailbox.SelectedFolder;
        _showingFolder = true;
        try
        {
            SystemFolderList.SelectedItem = folder is { IsSystem: true } ? folder : null;
            UserFolderList.SelectedItem = folder is { IsSystem: false } ? folder : null;
        }
        finally
        {
            _showingFolder = false;
        }
    }

    // Drag and drop of messages onto a folder of the navigation.
    private const double DragThreshold = 8;
    private PointerPressedEventArgs? _dragPress;
    private Avalonia.Point _dragStart;
    private IReadOnlyList<MessageItemViewModel> _dragged = [];
    private ListBoxItem? _dropTarget;

    private void OnMessagePressed(object? sender, PointerPressedEventArgs e)
    {
        _dragPress = null;
        if (!e.GetCurrentPoint(MessageList).Properties.IsLeftButtonPressed || e.Source is not Visual source
            || source.FindAncestorOfType<Button>(includeSelf: true) is not null
            || source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not MessageItemViewModel item)
        {
            return;
        }

        // Pressing a row of a larger selection drags the whole selection (the list would otherwise keep only that row).
        var selected = MessageList.SelectedItems?.OfType<MessageItemViewModel>().ToList() ?? [];
        _dragged = e.KeyModifiers == KeyModifiers.None && selected.Count > 1 && selected.Contains(item) ? selected : [item];
        _dragPress = e;
        _dragStart = e.GetPosition(this);
    }

    private void OnMessagePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragPress is not { } press || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var moved = e.GetPosition(this) - _dragStart;
        if (Math.Abs(moved.X) < DragThreshold && Math.Abs(moved.Y) < DragThreshold)
        {
            return;
        }

        _dragPress = null;
        var dragged = _dragged;
        if (dragged.Count > 1)
        {
            MessageList.Selection.Clear();
            foreach (var item in dragged)
            {
                MessageList.Selection.Select(MessageList.Items.IndexOf(item));
            }
        }

        UiTasks.Observe(DragDrop.DoDragDropAsync(press, new MessageDrag(dragged).ToDataTransfer(), DragDropEffects.Move));
    }

    /// <summary>The folder row under a drag, when the dragged messages can be moved there.</summary>
    private static (ListBoxItem Row, FolderItemViewModel Folder, MessageDrag Drag)? DropTarget(DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(MessageDrag.Format) is not { } drag || e.Source is not Visual source
            || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: FolderItemViewModel folder } row
            || !folder.Folder.IsSelectable || drag.Messages.All(m => m.Summary.FolderId == folder.Folder.Id))
        {
            return null;
        }

        return (row, folder, drag);
    }

    private void OnFolderDragOver(object? sender, DragEventArgs e)
    {
        var target = DropTarget(e);
        e.DragEffects = target is null ? DragDropEffects.None : DragDropEffects.Move;
        HighlightDropTarget(target?.Row);
        e.Handled = true;
    }

    private void OnFolderDrop(object? sender, DragEventArgs e)
    {
        HighlightDropTarget(null);
        if (DropTarget(e) is { } target && Shell?.Mailbox is { } mailbox)
        {
            e.DragEffects = DragDropEffects.Move;
            UiTasks.Observe(mailbox.MoveAsync(target.Drag.Messages, target.Folder));
        }

        e.Handled = true;
    }

    private void HighlightDropTarget(ListBoxItem? row)
    {
        _dropTarget?.Classes.Remove("dropTarget");
        _dropTarget = row;
        row?.Classes.Add("dropTarget");
    }

    // The last control focused was in the message list (a removed row takes the focus away without giving it to anything).
    private bool _listHadFocus;
    private bool _focusRestorePending;

    /// <summary>
    /// The focused row leaving the list (deleted, archived, moved) leaves the keyboard nowhere: the row selected
    /// in its place takes the focus, so the list's shortcuts go on with it. Focus held elsewhere is not taken.
    /// </summary>
    private void OnMessagesRemoved(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_listHadFocus || _focusRestorePending
            || e.Action is not (NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Reset))
        {
            return;
        }

        _focusRestorePending = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                _focusRestorePending = false;
                if (!_listHadFocus || Shell is { HasOverlay: true } || !MessageList.IsEffectivelyVisible
                    || FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: true } focused && !ReferenceEquals(focused, this))
                {
                    return;
                }

                var index = MessageList.SelectedIndex;
                if (index >= 0)
                {
                    MessageList.ScrollIntoView(index);
                    (MessageList.ContainerFromIndex(index) ?? MessageList).Focus();
                }
                else
                {
                    MessageList.Focus();
                }
            },
            Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private ScrollViewer? _messageViewer;
    // The row at the top of the view before rows changed above it, and where it stood in the view.
    private MessageItemViewModel? _anchor;
    private double _anchorTop;

    /// <summary>
    /// Scroll anchoring: rows added or removed above what the user is looking at (new mail arriving while
    /// they read further down) shift the offset by what the row on top of the view moved, so the rows on screen
    /// do not move, whatever the heights (rows that start a group are taller). At the very top, new mail simply appears.
    /// </summary>
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_anchor is not null || _messageViewer is not { Offset.Y: > 0 } viewer
            || e.Action is not (NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Remove)
            || TopRow(viewer) is not { } top)
        {
            return;
        }

        var index = e.Action == NotifyCollectionChangedAction.Add ? e.NewStartingIndex : e.OldStartingIndex;
        var topIndex = MessageList.Items.IndexOf(top.Item);
        // A change below the top row, or the top row itself removed (the user deleted it), moves nothing on screen
        // that the list would not move anyway.
        if (index < 0 || topIndex < 0 || index > topIndex
            || (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems?.Contains(top.Item) == true))
        {
            return;
        }

        _anchor = top.Item;
        _anchorTop = top.Y;
        viewer.LayoutUpdated += ApplyAnchorShift;
    }

    /// <summary>The first row whose bottom is inside the view, and the top of that row in the view.</summary>
    private (MessageItemViewModel Item, double Y)? TopRow(ScrollViewer viewer)
    {
        (MessageItemViewModel Item, double Y)? best = null;
        foreach (var container in MessageList.GetRealizedContainers())
        {
            if (container is not { IsVisible: true, DataContext: MessageItemViewModel item } || container.TranslatePoint(default, viewer) is not { } at)
            {
                continue;
            }

            if (at.Y + container.Bounds.Height > 0 && (best is null || at.Y < best.Value.Y))
            {
                best = (item, at.Y);
            }
        }

        return best;
    }

    private void ApplyAnchorShift(object? sender, EventArgs e)
    {
        if (_messageViewer is not { } viewer)
        {
            _anchor = null;
            return;
        }

        viewer.LayoutUpdated -= ApplyAnchorShift;
        var anchor = _anchor;
        _anchor = null;
        if (anchor is not null && MessageList.ContainerFromItem(anchor) is { } container && container.TranslatePoint(default, viewer) is { } at)
        {
            var shift = at.Y - _anchorTop;
            if (Math.Abs(shift) > 0.5)
            {
                viewer.Offset = viewer.Offset.WithY(Math.Max(0, viewer.Offset.Y + shift));
            }
        }
    }

    private void OnMessageListScrolled(object? sender, RoutedEventArgs e)
    {
        if (e is not ScrollChangedEventArgs || Shell?.Mailbox is not { } mailbox || e.Source is not ScrollViewer viewer)
        {
            return;
        }

        _messageViewer = viewer;

        var remaining = viewer.Extent.Height - viewer.Offset.Y - viewer.Viewport.Height;
        if (remaining < LoadMoreThreshold && mailbox.Messages.Count > 0 && mailbox.LoadMoreCommand.CanExecute(null))
        {
            mailbox.LoadMoreCommand.Execute(null);
        }
    }
}
