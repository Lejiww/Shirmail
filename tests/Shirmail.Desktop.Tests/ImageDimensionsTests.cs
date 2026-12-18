// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Tests;

public sealed class ImageDimensionsTests
{
    [Fact]
    public void A_png_gives_the_size_of_its_header()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0x07, 0x80, 0, 0, 0x04, 0x38];
        Assert.Equal(new PixelSize(1920, 1080), ImageDimensions.Read(png));
    }

    [Fact]
    public void A_jpeg_gives_the_size_of_its_frame_after_the_other_segments()
    {
        byte[] jpeg =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46, // APP0, skipped
            0xFF, 0xC4, 0x00, 0x03, 0x00, // DHT shares the range of the frames: skipped too
            0xFF, 0xC2, 0x00, 0x11, 0x08, 0x02, 0x58, 0x03, 0x20, 0x03, // progressive frame: 600 high, 800 wide
        ];
        Assert.Equal(new PixelSize(800, 600), ImageDimensions.Read(jpeg));
    }

    [Fact]
    public void A_gif_a_bmp_and_a_webp_give_their_size()
    {
        byte[] gif = [.. "GIF89a"u8, 0x40, 0x01, 0xF0, 0x00];
        Assert.Equal(new PixelSize(320, 240), ImageDimensions.Read(gif));

        var bmp = new byte[26];
        "BM"u8.CopyTo(bmp);
        BitConverter.GetBytes(640).CopyTo(bmp, 18);
        BitConverter.GetBytes(-480).CopyTo(bmp, 22);
        Assert.Equal(new PixelSize(640, 480), ImageDimensions.Read(bmp));

        var webp = new byte[30];
        "RIFF"u8.CopyTo(webp);
        "WEBPVP8X"u8.CopyTo(webp.AsSpan(8));
        webp[24] = 0xFF; webp[25] = 0x03; // 1024 - 1
        webp[27] = 0xFF; webp[28] = 0x01; // 512 - 1
        Assert.Equal(new PixelSize(1024, 512), ImageDimensions.Read(webp));
    }

    [Fact]
    public void Anything_else_gives_no_size()
    {
        Assert.Null(ImageDimensions.Read("content of part 2"u8));
        Assert.Null(ImageDimensions.Read([]));
        Assert.Null(ImageDimensions.Read([0xFF, 0xD8, 0xFF]));
        byte[] zero = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 0, 0, 0, 0, 1];
        Assert.Null(ImageDimensions.Read(zero));
    }

    [Theory]
    [InlineData("photo.JPG", true)]
    [InlineData("scan.png", true)]
    [InlineData("anim.gif", false)]
    [InlineData("logo.svg", false)]
    [InlineData("report.pdf", false)]
    public void Still_images_are_shown_by_the_application(string name, bool shown) =>
        Assert.Equal(shown, ImagePreviews.IsViewable(name));
}
