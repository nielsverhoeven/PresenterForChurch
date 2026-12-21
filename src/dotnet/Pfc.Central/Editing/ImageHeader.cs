// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;

namespace Pfc.Central.Editing;

/// <summary>Width and height from the header of a PNG, JPEG, GIF, BMP or WebP file. No image library; null when unknown.</summary>
public static class ImageHeader
{
    private const int MaxSegments = 1000;

    public static async Task<(int Width, int Height)?> ReadSizeAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        byte[] head = new byte[32];
        int length = await content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken);
        if (length >= 4 && head[0] == 0xFF && head[1] == 0xD8)
        {
            // The frame header of a JPEG can be far into the file.
            content.Position = 2;
            return await ReadJpegAsync(content, cancellationToken);
        }

        return Parse(head.AsSpan(0, length));
    }

    private static (int, int)? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 24 && b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) && b[12..16].SequenceEqual("IHDR"u8))
        {
            return Valid(BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));
        }

        if (b.Length >= 10 && (b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8)))
        {
            return Valid(BinaryPrimitives.ReadUInt16LittleEndian(b[6..]), BinaryPrimitives.ReadUInt16LittleEndian(b[8..]));
        }

        if (b.Length >= 26 && b.StartsWith("BM"u8))
        {
            // The old 12-byte header has 16-bit sizes; later ones 32-bit, with a negative height for top-down rows.
            if (BinaryPrimitives.ReadInt32LittleEndian(b[14..]) == 12)
            {
                return Valid(BinaryPrimitives.ReadUInt16LittleEndian(b[18..]), BinaryPrimitives.ReadUInt16LittleEndian(b[20..]));
            }

            int height = BinaryPrimitives.ReadInt32LittleEndian(b[22..]);
            return Valid(BinaryPrimitives.ReadInt32LittleEndian(b[18..]), height == int.MinValue ? 0 : Math.Abs(height));
        }

        if (b.Length >= 30 && b.StartsWith("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8))
        {
            ReadOnlySpan<byte> chunk = b[12..16];
            if (chunk.SequenceEqual("VP8 "u8) && b[23] == 0x9D && b[24] == 0x01 && b[25] == 0x2A)
            {
                return Valid(BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3FFF);
            }

            if (chunk.SequenceEqual("VP8L"u8) && b[20] == 0x2F)
            {
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(b[21..]);
                return Valid((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
            }

            if (chunk.SequenceEqual("VP8X"u8))
            {
                return Valid((b[24] | (b[25] << 8) | (b[26] << 16)) + 1, (b[27] | (b[28] << 8) | (b[29] << 16)) + 1);
            }
        }

        return null;
    }

    private static async Task<(int, int)?> ReadJpegAsync(Stream content, CancellationToken cancellationToken)
    {
        byte[] b = new byte[5];
        for (int segment = 0; segment < MaxSegments; segment++)
        {
            if (await content.ReadAtLeastAsync(b.AsMemory(0, 2), 2, false, cancellationToken) < 2 || b[0] != 0xFF)
            {
                return null;
            }

            byte marker = b[1];
            for (int fill = 0; marker == 0xFF && fill < 64; fill++)
            {
                if (await content.ReadAtLeastAsync(b.AsMemory(0, 1), 1, false, cancellationToken) < 1)
                {
                    return null;
                }

                marker = b[0];
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue;
            }

            if (marker is 0xD9 or 0xDA || await content.ReadAtLeastAsync(b.AsMemory(0, 2), 2, false, cancellationToken) < 2)
            {
                return null;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(b);
            if (size < 2)
            {
                return null;
            }

            // Start of frame: C0 to CF, except the table and extension markers C4, C8 and CC.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return await content.ReadAtLeastAsync(b, 5, false, cancellationToken) < 5
                    ? null
                    : Valid(BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(3)), BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(1)));
            }

            content.Seek(size - 2, SeekOrigin.Current);
        }

        return null;
    }

    private static (int, int)? Valid(int width, int height) => width > 0 && height > 0 ? (width, height) : null;
}
