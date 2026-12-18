// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Buffers.Binary;
using Avalonia;

namespace Shirmail.Desktop.Services;

/// <summary>
/// The size in pixels written in the header of a PNG, JPEG, GIF, BMP or WebP file, read without decoding the
/// image: an image of a few kilobytes may announce a size that would not fit in memory once decoded.
/// </summary>
public static class ImageDimensions
{
    /// <summary>The size the header announces, or null when the format is unknown or the header damaged.</summary>
    public static PixelSize? Read(ReadOnlySpan<byte> data)
    {
        var size = Png(data) ?? Gif(data) ?? Bmp(data) ?? WebP(data) ?? Jpeg(data);
        return size is { Width: > 0, Height: > 0 } ? size : null;
    }

    private static PixelSize? Png(ReadOnlySpan<byte> data) =>
        data.Length >= 24 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
            ? Size(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]))
            : null;

    private static PixelSize? Gif(ReadOnlySpan<byte> data) =>
        data.Length >= 10 && data[..3].SequenceEqual("GIF"u8)
            ? Size(BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]))
            : null;

    private static PixelSize? Bmp(ReadOnlySpan<byte> data) =>
        // The height of a BMP is negative when its rows are stored from the top.
        data.Length >= 26 && data[..2].SequenceEqual("BM"u8)
            ? Size((uint)Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[18..])), (uint)Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[22..])))
            : null;

    private static PixelSize? WebP(ReadOnlySpan<byte> data)
    {
        if (data.Length < 30 || !data[..4].SequenceEqual("RIFF"u8) || !data[8..12].SequenceEqual("WEBP"u8))
        {
            return null;
        }

        var chunk = data[12..16];
        if (chunk.SequenceEqual("VP8X"u8))
        {
            return Size(ReadUInt24(data[24..]) + 1u, ReadUInt24(data[27..]) + 1u);
        }

        if (chunk.SequenceEqual("VP8L"u8) && data[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            return Size((bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
        }

        if (chunk.SequenceEqual("VP8 "u8) && data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
        {
            return Size(BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFFu, BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFFu);
        }

        return null;
    }

    private static PixelSize? Jpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            return null;
        }

        var at = 2;
        while (at + 4 <= data.Length)
        {
            if (data[at] != 0xFF)
            {
                return null;
            }

            var marker = data[at + 1];
            if (marker == 0xFF)
            {
                // Padding between segments.
                at++;
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                at += 2;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            // Start of a frame (baseline, progressive...), except the markers that share the range: DHT, JPG, DAC.
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return at + 9 <= data.Length
                    ? Size(BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]))
                    : null;
            }

            if (length < 2)
            {
                return null;
            }

            at += 2 + length;
        }

        return null;
    }

    private static uint ReadUInt24(ReadOnlySpan<byte> data) => (uint)(data[0] | (data[1] << 8) | (data[2] << 16));

    private static PixelSize? Size(uint width, uint height) =>
        width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue ? new PixelSize((int)width, (int)height) : null;
}
