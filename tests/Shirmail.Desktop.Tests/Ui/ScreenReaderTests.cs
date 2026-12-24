// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// What a screen reader finds on a page: everything that can be pressed says what it does, and a page that is covered by
/// another one is not read under it.
/// </summary>
public sealed class ScreenReaderTests
{
    private static readonly HashSet<AutomationControlType> Pressed =
    [
        AutomationControlType.Button, AutomationControlType.CheckBox, AutomationControlType.RadioButton, AutomationControlType.ListItem,
        AutomationControlType.TabItem, AutomationControlType.Hyperlink, AutomationControlType.MenuItem, AutomationControlType.SplitButton,
    ];

    /// <summary>What a screen reader goes through, in its order.</summary>
    private static IEnumerable<ControlAutomationPeer> Read(AutomationPeer peer) =>
        peer.GetChildren().SelectMany(c => c is ControlAutomationPeer own ? Read(c).Prepend(own) : Read(c));

    private static List<ControlAutomationPeer> Read(Control root) => [.. Read(ControlAutomationPeer.CreatePeerForElement(root))];

    private static bool Reads(Control root, string name) => Read(root).Exists(p => p.Owner.Name == name);

    /// <summary>The parts of the framework inside a control (the arrows of a scroll bar) have no name to give.</summary>
    private static bool IsOurs(Control control) => control.TemplatedParent is null or ContentControl { TemplatedParent: null };

    private readonly List<string> _unnamed = [];

    private void AssertAllNamed() => Assert.True(_unnamed.Count == 0, string.Join(Environment.NewLine, _unnamed));

    /// <summary>Notes what does not say what it does on this page: told for every page at once.</summary>
    private void Note(Control root, string page)
    {
        var read = Read(root).Where(p => p.Owner.IsEffectivelyVisible).ToList();
        _unnamed.AddRange(read
            .Where(p => p.IsControlElement() && Pressed.Contains(p.GetAutomationControlType()) && IsOurs(p.Owner))
            .Select(p => (p.Owner, Name: (string?)p.GetName()))
            .Concat(read.Where(p => p.Owner is ComboBox { IsEditable: false }).SelectMany(Choices))
            .Where(p => SaysNothing(p.Name))
            .Select(p => $"{page}: {p.Owner.GetType().Name} {p.Owner.Name} \"{p.Name}\" in {string.Join(" < ", p.Owner.GetVisualAncestors().OfType<Control>().Select(a => a.Name).Where(n => n is { Length: > 0 } && !n.StartsWith("PART_", StringComparison.Ordinal)).Take(3))}")
            .Distinct());
    }

    private static bool SaysNothing(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.Contains("Avalonia.", StringComparison.Ordinal) || name.Contains("Shirmail.", StringComparison.Ordinal)
        || name.Contains(" { ", StringComparison.Ordinal) || name.Any(c => c is >= '\ue000' and <= '\uf8ff');

    /// <summary>A closed list tells the choice in force, taken from the choice itself and not from what is drawn: each of its choices can be that one.</summary>
    private static IEnumerable<(Control Owner, string? Name)> Choices(ControlAutomationPeer list) =>
        ((ComboBox)list.Owner).Items.Select(i => (list.Owner, i is ComboBoxItem item ? item.Content?.ToString() : i?.ToString()));

    [AvaloniaFact]
    public void Everything_that_can_be_pressed_says_what_it_does()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.AddAccountAsync("Shop", "shop@example.org"));
        UiHarness.Run(() => harness.Templates.SaveAsync(TemplatesUiTests.New("Thanks", "Thank you!"), CancellationToken.None));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.Mailbox!.SelectedMessage = shell.Mailbox.Messages[0];
        UiHarness.Settle();
        Note(window, "Main window");

        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(shell.CurrentAccount));
        var account = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        foreach (var page in account.Tabs)
        {
            account.SelectedTab = page;
            UiHarness.Settle();
            Note(window, "Account, " + page.Section);
        }

        shell.CloseOverlayCommand.Execute(null);
        ReadEveryPage(shell, window, window);
        shell.OpenCommandBarCommand.Execute(null);
        UiHarness.Settle();
        Assert.True(Reads(window, "CommandList"));
        Note(window, "Commands");
        shell.CloseOverlayCommand.Execute(null);

        UiHarness.Run(() => shell.OpenSettingsAsync(null));
        UiHarness.Settle();
        var settings = UiHarness.SettingsWindowOr(window);
        foreach (var section in ((SettingsViewModel)settings.DataContext!).Sections.Select(s => s.Section).ToList())
        {
            ((SettingsViewModel)settings.DataContext!).Show(section);
            UiHarness.Settle();
            Note(settings, "Settings, " + section);
        }

        window.Close();
        AssertAllNamed();
    }

    /// <summary>Every page of the shell, one after the other, then a message to write and the calendar.</summary>
    private void ReadEveryPage(ShellViewModel shell, Window window, Control root)
    {
        void Page<T>(Func<Task> open)
        {
            UiHarness.Run(open);
            UiHarness.WaitUntil(() => shell.Overlay is T, typeof(T).Name);
            UiHarness.Settle();
            Note(root, typeof(T).Name);
            shell.CloseOverlayCommand.Execute(null);
            UiHarness.WaitUntil(() => shell.Overlay is null, typeof(T).Name + " closed");
        }

        Page<AccountsSettingsViewModel>(() => shell.OpenAccountsCommand.ExecuteAsync(null));
        Page<AddAccountViewModel>(() => { shell.OpenAddAccountCommand.Execute(null); return Task.CompletedTask; });
        Page<RulesViewModel>(() => shell.OpenRulesAsync(null));
        Page<TemplatesViewModel>(() => shell.OpenTemplatesCommand.ExecuteAsync(null));
        Page<SendersViewModel>(() => shell.OpenSendersCommand.ExecuteAsync(null));
        Page<CleanupViewModel>(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        Page<SnoozedViewModel>(() => shell.OpenSnoozedCommand.ExecuteAsync(null));

        shell.NewMessageCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count > 0, "a message to write");
        UiHarness.Settle();
        Note(window is Views.MainWindow main ? main.ChildWindows.OfType<Views.ComposeWindow>().Single() : root, "New message");
        shell.ComposeWindows[0].Compose.CloseCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 0, "message closed");

        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        UiHarness.Settle();
        Note(root, "Calendar");
        shell.ShowMailCommand.Execute(null);
        UiHarness.Settle();
    }

    [AvaloniaFact]
    public void A_window_under_a_dialog_is_not_read()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Settle();
        Assert.True(Reads(window, "MessageList"));

        UiHarness.Run(() => shell.OpenAccountsCommand.ExecuteAsync(null));
        UiHarness.Settle();
        Assert.False(Reads(window, "MessageList"));
        Assert.True(Reads(window, "OverlayHost"));

        shell.CloseOverlayCommand.Execute(null);
        UiHarness.Settle();
        Assert.Null(shell.Overlay);
        Assert.True(Reads(window, "MessageList"));
        window.Close();
    }

    public static bool Requested => PhoneShowcaseScreenshotTests.Requested;

    private const string NotRequested = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1";

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = NotRequested)]
    public void On_a_phone_the_page_in_sight_is_the_only_one_read_and_each_of_its_buttons_says_what_it_does()
    {
        var (harness, shell, window, view) = PhoneSettingsReadyTests.Open();
        using var _ = harness;
        PhoneSettingsReadyTests.Prepare(view);
        void Look(string page, string inSight, params string[] covered)
        {
            UiHarness.Settle();
            Assert.True(Reads(window, inSight), page + " is not read");
            Assert.DoesNotContain(covered, name => Reads(window, name));
            Note(window, page);
        }

        Look("Mail", "MainPage");
        Press(view, "MenuButton");
        Look("Folders", "Drawer", "MainPage");
        Assert.True(view.GoBack());
        Press(view, "ListMoreButton");
        Look("Actions of the list", "ListSheet", "MainPage");
        Assert.True(view.GoBack());
        shell.Mailbox!.SelectedMessage = shell.Mailbox.Messages[0];
        Look("Message", "ReadingPage", "MainPage");
        shell.Mailbox.SelectedMessage = null;

        UiHarness.Run(() => shell.OpenSettingsAsync(null));
        Look("Settings", "OverlayHost", "MainPage");
        foreach (var section in shell.ReadySettings!.Sections.Select(s => s.Section).ToList())
        {
            shell.ReadySettings.Show(section);
            Look("Settings, " + section, "OverlayHost", "MainPage");
        }

        shell.CloseOverlayCommand.Execute(null);
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(shell.CurrentAccount));
        var account = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        foreach (var page in account.Tabs)
        {
            account.SelectedTab = page;
            Look("Account, " + page.Section, "OverlayHost", "MainPage");
        }

        shell.CloseOverlayCommand.Execute(null);
        ReadEveryPage(shell, window, window);
        Look("Mail again", "MainPage", "OverlayHost", "Drawer", "ListSheet", "ReadingPage");
        window.Close();
        AssertAllNamed();
    }

    private static void Press(PhoneShellView view, string button) =>
        view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == button).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}
