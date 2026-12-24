// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// The settings of a phone are built ahead and kept, so that they open at once, always on the values in force. Like the
/// other phone tests, these run only when asked for: SHIRMAIL_PHONE_SHOWCASE=1.
/// </summary>
public sealed class PhoneSettingsReadyTests
{
    public static bool Requested => PhoneShowcaseScreenshotTests.Requested;

    private const string NotRequested = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1";

    internal static (UiHarness Harness, ShellViewModel Shell, Window Window, PhoneShellView View) Open()
    {
        var harness = new UiHarness("en", AppTheme.Light, server: ShowcaseScreenshotTests.Mailbox(UiHarness.Now));
        harness.Localizer.DeviceVariant = "phone";
        harness.Localizer.HidesKeyboardShortcuts = true;
        DeviceTraits.IsPhone = true;
        UiHarness.Run(() => harness.AddAccountAsync(ShowcaseScreenshotTests.Persona, ShowcaseScreenshotTests.PersonaAddress));
        harness.Permissions = new TestPermissions { [DevicePermission.Contacts] = DevicePermissionState.Granted };
        var shell = harness.CreateShell();
        var view = new PhoneShellView { DataContext = shell };
        var window = new Window { Content = view, Width = 384, Height = 800 };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window, view);
    }

    internal static void Prepare(PhoneShellView view) =>
        UiHarness.WaitUntil(() => view.AreSettingsPrepared, "settings prepared");

    private static SettingsView Page(PhoneShellView view) =>
        view.GetVisualDescendants().OfType<SettingsView>().Single();

    private static Control Named(PhoneShellView view, string name) =>
        Page(view).GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = NotRequested)]
    public void Built_ahead_the_settings_are_shown_as_they_are_and_kept_once_closed()
    {
        var (harness, shell, window, view) = Open();
        using var _ = harness;
        Prepare(view);
        var page = Page(view);
        var ready = shell.ReadySettings;
        Assert.False(page.IsEffectivelyVisible);
        Assert.False(page.PrepareNextPage()); // every section is already in the view

        var opening = shell.OpenSettingsAsync(null);
        Assert.True(opening.IsCompletedSuccessfully); // nothing is waited for
        Assert.Same(ready, shell.Overlay);
        Assert.True(page.IsEffectivelyVisible);
        Assert.True(page.IsMeasureValid);
        UiHarness.Settle();
        Assert.Equal(1, Named(view, "SettingsCard").Opacity);

        // Left from a section, after a search: opened again, the list of the sections is back.
        ready!.SearchText = "theme";
        ready.Show(SettingsSection.Appearance);
        UiHarness.Settle();
        Assert.True(Named(view, "AppearancePage").IsEffectivelyVisible);
        shell.CloseOverlayCommand.Execute(null);
        UiHarness.Settle();
        Assert.False(page.IsEffectivelyVisible);
        UiHarness.Run(() => shell.OpenSettingsAsync(null));
        UiHarness.Settle();
        Assert.Same(ready, shell.Overlay);
        Assert.Same(page, Page(view));
        Assert.Empty(ready.SearchText);
        Assert.True(Named(view, "SectionsPane").IsEffectivelyVisible);
        Assert.False(Named(view, "SectionPane").IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = NotRequested)]
    public void A_setting_changed_in_the_settings_is_kept_and_one_changed_elsewhere_is_shown()
    {
        var (harness, shell, window, view) = Open();
        using var _ = harness;
        Prepare(view);
        var ready = shell.ReadySettings!;
        UiHarness.Run(() => shell.OpenSettingsAsync(null));
        ready.LoadRemoteImages = !ready.LoadRemoteImages;
        shell.CloseOverlayCommand.Execute(null);
        Assert.Same(ready, shell.ReadySettings);
        UiHarness.WaitUntil(() => harness.Store.Saved?.LoadRemoteImages == ready.LoadRemoteImages, "saved at once");

        harness.Session.Current = harness.Session.Current with { GroupConversations = !ready.GroupConversations };
        Assert.Null(shell.ReadySettings);
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Reading));
        var shown = Assert.IsType<SettingsViewModel>(shell.Overlay);
        Assert.NotSame(ready, shown);
        Assert.Equal(harness.Session.Current.GroupConversations, shown.GroupConversations);
        UiHarness.Settle();
        Assert.Same(shown, Page(view).DataContext);
        Assert.True(Named(view, "ReadingPage").IsEffectivelyVisible);
        window.Close();
    }

    /// <summary>
    /// The list of the accounts waits out of sight with their pictures: one renewed meanwhile is the one shown, and every
    /// line stays whole, even read aloud by the phone at each change.
    /// </summary>
    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = NotRequested)]
    [InlineData(false)]
    [InlineData(true)]
    public void A_picture_renewed_while_the_settings_wait_leaves_every_account_of_the_list_whole(bool readAloud)
    {
        var (harness, shell, window, view) = Open();
        using var _ = harness;
        harness.PictureSource.DomainIcon = AccountPictureUiTests.SquarePng(Colors.SteelBlue);
        UiHarness.Run(() => harness.AddAccountAsync("Shop", "shop@example.org"));
        UiHarness.Run(() => harness.AddAccountAsync("School", "school@example.org"));
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.RefreshAccountPicturesAsync(force: true, CancellationToken.None));
        Prepare(view);
        var reader = readAloud ? new AttentiveReader(window) : null;
        foreach (var color in new[] { Colors.DarkOrange, Colors.SeaGreen, Colors.Purple })
        {
            // Renewed out of sight, then while the page is shown.
            harness.PictureSource.DomainIcon = AccountPictureUiTests.SquarePng(color);
            UiHarness.Run(() => shell.RefreshAccountPicturesAsync(force: true, CancellationToken.None));
            UiHarness.Run(() => shell.OpenSettingsAsync(null));
            reader?.ReadAll();
            shell.ReadySettings!.Show(SettingsSection.Accounts);
            UiHarness.Settle(100);
            reader?.ReadAll();
            AssertWhole(view, shell);

            harness.PictureSource.DomainIcon = AccountPictureUiTests.SquarePng(color, size: 48);
            UiHarness.Run(() => shell.RefreshAccountPicturesAsync(force: true, CancellationToken.None));
            UiHarness.Settle(100);
            reader?.ReadAll();
            AssertWhole(view, shell);
            shell.CloseOverlayCommand.Execute(null);
            UiHarness.Settle(100);
        }

        window.Close();
    }

    private static void AssertWhole(PhoneShellView view, ShellViewModel shell)
    {
        var list = Named(view, "AccountSettingsList");
        Assert.True(list.IsEffectivelyVisible);
        var buttons = list.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(3, buttons.Count);
        Assert.Single(buttons.Select(b => (b.Bounds.Size, b.TranslatePoint(default, view)!.Value.X)).Distinct());
        var pictures = list.GetVisualDescendants().OfType<AccountAvatar>().Select(a => a.Picture).ToList();
        Assert.Equal(shell.Accounts.Select(a => a.Picture), pictures);
        Assert.All(pictures, p => Assert.True(Assert.IsAssignableFrom<IImage>(p).Size.Width > 0));
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = NotRequested)]
    public void Back_goes_through_the_page_in_sight_and_the_settings_come_back_where_they_were()
    {
        var (harness, shell, window, view) = Open();
        using var _ = harness;
        Prepare(view);
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Organize));
        UiHarness.Settle();
        shell.ReadySettings!.OpenCommand.Execute(SettingsLink.Rules);
        UiHarness.WaitUntil(() => shell.Overlay is RulesViewModel, "rules opened from the settings");
        UiHarness.Settle();
        Assert.IsType<RulesViewModel>(shell.Overlay);
        Assert.False(Page(view).IsEffectivelyVisible);

        Assert.True(view.GoBack()); // the rules
        UiHarness.Settle();
        Assert.IsType<SettingsViewModel>(shell.Overlay);
        Assert.True(Named(view, "OrganizePage").IsEffectivelyVisible);
        Assert.True(view.GoBack()); // the section
        UiHarness.Settle();
        Assert.True(Named(view, "SectionsPane").IsEffectivelyVisible);
        Assert.True(view.GoBack()); // the settings
        Assert.Null(shell.Overlay);
        window.Close();
    }
}
