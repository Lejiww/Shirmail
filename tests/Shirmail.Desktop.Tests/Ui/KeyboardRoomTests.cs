// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The room a phone page keeps for the keyboard, with a screen of 780 and a keyboard of 300.</summary>
public sealed class KeyboardRoomTests
{
    [Fact]
    public void A_page_running_under_the_keyboard_ends_at_its_top_edge() =>
        Assert.Equal(324, PhoneShellView.CoveredBottom(780, new Rect(0, 456, 360, 300), runsUnderKeyboard: true));

    [Fact]
    public void A_window_already_shrunk_above_the_keyboard_keeps_all_its_page() =>
        Assert.Equal(0, PhoneShellView.CoveredBottom(480, new Rect(0, 180, 360, 300), runsUnderKeyboard: false));

    [Fact]
    public void A_keyboard_that_covers_nothing_takes_no_room()
    {
        Assert.Equal(0, PhoneShellView.CoveredBottom(780, new Rect(0, 780, 360, 0), runsUnderKeyboard: true));
        Assert.Equal(0, PhoneShellView.CoveredBottom(480, new Rect(0, 500, 360, 300), runsUnderKeyboard: true));
    }

    /// <summary>The page of a new message on a phone, as tall as what is left above the keyboard.</summary>
    [AvaloniaTheory]
    [InlineData(366, 1, 0)]
    [InlineData(296, 1, 0)]
    [InlineData(366, 1.3, 0)]
    [InlineData(366, 1, 12)]
    public void The_text_and_Send_stay_above_the_keyboard_while_a_field_is_filled(double height, double textScale, int recipients)
    {
        var phone = DeviceTraits.IsPhone;
        using var harness = new UiHarness();
        try
        {
            DeviceTraits.IsPhone = true;
            harness.Appearance.Apply(new UserPreferences { TextScale = textScale });
            UiHarness.Run(harness.AddAccountAsync);
            var account = UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single();
            var compose = new ComposeViewModel(account, harness.Composer.CreateNew(account), ComposeKind.New, harness.Composer, harness.Send, harness.Files,
                new HtmlComposeTests.NoFeedback(), harness.Localizer, new HtmlEditorSupport(true, "editor.html", "profile"));
            compose.To = string.Concat(Enumerable.Range(1, recipients).Select(i => $"someone{i}@example.org, "));
            // The message comes after the view is shown: the web view, which cannot run here, is not started and the text stays formatted.
            var view = new ComposeView();
            var window = new Window { Content = view, Width = 328, Height = height };
            window.Show();
            view.DataContext = compose;
            UiHarness.Settle(50);
            Assert.True(compose.IsFormatted);

            var page = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "ComposePage");
            var rooms = new Dictionary<ScrollViewer, Thickness>();
            foreach (var name in new[] { "ToRecipients", "SubjectBox", "ToRecipients" })
            {
                var part = view.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);
                var field = part as TextBox ?? part.GetVisualDescendants().OfType<TextBox>().First();
                field.Focus();
                // As the shell does: at once, then again when the page has settled.
                PhoneShellView.ScrollTo(field, page, page.Viewport.Height, rooms);
                UiHarness.Settle(50);
                PhoneShellView.ScrollTo(field, page, page.Viewport.Height, rooms);
                UiHarness.Settle(50);

                var footer = Place(view, "ComposeFooter");
                Assert.True(footer.Bottom <= height + 0.5, $"{name}: Send ends at {footer.Bottom} of {height}");
                Assert.True(Place(view, "FormattedEditor").Height >= ComposeView.PhoneTextRoom - 8, $"{name}: {Place(view, "FormattedEditor").Height} left to the text");
                var top = field.TranslatePoint(default, page)!.Value.Y;
                Assert.True(top >= -0.5 && top <= page.Viewport.Height - 20, $"{name}: typed at {top}, {field.Bounds.Height} tall, in {page.Viewport.Height} of {page.Extent.Height}, scrolled by {page.Offset.Y}");
            }

            window.Close();
        }
        finally
        {
            harness.Appearance.Apply(new UserPreferences());
            DeviceTraits.IsPhone = phone;
        }
    }

    /// <summary>A page that fits on the screen has nothing to scroll: its last field still comes above the keyboard.</summary>
    [AvaloniaFact]
    public void The_last_field_of_a_short_page_comes_above_the_keyboard()
    {
        var field = new TextBox { Height = 40, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom };
        var page = new ScrollViewer { Content = new Border { Height = 600, Child = field } };
        var window = new Window { Content = page, Width = 360, Height = 600 };
        window.Show();
        UiHarness.Settle(50);
        var rooms = new Dictionary<ScrollViewer, Thickness>();

        PhoneShellView.ScrollTo(field, page, 300, rooms);
        UiHarness.Settle(50);

        Assert.True(field.TranslatePoint(new Point(0, 40), page)!.Value.Y <= 300);
        Assert.Equal(default, Assert.Single(rooms).Value);
        window.Close();
    }

    private static Rect Place(Control view, string name)
    {
        var control = view.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);
        return new Rect(control.TranslatePoint(default, view)!.Value, control.Bounds.Size);
    }
}
