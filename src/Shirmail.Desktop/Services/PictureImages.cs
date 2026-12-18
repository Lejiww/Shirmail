// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Media.Imaging;

namespace Shirmail.Desktop.Services;

/// <summary>Images of the accounts turned into bitmaps for the screen.</summary>
public static class PictureImages
{
    /// <summary>Width the images are decoded at: sharp for the largest avatar, light in memory.</summary>
    public const int DecodeWidth = 160;

    /// <summary>The image as a bitmap, or null when it cannot be read (a damaged or unknown file).</summary>
    public static Bitmap? Decode(byte[]? image)
    {
        if (image is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(image, writable: false);
            return Bitmap.DecodeToWidth(stream, DecodeWidth, BitmapInterpolationMode.HighQuality);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Longest side of an image decoded for viewing: sharp on a large screen, bounded in memory.</summary>
    public const int ViewSize = 4096;

    /// <summary>
    /// An image received, for viewing: decoded at its own size, or at most <see cref="ViewSize"/> pixels on its
    /// longest side, with the size its file announces (the zoom is measured against it). Null when the header gives
    /// no size or the image cannot be read.
    /// </summary>
    public static ViewedImage? DecodeForViewing(byte[] content)
    {
        if (ImageDimensions.Read(content) is not { } original)
        {
            return null;
        }

        try
        {
            var longest = Math.Max(original.Width, original.Height);
            var width = longest <= ViewSize ? original.Width : Math.Max(1, (int)((long)original.Width * ViewSize / longest));
            using var stream = new MemoryStream(content, writable: false);
            var bitmap = Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.HighQuality);
            return new ViewedImage(bitmap, original);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Longest side of an image decoded for cropping.</summary>
    public const int CropSize = 1600;

    /// <summary>
    /// An image of this computer, for cropping, decoded straight at most <see cref="CropSize"/> pixels on its longest
    /// side (a photo of the camera is never held at full size: JPEG decodes at a reduced scale). A tiny first
    /// decoding gives the proportions, so a very tall image is bounded too.
    /// </summary>
    public static Bitmap? DecodeForCropping(byte[] content)
    {
        try
        {
            double ratio;
            using (var probeStream = new MemoryStream(content, writable: false))
            using (var probe = Bitmap.DecodeToWidth(probeStream, 64))
            {
                ratio = (double)probe.PixelSize.Height / Math.Max(1, probe.PixelSize.Width);
            }

            var width = ratio <= 1 ? CropSize : Math.Max(1, (int)(CropSize / ratio));
            using var stream = new MemoryStream(content, writable: false);
            return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.HighQuality);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }
}

/// <summary>An image decoded for viewing, and the size in pixels of the original.</summary>
public sealed record ViewedImage(Bitmap Bitmap, Avalonia.PixelSize Original) : IDisposable
{
    public void Dispose() => Bitmap.Dispose();
}
