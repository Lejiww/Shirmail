// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Microsoft.Extensions.Logging;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Small view pieces: the picture cropper, images decoded for it, icon glyphs, failures of UI work.</summary>
public sealed class ControlsAndServicesTests
{
    private static byte[] Png(int width, int height)
    {
        using var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
        {
            var pixels = new byte[buffer.RowBytes * height];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                // A horizontal ramp: moving the picture sideways changes what the frame shows.
                var x = (i % buffer.RowBytes) / 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(x * 255 / width), 80, 20, 255);
            }

            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    private static byte[] Pixel(Bitmap bitmap, int x, int y)
    {
        var pixel = new byte[4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixel, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(x, y, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        }
        finally
        {
            handle.Free();
        }

        return pixel;
    }

    [AvaloniaTheory]
    [InlineData(400, 19, 1)]
    [InlineData(120, 0, 1)]
    [InlineData(70, 13.3, 2)]
    public void A_title_keeps_its_size_while_it_fits_then_shrinks_then_takes_two_lines(double room, double expectedSize, int expectedLines)
    {
        using var harness = new UiHarness();
        var title = new FitTextBlock { Text = "Inbox of the office", PreferredFontSize = 19, LineHeight = 26 };
        var window = new Window { Content = new Border { Width = room, Child = title, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left }, Width = 500, Height = 200 };
        window.Show();
        UiHarness.Pump();

        if (expectedSize > 0)
        {
            Assert.Equal(expectedSize, title.FontSize, 1);
        }
        else
        {
            Assert.InRange(title.FontSize, 13.3, 18.9);
        }

        Assert.Equal(expectedLines, title.TextLayout.TextLines.Count);
        Assert.True(title.Bounds.Width <= room + 0.5, "the title stays within its room");
        window.Close();
    }

    [AvaloniaFact]
    public void The_exported_picture_is_exactly_the_circle_shown_with_no_empty_border()
    {
        using var harness = new UiHarness();
        var cropper = new ImageCropper { Source = PictureImages.DecodeForCropping(Png(300, 200)), Width = 240, Height = 240 };
        var window = new Window { Content = cropper, Width = 300, Height = 300 };
        window.Show();
        UiHarness.Pump();

        var exported = cropper.Export(64)!;
        using var picture = new Bitmap(new MemoryStream(exported));
        Assert.Equal(new PixelSize(64, 64), picture.PixelSize);
        foreach (var (x, y) in new[] { (0, 0), (63, 0), (0, 63), (63, 63), (32, 0), (0, 32) })
        {
            Assert.Equal(255, Pixel(picture, x, y)[3]);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Images_for_cropping_are_decoded_at_most_at_the_crop_size_on_their_longest_side()
    {
        using var harness = new UiHarness();
        using var wide = PictureImages.DecodeForCropping(Png(3200, 800))!;
        using var tall = PictureImages.DecodeForCropping(Png(400, 3200))!;

        Assert.Equal(PictureImages.CropSize, wide.PixelSize.Width);
        Assert.InRange(wide.PixelSize.Height, 390, 410);
        Assert.InRange(tall.PixelSize.Height, PictureImages.CropSize - 16, PictureImages.CropSize + 16);
        Assert.InRange(tall.PixelSize.Width, 190, 210);
        Assert.Null(PictureImages.DecodeForCropping([1, 2, 3]));
    }

    [AvaloniaFact]
    public void A_sideways_scroll_moves_the_picture_instead_of_zooming()
    {
        using var harness = new UiHarness();
        var cropper = new ImageCropper { Source = PictureImages.DecodeForCropping(Png(600, 200)), Width = 240, Height = 240 };
        var window = new Window { Content = cropper, Width = 300, Height = 300 };
        window.Show();
        UiHarness.Pump();
        var before = cropper.Export(32);

        cropper.RaiseEvent(new Avalonia.Input.PointerWheelEventArgs(cropper, new Avalonia.Input.Pointer(1, Avalonia.Input.PointerType.Mouse, true), window,
            new Point(120, 120), 0, new Avalonia.Input.PointerPointProperties(), Avalonia.Input.KeyModifiers.None, new Vector(-3, 0))
        {
            RoutedEvent = Avalonia.Input.InputElement.PointerWheelChangedEvent,
        });

        Assert.Equal(1, cropper.Zoom);
        Assert.NotEqual(before, cropper.Export(32));
        window.Close();
    }

    [Fact]
    public void Dialog_cards_take_their_design_size_and_shrink_with_the_window()
    {
        Assert.Equal(1000, Views.DialogFit.Length(double.PositiveInfinity, 1000));
        Assert.Equal(1000, Views.DialogFit.Length(1400, 1000));
        Assert.Equal(800 - Views.DialogFit.WindowMargin, Views.DialogFit.Length(800, 1000));
        Assert.Equal(320, Views.DialogFit.Length(200, 780, min: 320));
        Assert.Equal(500, Views.DialogFit.Length(500, 860, margin: 0));
    }

    [AvaloniaFact]
    public void An_icon_sized_by_a_token_follows_the_text_size()
    {
        using var harness = new UiHarness();
        var app = Avalonia.Application.Current!;
        var icon = (TextBlock)new IconExtension(IconKind.Inbox) { SizeKey = "Size.Icon.Small" }.ProvideValue(null!);
        var window = new Window { Content = icon };
        window.Show();
        UiHarness.Pump();
        Assert.Equal(13, icon.FontSize);

        var previous = app.Resources["Size.Icon.Small"];
        try
        {
            app.Resources["Size.Icon.Small"] = 19.5;
            UiHarness.Pump();
            Assert.Equal(19.5, icon.FontSize);
        }
        finally
        {
            app.Resources["Size.Icon.Small"] = previous;
            window.Close();
        }
    }

    [Fact]
    public void Icon_glyphs_keep_their_text_instead_of_making_it_again()
    {
        var first = IconFactory.GetGlyph(IconKind.Inbox).Text;
        Assert.Same(first, IconFactory.GetGlyph(IconKind.Inbox).Text);
    }

    [Fact]
    public async Task Failures_of_ui_work_are_logged_with_their_place_and_without_their_message()
    {
        var logger = new ListLogger();
        var previous = UiTasks.Logger;
        UiTasks.Logger = logger;
        try
        {
            UiTasks.Observe(FailAsync());
            await Task.Yield();
            try
            {
                Fail();
            }
            catch (InvalidOperationException ex)
            {
                UiTasks.ReportUnhandled(ex);
            }
        }
        finally
        {
            UiTasks.Logger = previous;
        }

        Assert.Equal(2, logger.Lines.Count);
        Assert.All(logger.Lines, line =>
        {
            Assert.Contains(nameof(InvalidOperationException), line, StringComparison.Ordinal);
            Assert.Contains($"{nameof(ControlsAndServicesTests)}.{nameof(Fail)}", line, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", line, StringComparison.Ordinal);
            Assert.DoesNotContain(".cs", line, StringComparison.Ordinal);
        });
    }

    private static async Task FailAsync()
    {
        await Task.CompletedTask;
        Fail();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Fail() => throw new InvalidOperationException("secret@example.org");

    private sealed class ListLogger : ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}
