// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class CleanupView : UserControl, IStepBack
{
    private const double MaxCardWidth = 1000;
    private CleanupViewModel? _page;

    public CleanupView()
    {
        InitializeComponent();
        if (DeviceTraits.IsPhone)
        {
            ArrangeForPhone();
        }
    }

    /// <summary>
    /// On a phone, no tabs: the first page holds the title, the account, the space used and the sections as a
    /// list, each with what it is for; a section opens as a page of its own, and Back returns to the list. A page
    /// scrolls as a whole (only the progress of a task stays at the bottom); each label goes above its list, the
    /// actions of a sender under its name, the two charts of the report one under the other.
    /// </summary>
    private void ArrangeForPhone()
    {
        CleanupCard.Classes.Add("phone");
        var layout = (Grid)CleanupCard.Child!;

        CleanupHeader.Margin = new Thickness(16, 4, 16, 6);
        CleanupHeader.RowDefinitions = new RowDefinitions("Auto,Auto");
        Grid.SetRow(CleanupAccount, 1);
        Grid.SetColumn(CleanupAccount, 0);
        Grid.SetColumnSpan(CleanupAccount, 3);
        CleanupAccount.MinWidth = 0;
        CleanupAccount.HorizontalAlignment = HorizontalAlignment.Stretch;
        CleanupAccount.Margin = new Thickness(0, 12, 0, 0);

        QuotaRow.Margin = new Thickness(16, 8, 16, 4);
        QuotaTrack.Width = PhoneQuotaWidth;
        ((LengthConverter)Resources["QuotaLength"]!).Unit = PhoneQuotaWidth;
        ((LengthConverter)Resources["ReportLength"]!).Unit = PhoneReportWidth;

        CleanupBody.Margin = new Thickness(16, 12, 16, 8);
        CleanupBody.MinHeight = 0;
        // The lists grow with the page, which scrolls them: a list scrolling inside a scrolling page fights the finger.
        foreach (var scroller in CleanupBody.GetLogicalDescendants().OfType<ScrollViewer>())
        {
            scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        }

        OldMailPanel.MaxWidth = double.PositiveInfinity;
        OldMailPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        var oldRows = OldMailGrid.Children.ToList();
        OldMailGrid.ColumnDefinitions = new ColumnDefinitions("*");
        OldMailGrid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto");
        OldMailGrid.RowSpacing = 6;
        foreach (var child in oldRows)
        {
            Grid.SetRow(child, (Grid.GetRow(child) * 2) + Grid.GetColumn(child));
            Grid.SetColumn(child, 0);
            if (child is ComboBox combo)
            {
                combo.MinWidth = 0;
                combo.HorizontalAlignment = HorizontalAlignment.Stretch;
                combo.Margin = new Thickness(0, 0, 0, 8);
            }
        }

        LargeSize.MinWidth = 150;

        // A new automatic clean-up: its folder, its age and its action one under the other, full width.
        var policyChoices = (Panel)PolicyFolder.Parent!;
        foreach (var choice in policyChoices.Children.OfType<Layoutable>())
        {
            choice.MinWidth = 0;
            choice.HorizontalAlignment = choice is ComboBox ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        }

        var policyParent = (Panel)policyChoices.Parent!;
        var stacked = new StackPanel();
        var index = policyParent.Children.IndexOf(policyChoices);
        policyParent.Children.RemoveAt(index);
        foreach (var choice in policyChoices.Children.ToList())
        {
            policyChoices.Children.Remove(choice);
            stacked.Children.Add(choice);
        }

        policyParent.Children.Insert(index, stacked);

        ReportColumns.ColumnDefinitions = new ColumnDefinitions("*");
        ReportColumns.RowDefinitions = new RowDefinitions("Auto,Auto");
        Grid.SetRow(ReportUnread, 1);
        Grid.SetColumn(ReportUnread, 0);
        ReportUnread.Margin = new Thickness(0, 20, 0, 0);

        CleanupFooter.Margin = new Thickness(16, 8, 16, 12);
        CleanupFooter.MinHeight = 0;
        // Shown only with a task running or its result: an empty strip would take room from the page.
        CleanupFooter.Bind(IsVisibleProperty, new MultiBinding
        {
            Converter = BoolConverters.Or,
            Bindings =
            {
                new Binding(nameof(CleanupViewModel.IsWorking)),
                new Binding(nameof(CleanupViewModel.ResultText)) { Converter = StringConverters.IsNotNullOrEmpty },
            },
        });

        // The list of sections: the title, the account, the space used, then the sections.
        CleanupTabs.IsVisible = false;
        CleanupTabsLine.IsVisible = false;
        foreach (var part in new Control[] { CleanupHeader, QuotaRow, CleanupBody, AnalysisInvite, SectionList, SectionHeading })
        {
            ((Panel)part.Parent!).Children.Remove(part);
        }

        SectionList.IsVisible = true;
        _home.Children.Add(CleanupHeader);
        _home.Children.Add(QuotaRow);
        _home.Children.Add(SectionList);

        // A section: its name, then what it shows; the invitation to analyse comes under what the section shows
        // without it (the search of large mail), not over it.
        SectionHeading.IsVisible = true;
        AnalysisInvite.Margin = new Thickness(16);
        _section.Children.Add(SectionHeading);
        _section.Children.Add(CleanupBody);
        _section.Children.Add(AnalysisInvite);

        _scroller = new ScrollViewer { Content = _home, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _scroller.ScrollChanged += (_, _) => RememberPlace();
        layout.RowDefinitions = new RowDefinitions("*,Auto");
        layout.Children.Insert(0, _scroller);
        Grid.SetRow(CleanupFooter, 1);
    }

    private readonly StackPanel _home = new();
    private readonly StackPanel _section = new();
    private ScrollViewer? _scroller;

    /// <summary>
    /// A section of the list is touched: it opens as a page once its command has chosen it (the command runs after
    /// this event, and a row taken off the page would lose the model its command is bound to).
    /// </summary>
    private void OnSectionClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowPage(_section));

    /// <summary>Back on a section returns to the list of sections.</summary>
    public bool GoBack()
    {
        if (_scroller is null || !ReferenceEquals(_scroller.Content, _section))
        {
            return false;
        }

        ShowPage(_home);
        return true;
    }

    private void ShowPage(StackPanel page)
    {
        if (_scroller is not null)
        {
            _scroller.Content = page;
            _scroller.Offset = default;
            RememberPlace();
        }
    }

    /// <summary>
    /// Where the phone's page stands (the section open, how far it is scrolled), kept with its model: the page is
    /// built again when a dialog has covered it (a confirmation), and must come back where it was, not to the list.
    /// </summary>
    private sealed class Place
    {
        public bool InSection { get; set; }

        public Vector Offset { get; set; }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CleanupViewModel, Place> Places = new();

    private bool _restoring;

    private void RememberPlace()
    {
        if (_scroller is null || _page is null || _restoring)
        {
            return;
        }

        var place = Places.GetOrCreateValue(_page);
        place.InSection = ReferenceEquals(_scroller.Content, _section);
        place.Offset = _scroller.Offset;
    }

    private void RestorePlace()
    {
        if (_scroller is null || _page is null || !Places.TryGetValue(_page, out var place) || !place.InSection)
        {
            return;
        }

        _restoring = true;
        _scroller.Content = _section;
        // Once the section is laid out, its length allows the offset it had.
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                _scroller.Offset = place.Offset;
                _restoring = false;
            },
            Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Apply, beside the list of a sender's actions (a phone): the action chosen runs for that sender.</summary>
    private void OnSenderApply(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_page is null || sender is not Button { DataContext: SenderRowViewModel row, Parent: Grid pick }
            || pick.Children.OfType<ComboBox>().FirstOrDefault() is not { SelectedItem: ComboBoxItem { Tag: string action } } list)
        {
            return;
        }

        System.Windows.Input.ICommand? command = action switch
        {
            "unsubscribe" => _page.UnsubscribeCommand,
            "archive" => _page.ArchiveSenderCommand,
            "trash" => _page.TrashSenderCommand,
            "read" => _page.MarkSenderReadCommand,
            "block" => _page.BlockSenderCommand,
            _ => null,
        };
        list.SelectedItem = null;
        if (command?.CanExecute(row) == true)
        {
            command.Execute(row);
        }
    }

    private const double PhoneQuotaWidth = 240;
    private const double PhoneReportWidth = 130;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null)
        {
            _page.OpenWebRequested -= OnOpenWeb;
        }

        _page = DataContext as CleanupViewModel;
        if (_page is not null)
        {
            _page.OpenWebRequested += OnOpenWeb;
            RestorePlace();
        }
    }

    /// <summary>An unsubscribe page, already confirmed: opened in the browser.</summary>
    private void OnOpenWeb(object? sender, Uri page)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            UiTasks.Observe(launcher.LaunchUriAsync(page));
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        DialogFit.Set(CleanupCard, WidthProperty, DialogFit.Length(availableSize.Width, MaxCardWidth));
        return base.MeasureOverride(availableSize);
    }
}
