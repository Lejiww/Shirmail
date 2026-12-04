// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The formatted editor's toolbar and the barriers around its page (the web view itself cannot run headless).</summary>
public sealed partial class HtmlEditorViewUiTests
{
    private static readonly Uri Page = new(Path.Combine(Path.GetTempPath(), "app", "editor", "editor.html"));

    [Theory]
    [InlineData("editor.html", true)]
    [InlineData("editor.js", true)]
    [InlineData("other.js", false)]
    [InlineData("../reader/reader.js", false)]
    public void The_editor_page_loads_only_its_own_files(string relative, bool allowed)
    {
        var uri = new Uri(Page, relative);
        Assert.Equal(allowed, HtmlEditorView.IsEditorResource(uri, Page));
    }

    [Fact]
    public void The_editor_page_loads_data_uris_and_nothing_from_the_network()
    {
        Assert.True(HtmlEditorView.IsEditorResource(new Uri("data:image/png;base64,AQID"), Page));
        Assert.False(HtmlEditorView.IsEditorResource(new Uri("https://example.org/editor.js"), Page));
        Assert.False(HtmlEditorView.IsEditorResource(null, Page));
    }

    [AvaloniaFact]
    public void Formatting_buttons_expose_the_state_of_the_editor_and_a_click_does_not_decide_it()
    {
        using var harness = new UiHarness();
        var view = new HtmlEditorView();
        var window = new Window { Content = view, Width = 800, Height = 400 };
        window.Show();
        UiHarness.Pump();

        using (var state = JsonDocument.Parse("""{"bold":true,"bulletList":true,"canUndo":true}"""))
        {
            view.ApplyState(state.RootElement);
        }

        Assert.True(view.BoldTool.IsChecked);
        Assert.True(view.BulletListTool.IsChecked);
        Assert.False(view.ItalicTool.IsChecked);
        Assert.False(view.LinkTool.IsChecked);
        Assert.True(view.UndoTool.IsEnabled);

        // No editor page answers here: the click leaves the state as the page last reported it.
        var point = view.ItalicTool.TranslatePoint(new Avalonia.Point(view.ItalicTool.Bounds.Width / 2, view.ItalicTool.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        UiHarness.Pump();
        Assert.False(view.ItalicTool.IsChecked);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("en", "Black", "Yellow")]
    [InlineData("fr", "Noir", "Jaune")]
    public void Colour_swatches_are_named_in_the_users_language(string language, string firstColour, string firstHighlight)
    {
        using var harness = new UiHarness(language);
        var view = new HtmlEditorView();
        var window = new Window { Content = view };
        window.Show();
        UiHarness.Pump();

        var colours = view.ColorSwatches.Children.Select(AutomationProperties.GetName).ToList();
        var highlights = view.HighlightSwatches.Children.Select(AutomationProperties.GetName).ToList();
        Assert.Equal(8, colours.Count);
        Assert.Equal(4, highlights.Count);
        Assert.Equal(firstColour, colours[0]);
        Assert.Equal(firstHighlight, highlights[0]);
        Assert.DoesNotContain(colours.Concat(highlights), name => string.IsNullOrEmpty(name) || name.StartsWith('#') || name.StartsWith('['));
        window.Close();
    }

    [AvaloniaFact]
    public void The_editor_page_gets_the_colours_of_the_current_theme()
    {
        Dictionary<string, string> ColoursIn(AppTheme theme)
        {
            using var harness = new UiHarness(theme: theme);
            var view = new HtmlEditorView();
            var window = new Window { Content = view };
            window.Show();
            UiHarness.Pump();
            var colours = view.EditorColors();
            window.Close();
            return colours;
        }

        var light = ColoursIn(AppTheme.Light);
        var dark = ColoursIn(AppTheme.Dark);

        string[] names = ["text", "muted", "surface", "border", "link", "quote", "selection", "html-background", "html-text"];
        Assert.Equal(names.Order(), light.Keys.Order());
        Assert.Equal(names.Order(), dark.Keys.Order());
        Assert.All(light.Values.Concat(dark.Values), value => Assert.Matches(CssColour(), value));
        Assert.NotEqual(light["surface"], dark["surface"]);
        Assert.NotEqual(light["text"], dark["text"]);
    }

    [Fact]
    public void Script_results_are_read_as_content_whatever_type_they_claim()
    {
        var content = EditorMessage.ParseScriptResult(JsonSerializer.Serialize("""{"type":"attach","html":"<p>x</p>","text":"x"}"""));
        Assert.Equal(("content", "<p>x</p>", "x"), (content!.Type, content.Html, content.Text));
        Assert.Null(EditorMessage.ParseScriptResult(JsonSerializer.Serialize("[1]")));
    }

    // Same rule as the editor page applies to the colours it receives.
    [GeneratedRegex(@"^rgba\(\d{1,3},\d{1,3},\d{1,3},(?:0|1|0?\.\d{1,3})\)$")]
    private static partial Regex CssColour();
}
