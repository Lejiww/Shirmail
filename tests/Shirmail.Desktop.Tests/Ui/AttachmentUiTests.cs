// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class AttachmentUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window, MailboxViewModel Mailbox) OpenFirstMessage()
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        return (harness, shell, window, mailbox);
    }

    [AvaloniaFact]
    public void Save_all_is_a_single_stop_for_the_keyboard_and_screen_readers()
    {
        var (harness, _, window, _) = OpenFirstMessage();
        using var _ = harness;
        UiHarness.Pump();
        var link = UiHarness.Find<Avalonia.Controls.Button>(window, "SaveAllButton");
        var icon = UiHarness.Find<Avalonia.Controls.Button>(window, "SaveAllIconButton");

        Assert.True(link.IsTabStop);
        Assert.False(icon.IsTabStop);
        Assert.Equal(Avalonia.Automation.AccessibilityView.Raw, Avalonia.Automation.AutomationProperties.GetAccessibilityView(icon));
        Assert.Same(link.Command, icon.Command);
        window.Close();
    }

    [AvaloniaFact]
    public void Saving_an_attachment_writes_it_where_the_user_chose()
    {
        var (harness, shell, window, mailbox) = OpenFirstMessage();
        using var _ = harness;
        var pdf = mailbox.Reading.Attachments.First();

        UiHarness.Run(() => mailbox.Reading.SaveAttachmentCommand.ExecuteAsync(pdf));

        Assert.Equal("Cahier_des_charges.pdf", harness.Files.SavedName);
        Assert.Equal("content of part 2", System.Text.Encoding.UTF8.GetString(harness.Files.Saved!.ToArray()));
        Assert.Equal("Cahier_des_charges.pdf saved.", shell.StatusMessage);

        // The message came in one request: its attachments' part numbers are asked when saving, matched by position.
        Assert.All(mailbox.Reading.Content!.Attachments, a => Assert.Null(a.PartSpecifier));
        UiHarness.Run(() => mailbox.Reading.SaveAttachmentCommand.ExecuteAsync(mailbox.Reading.Attachments[1]));
        Assert.Equal("Exemple_site.jpg", harness.Files.SavedName);
        Assert.Equal("content of part 3", System.Text.Encoding.UTF8.GetString(harness.Files.Saved!.ToArray()));
        window.Close();
    }

    [AvaloniaFact]
    public void A_folder_that_refuses_the_file_is_said_without_crashing()
    {
        var (harness, shell, window, mailbox) = OpenFirstMessage();
        using var _ = harness;
        var pdf = mailbox.Reading.Attachments.First();

        harness.Files.SaveFails = new UnauthorizedAccessException("read-only");
        UiHarness.Run(() => mailbox.Reading.SaveAttachmentCommand.ExecuteAsync(pdf));
        Assert.Equal(harness.Localizer.Format("attachment.failed", ("name", pdf.FileName)), shell.StatusMessage);

        harness.Files.SaveFails = new IOException("disk full");
        UiHarness.Run(() => mailbox.Reading.SaveAllAttachmentsCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer.Format("attachment.failed", ("name", pdf.FileName)), shell.StatusMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void Download_all_writes_every_attachment_into_the_chosen_folder()
    {
        var (harness, shell, window, mailbox) = OpenFirstMessage();
        using var _ = harness;

        UiHarness.Run(() => mailbox.Reading.SaveAllAttachmentsCommand.ExecuteAsync(null));

        Assert.Equal(["Cahier_des_charges.pdf", "Exemple_site.jpg"], harness.Files.FolderFiles.Keys.Order());
        Assert.Equal("2 attachments saved.", shell.StatusMessage);
        window.Close();
    }

    [Theory]
    [InlineData("invoice.exe", true)]
    [InlineData("script.PS1", true)]
    [InlineData("macro.docm", true)]
    [InlineData("photo.jpg", false)]
    [InlineData("report.pdf", false)]
    public void Executable_types_are_flagged(string name, bool risky) =>
        Assert.Equal(risky, AttachmentDownloads.IsPotentiallyExecutable(name));

    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window, MailboxViewModel Mailbox) OpenMessageWith(bool webView, params AttachmentInfo[] attachments)
    {
        var harness = new UiHarness();
        if (webView)
        {
            harness.WebView = new Services.HtmlEditorSupport(true, "editor.html", Path.GetTempPath(), "reader.html");
        }

        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Fichiers", "Voici les fichiers.", UiHarness.Now, attachment: true, attachments: attachments);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.Subject == "Fichiers");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        return (harness, shell, window, mailbox);
    }

    /// <summary>
    /// A reading pane whose web view is usable: headless, the window's web view never starts (the pane
    /// falls back to the built-in renderer), so this one is not attached to a view.
    /// </summary>
    private static ReadingViewModel WebReading(MailboxViewModel mailbox)
    {
        var reading = mailbox.CreateReading();
        UiHarness.Run(() => reading.ShowAsync(mailbox.SelectedMessage, CancellationToken.None));
        Assert.True(reading.UsesWebView);
        return reading;
    }

    [AvaloniaFact]
    public void Opening_a_pdf_shows_it_in_place_of_the_message_until_back()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Devis.pdf", "application/pdf", 2048, "2"));
        using var _ = harness;
        using var reading = WebReading(mailbox);
        var pdf = reading.Attachments.Single();

        UiHarness.Run(() => reading.OpenAttachmentCommand.ExecuteAsync(pdf));

        // A temporary copy, shown by the web view: nothing in Downloads, no other application.
        Assert.True(reading.IsPreviewing);
        Assert.Equal("Devis.pdf", reading.Preview!.FileName);
        var copy = Assert.Single(harness.Files.Created);
        Assert.Equal(copy.Key, reading.Preview.Address!.LocalPath);
        Assert.Equal("content of part 2", System.Text.Encoding.UTF8.GetString(copy.Value.ToArray()));
        Assert.Empty(harness.Files.Launched);

        // Back to the message: the copy is deleted.
        reading.ClosePreviewCommand.Execute(null);
        Assert.False(reading.IsPreviewing);
        Assert.Equal([copy.Key], harness.Files.DeletedPreviews);
        window.Close();
    }

    [AvaloniaFact]
    public void Opening_the_same_pdf_again_asks_nothing_from_the_server()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Devis.pdf", "application/pdf", 2048, "2"));
        using var _ = harness;
        using var reading = WebReading(mailbox);

        for (var time = 1; time <= 3; time++)
        {
            UiHarness.Run(() => reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments[0]));
            Assert.True(reading.Preview is { IsOpening: false, Address: not null });
            reading.ClosePreviewCommand.Execute(null);
        }

        Assert.Equal(["2"], harness.Server.PartRequests);
        window.Close();
    }

    [AvaloniaFact]
    public void A_slow_attachment_says_it_is_opening_then_shows()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Devis.pdf", "application/pdf", 2048, "2"));
        using var _ = harness;
        using var reading = WebReading(mailbox);
        var arrives = new TaskCompletionSource();
        harness.Server.PartDelay = arrives.Task;

        var opened = reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments[0]);
        UiHarness.WaitUntil(() => reading.IsPreviewing, "said to be opening");
        Assert.True(reading.Preview!.IsOpening);
        Assert.Equal("Opening Devis.pdf…", reading.PreviewOpeningText);

        // As the body of the reading pane shows it.
        window.Close();
        var body = new Views.MessageContentView { Part = Views.MessagePart.Body, DataContext = reading };
        var frame = new Avalonia.Controls.Window { Width = 900, Height = 640, Content = body };
        frame.Show();
        UiHarness.Settle(100);
        Assert.True(UiHarness.Find<Avalonia.Controls.TextBlock>(frame, "PreviewOpeningText").IsEffectivelyVisible);
        Assert.False(UiHarness.Find<Avalonia.Controls.Button>(frame, "PreviewSaveButton").IsEffectivelyEnabled);
        Assert.True(UiHarness.Find<Avalonia.Controls.Button>(frame, "PreviewBackButton").IsEffectivelyEnabled);
        UiHarness.Capture(frame, "attachment-opening");

        // Headless, no web view can start: the view would leave the preview.
        body.DataContext = null;
        frame.Close();

        arrives.SetResult();
        UiHarness.Run(() => opened);
        Assert.False(reading.Preview!.IsOpening);
        Assert.Equal(Assert.Single(harness.Files.Created).Key, reading.Preview.Address!.LocalPath);
        Assert.Empty(reading.PreviewOpeningText);
    }

    [AvaloniaFact]
    public void Back_gives_up_an_attachment_still_on_its_way()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Devis.pdf", "application/pdf", 2048, "2"));
        using var _ = harness;
        using var reading = WebReading(mailbox);
        harness.Server.PartDelay = new TaskCompletionSource().Task;
        var opened = reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments[0]);
        UiHarness.WaitUntil(() => reading.IsPreviewing, "said to be opening");
        var said = shell.StatusMessage;

        reading.ClosePreviewCommand.Execute(null);
        UiHarness.Run(() => opened);

        // Back at once, no file left behind, and what the user gave up is not announced as a failure.
        Assert.False(reading.IsPreviewing);
        Assert.Empty(harness.Files.Created);
        Assert.Equal(said, shell.StatusMessage);

        // It opens the next time.
        harness.Server.PartDelay = null;
        UiHarness.Run(() => reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments[0]));
        Assert.True(reading.Preview is { IsOpening: false });
        window.Close();
    }

    [AvaloniaFact]
    public void A_slow_attachment_that_fails_leaves_the_message_and_says_so()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Devis.pdf", "application/pdf", 2048, "2"));
        using var _ = harness;
        using var reading = WebReading(mailbox);
        var arrives = new TaskCompletionSource();
        harness.Server.PartDelay = arrives.Task;
        var opened = reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments[0]);
        UiHarness.WaitUntil(() => reading.IsPreviewing, "said to be opening");

        arrives.SetException(new MailServerException(ProbeOutcome.Unreachable));
        UiHarness.Run(() => opened);

        Assert.False(reading.IsPreviewing);
        Assert.Empty(harness.Files.Created);
        Assert.Equal("Devis.pdf could not be opened.", shell.StatusMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void An_unexpected_failure_never_leaves_the_message_behind_an_attachment_that_will_not_come()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Devis.pdf", "application/pdf", 2048, "2"));
        using var _ = harness;
        using var reading = WebReading(mailbox);
        var arrives = new TaskCompletionSource();
        harness.Server.PartDelay = arrives.Task;
        var opened = reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments[0]);
        UiHarness.WaitUntil(() => reading.IsPreviewing, "said to be opening");

        arrives.SetException(new InvalidOperationException("unexpected"));
        Assert.Throws<InvalidOperationException>(() => UiHarness.Run(() => opened));

        Assert.False(reading.IsPreviewing);
        window.Close();
    }

    /// <summary>A real PNG of <paramref name="width"/> by <paramref name="height"/> pixels: a frame around a centre.</summary>
    private static byte[] Png(int width, int height)
    {
        using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(width, height));
        using (var context = image.CreateDrawingContext())
        {
            context.FillRectangle(Avalonia.Media.Brushes.SteelBlue, new Avalonia.Rect(0, 0, width, height));
            context.FillRectangle(Avalonia.Media.Brushes.Orange, new Avalonia.Rect(width / 4.0, height / 4.0, width / 2.0, height / 2.0));
        }

        using var stream = new MemoryStream();
        image.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    [AvaloniaFact]
    public void Opening_an_image_shows_it_in_place_of_the_message_with_its_tools_on_it()
    {
        var png = Png(2400, 1600);
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Photo.png", "image/png", png.Length, "2"));
        using var _ = harness;
        harness.Server.PartContents["2"] = png;
        using var reading = WebReading(mailbox);

        UiHarness.Run(() => reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments.Single()));

        // Decoded in memory and shown by the application: no copy on disk, no other application.
        var preview = Assert.IsType<AttachmentPreview>(reading.Preview);
        Assert.True(preview.IsImage);
        Assert.Null(preview.Address);
        Assert.Empty(harness.Files.Created);
        Assert.Empty(harness.Files.Launched);
        Assert.Equal(new Avalonia.PixelSize(2400, 1600), preview.Image!.Original);
        window.Close();

        // The preview as the body of the reading pane shows it (headless, the pane has no web layout).
        var frame = new Avalonia.Controls.Window { Width = 900, Height = 640, Content = new Views.ImagePreviewView { DataContext = reading } };
        frame.Show();
        UiHarness.Settle(200);

        // The whole image in its frame, and its tools on it.
        var viewer = frame.GetVisualDescendants().OfType<Controls.ImageViewer>().Single(v => v.IsEffectivelyVisible);
        Assert.True(viewer.IsFitted);
        Assert.InRange(viewer.Zoom, 0.01, 0.99);
        Assert.False(viewer.CanPan);
        var tools = UiHarness.Find<Avalonia.Controls.Border>(frame, "ImageTools");
        Assert.True(tools.IsEffectivelyVisible);
        var toolsAt = tools.TranslatePoint(default, viewer)!.Value;
        Assert.True(toolsAt.X >= 0 && toolsAt.Y >= 0 && toolsAt.X + tools.Bounds.Width <= viewer.Bounds.Width && toolsAt.Y + tools.Bounds.Height <= viewer.Bounds.Height,
            "the tools lie on the image");
        var zoomText = UiHarness.Find<Avalonia.Controls.TextBlock>(frame, "ImageZoomText");
        Assert.Equal(harness.Localizer.Format("image.zoom", ("percent", Math.Round(viewer.Zoom * 100).ToString("N0", harness.Localizer.Culture))), zoomText.Text);
        UiHarness.Capture(frame, "image-preview-fit");

        // Zoom in, real size (the image now overflows and moves), whole again, a quarter turn.
        var fitted = viewer.Zoom;
        UiHarness.Find<Avalonia.Controls.Button>(frame, "ImageZoomIn").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.Equal(fitted * Controls.ImageViewer.Step, viewer.Zoom, 6);
        Assert.False(viewer.IsFitted);
        viewer.ShowActualSize();
        Assert.Equal(1, viewer.Zoom);
        Assert.True(viewer.CanPan);
        Assert.Equal(harness.Localizer.Format("image.zoom", ("percent", "100")), zoomText.Text);
        UiHarness.Capture(frame, "image-preview-actual");
        viewer.Fit();
        Assert.Equal(fitted, viewer.Zoom, 6);
        viewer.RotateClockwise();
        Assert.Equal(90, viewer.Rotation);
        Assert.True(viewer.IsFitted);

        // Back to the message: nothing to delete, the image is released.
        reading.ClosePreviewCommand.Execute(null);
        Assert.False(reading.IsPreviewing);
        Assert.Empty(harness.Files.DeletedPreviews);
        frame.Close();
    }

    [AvaloniaFact]
    public void An_image_that_cannot_be_read_goes_to_the_web_view_as_before()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("broken.jpg", "image/jpeg", 20, "2"));
        using var _ = harness;
        using var reading = WebReading(mailbox);

        UiHarness.Run(() => reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments.Single()));

        Assert.True(reading.IsPreviewing);
        Assert.False(reading.Preview!.IsImage);
        Assert.Single(harness.Files.Created);
        window.Close();
    }

    [AvaloniaFact]
    public void Another_message_leaves_the_preview()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("notes.txt", "text/plain", 20, "2"));
        using var _ = harness;
        using var reading = WebReading(mailbox);
        UiHarness.Run(() => reading.OpenAttachmentCommand.ExecuteAsync(reading.Attachments[0]));
        Assert.True(reading.IsPreviewing);

        UiHarness.Run(() => reading.ShowAsync(mailbox.Messages.First(m => m.Summary.Subject != "Fichiers"), CancellationToken.None));

        Assert.False(reading.IsPreviewing);
        Assert.Single(harness.Files.DeletedPreviews);
        window.Close();
    }

    [AvaloniaFact]
    public void A_file_the_web_view_cannot_show_goes_to_downloads_and_opens_in_its_app()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Contrat.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", 4096, "2"));
        using var _ = harness;

        UiHarness.Run(() => mailbox.Reading.OpenAttachmentCommand.ExecuteAsync(mailbox.Reading.Attachments[0]));

        Assert.False(mailbox.Reading.IsPreviewing);
        Assert.Null(shell.Overlay);
        var path = Path.Combine("Downloads", "Contrat.docx");
        Assert.Equal("content of part 2", System.Text.Encoding.UTF8.GetString(harness.Files.Created[path].ToArray()));
        Assert.Equal([path], harness.Files.Launched);
        Assert.Equal("Contrat.docx saved to Downloads and opened.", shell.StatusMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void A_download_that_fails_leaves_no_partial_file_in_downloads()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("Contrat.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", 4096, "2"));
        using var _ = harness;
        // The message opened was marked read: sent before the server fails, or its own failure would be the one shown.
        harness.WaitForServer();
        harness.Server.FailWith = ProbeOutcome.Unreachable;

        UiHarness.Run(() => mailbox.Reading.OpenAttachmentCommand.ExecuteAsync(mailbox.Reading.Attachments[0]));

        var path = Path.Combine("Downloads", "Contrat.docx");
        Assert.Equal([path], harness.Files.DeletedIncomplete);
        Assert.Empty(harness.Files.Created);
        Assert.Empty(harness.Files.Launched);
        Assert.Equal(harness.Localizer.Format("attachment.failed", ("name", "Contrat.docx")), shell.StatusMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_the_web_view_a_pdf_opens_in_its_app()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: false, new AttachmentInfo("Devis.pdf", "application/pdf", 2048, "2"));
        using var _ = harness;
        harness.Files.LaunchFails = true;

        UiHarness.Run(() => mailbox.Reading.OpenAttachmentCommand.ExecuteAsync(mailbox.Reading.Attachments[0]));

        Assert.False(mailbox.Reading.IsPreviewing);
        Assert.Equal([Path.Combine("Downloads", "Devis.pdf")], harness.Files.Launched);
        Assert.Equal("Devis.pdf saved to Downloads. No app on this computer could open it.", shell.StatusMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void A_program_opens_only_after_a_confirmation_explaining_the_risk()
    {
        var (harness, shell, window, mailbox) = OpenMessageWith(webView: true, new AttachmentInfo("setup.exe", "application/octet-stream", 90000, "2"));
        using var _ = harness;
        var exe = mailbox.Reading.Attachments[0];

        // Declined: nothing written, nothing run.
        var declined = mailbox.Reading.OpenAttachmentCommand.ExecuteAsync(exe);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "risk warning");
        var warning = (ConfirmViewModel)shell.Overlay!;
        Assert.Equal("Open a file that can run programs?", warning.Title);
        Assert.Contains("setup.exe is a program, a script or a document with macros", warning.Message);
        Assert.Contains("steal your passwords", warning.Message);
        Assert.Equal("Open anyway", warning.ConfirmLabel);
        UiHarness.Capture(window, "attachment-run-warning");
        warning.CancelCommand.Execute(null);
        UiHarness.Run(() => declined);
        Assert.Empty(harness.Files.Created);
        Assert.Empty(harness.Files.Launched);

        // Confirmed: saved to Downloads, then opened as a double-click would.
        var accepted = mailbox.Reading.OpenAttachmentCommand.ExecuteAsync(exe);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "risk warning again");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => accepted);
        Assert.Equal([Path.Combine("Downloads", "setup.exe")], harness.Files.Launched);
        window.Close();
    }

    [AvaloniaFact]
    public void Clicking_an_attachment_card_opens_it_and_its_menu_also_saves_it()
    {
        var (harness, shell, window, mailbox) = OpenFirstMessage();
        using var _ = harness;
        var pdf = mailbox.Reading.Attachments[0];

        // The card itself opens the file, as a double-click in the file manager would; saving is in its menu.
        var card = window.GetVisualDescendants().OfType<Avalonia.Controls.Button>().First(b => b.Name == "AttachmentOpen");
        Assert.Same(mailbox.Reading.OpenAttachmentCommand, card.Command);
        Assert.Equal("Open Cahier_des_charges.pdf", pdf.ToolTip);

        Assert.Same(mailbox.Reading.OpenAttachmentCommand, pdf.Open);
        Assert.Same(mailbox.Reading.SaveAttachmentCommand, pdf.Save);
        Assert.Equal("More actions for Cahier_des_charges.pdf", pdf.MenuName);
        var arrow = window.GetVisualDescendants().OfType<Avalonia.Controls.Button>().First(b => b.Name == "AttachmentMenu");
        var menu = Assert.IsType<Avalonia.Controls.MenuFlyout>(arrow.Flyout);
        Assert.Equal(2, menu.Items.Count);
        UiHarness.Capture(window, "attachment-card-menu");
        window.Close();
    }

    [Fact]
    public void Files_created_on_disk_never_replace_an_existing_one()
    {
        var folder = Directory.CreateTempSubdirectory("shirmail-unique-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.pdf"), "mine");
            var created = Services.AvaloniaFileDialogs.CreateUnique(folder, "a.pdf");
            created.Content.Dispose();

            Assert.Equal(Path.Combine(folder, "a (2).pdf"), created.Path);
            Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "a.pdf")));

            // A name with folders keeps only its last part: nothing is written outside the folder.
            var escaped = Services.AvaloniaFileDialogs.CreateUnique(folder, Path.Combine("..", "evil.txt"));
            escaped.Content.Dispose();
            Assert.Equal(Path.Combine(folder, "evil.txt"), escaped.Path);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Folder_downloads_never_overwrite_existing_files()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a.pdf", "a (2).pdf" };
        Assert.Equal("a (3).pdf", Services.AvaloniaFileDialogs.UniqueName("a.pdf", existing));
        Assert.Equal("b.pdf", Services.AvaloniaFileDialogs.UniqueName("b.pdf", existing));
    }
}
