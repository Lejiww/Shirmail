// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A row of the list: sender, subject and the beginning of the message, in three densities, and its quick actions.</summary>
public sealed class MessageRowUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window, ListBox List) Open(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = new UiHarness(language, theme);
        harness.Server.Add("Archive", Shirmail.Domain.Mail.SpecialFolder.Archive);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window, UiHarness.Find<ListBox>(window, "MessageList"));
    }

    private static List<TextBlock> Previews(ListBox list) =>
        [.. list.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "RowPreview")];

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Each_row_shows_the_beginning_of_its_message_in_the_density_chosen(AppTheme theme, string language)
    {
        var (harness, shell, window, list) = Open(theme, language);
        using var _ = harness;
        var row = shell.Mailbox!.Messages.First(m => m.HasPreview);
        UiHarness.Pump();

        var shown = Previews(list).Where(t => t.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(shown);
        Assert.Contains(shown, t => t.Text == row.Preview);
        Assert.All(shown, t => Assert.Equal(1, t.MaxLines));
        UiHarness.Capture(window, $"list-preview-comfortable-{theme.ToString().ToLowerInvariant()}-{language}");

        foreach (var density in new[] { UiDensity.Spacious, UiDensity.Compact })
        {
            harness.Session.Current = harness.Session.Current with { Density = density, Preview = density == UiDensity.Spacious ? PreviewLines.Two : PreviewLines.One };
            harness.Appearance.Apply(harness.Session.Current);
            UiHarness.Pump();
            var lines = density == UiDensity.Spacious ? 2 : 1;
            Assert.All(Previews(list).Where(t => t.IsEffectivelyVisible), t => Assert.Equal(lines, t.MaxLines));
            Assert.Equal(lines == 2, shell.ShowsTwoLinePreview);
            UiHarness.Capture(window, $"list-preview-{density.ToString().ToLowerInvariant()}-{theme.ToString().ToLowerInvariant()}-{language}");
        }

        // Turned off in the settings: sender and subject only.
        harness.Session.Current = harness.Session.Current with { Preview = PreviewLines.Off, Density = UiDensity.Comfortable };
        harness.Appearance.Apply(harness.Session.Current);
        UiHarness.Pump();
        Assert.DoesNotContain(Previews(list), t => t.IsEffectivelyVisible);

        // Without sender pictures, the rows start with the name.
        harness.Session.Current = harness.Session.Current with { SenderPictures = false };
        UiHarness.Pump();
        Assert.DoesNotContain(list.GetVisualDescendants().OfType<Button>(), b => b.Name == "RowCheck" && b.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void The_quick_actions_of_a_row_act_on_that_row_without_opening_it()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "first message open");
        var opened = mailbox.SelectedMessage;

        // Every row carries its buttons; they show on hover.
        Assert.Contains(list.GetVisualDescendants().OfType<Button>(), b => b.Name == "RowArchive");
        Assert.All(list.GetVisualDescendants().OfType<Border>().Where(p => p.Name == "RowActions"), p => Assert.False(p.IsVisible));

        // The pointer over the third row: its buttons show, and only its own.
        var hovered = list.GetVisualDescendants().OfType<ListBoxItem>().First(i => ReferenceEquals(i.DataContext, mailbox.Messages[2]));
        window.MouseMove(hovered.TranslatePoint(new Point(hovered.Bounds.Width / 2, hovered.Bounds.Height / 2), window)!.Value);
        UiHarness.Pump();
        var shownActions = list.GetVisualDescendants().OfType<Border>().Where(p => p.Name == "RowActions" && p.IsVisible).ToList();
        Assert.Single(shownActions);
        Assert.Same(mailbox.Messages[2], shownActions[0].DataContext);
        UiHarness.Capture(window, "list-row-hover-actions");

        var other = mailbox.Messages[2];
        var wasUnread = other.IsUnread;
        UiHarness.Run(() => mailbox.ToggleReadRowCommand.ExecuteAsync(other));
        Assert.NotEqual(wasUnread, other.IsUnread);
        Assert.Equal(harness.Localizer[other.IsUnread ? "list.row.markRead" : "list.row.markUnread"], other.ReadToggleText);
        Assert.Same(opened, mailbox.SelectedMessage);
        Assert.Null(mailbox.MenuTarget);

        var subject = other.Subject;
        UiHarness.Run(() => mailbox.ArchiveRowCommand.ExecuteAsync(other));
        UiHarness.WaitUntil(() => mailbox.Messages.All(m => m.Subject != subject), "row archived");
        Assert.Same(opened, mailbox.SelectedMessage);
        Assert.Contains(opened!, mailbox.Messages);

        var third = mailbox.Messages[3];
        var thirdSubject = third.Subject;
        UiHarness.Run(() => mailbox.DeleteRowCommand.ExecuteAsync(third));
        UiHarness.WaitUntil(() => mailbox.Messages.All(m => m.Subject != thirdSubject), "row deleted");
        Assert.Same(opened, mailbox.SelectedMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void A_quick_action_on_a_row_of_a_selection_acts_on_the_whole_selection()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        list.Selection.Clear();
        list.Selection.Select(1);
        list.Selection.Select(2);
        UiHarness.Pump();
        Assert.True(mailbox.HasMultipleSelection);
        var subjects = mailbox.SelectedMessages.Select(m => m.Subject).ToList();

        UiHarness.Run(() => mailbox.ArchiveRowCommand.ExecuteAsync(mailbox.SelectedMessages[0]));

        UiHarness.WaitUntil(() => mailbox.Messages.All(m => !subjects.Contains(m.Subject)), "selection archived");
        window.Close();
    }
}
