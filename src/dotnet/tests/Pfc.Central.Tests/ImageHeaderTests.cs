// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Editing;

namespace Pfc.Central.Tests;

public sealed class ImageHeaderTests
{
    public static TheoryData<string, byte[]> Images => new()
    {
        { "png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0x01, 0x40, 0, 0, 0, 0xF0] },
        { "gif", [.. "GIF89a"u8, 0x40, 0x01, 0xF0, 0x00] },
        { "bmp", [.. "BM"u8, 0, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0, 40, 0, 0, 0, 0x40, 0x01, 0, 0, 0x10, 0xFF, 0xFF, 0xFF] },
        { "bmp-core", [.. "BM"u8, 0, 0, 0, 0, 0, 0, 0, 0, 26, 0, 0, 0, 12, 0, 0, 0, 0x40, 0x01, 0xF0, 0x00, 1, 0, 24, 0] },
        { "jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x06, 1, 2, 3, 4, 0xFF, 0xFF, 0xC2, 0x00, 0x11, 8, 0x00, 0xF0, 0x01, 0x40, 3] },
        { "webp", [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8 "u8, 0, 0, 0, 0, 0, 0, 0, 0x9D, 0x01, 0x2A, 0x40, 0x01, 0xF0, 0x00] },
        { "webp-lossless", [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8L"u8, 0, 0, 0, 0, 0x2F, 0x3F, 0xC1, 0x3B, 0x00, 0, 0, 0, 0, 0] },
        { "webp-extended", [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0, 0, 0, 0, 0, 0x3F, 0x01, 0, 0xEF, 0, 0] },
    };

    [Theory]
    [MemberData(nameof(Images))]
    public async Task The_size_is_read_from_the_header(string format, byte[] file)
    {
        using var stream = new MemoryStream(file);
        (int Width, int Height)? size = await ImageHeader.ReadSizeAsync(stream);
        Assert.True(size == (320, 240), $"{format}: {size}");
    }

    [Theory]
    [MemberData(nameof(Images))]
    public async Task A_cut_off_file_gives_no_size_and_no_error(string format, byte[] file)
    {
        for (int length = 0; length < 10; length++)
        {
            using var stream = new MemoryStream(file[..length]);
            Assert.True(await ImageHeader.ReadSizeAsync(stream) is null, $"{format}: {length} bytes");
        }
    }

    [Fact]
    public async Task Other_files_and_empty_sizes_give_nothing()
    {
        foreach (byte[] file in new byte[][]
        {
            [.. "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8], [.. "GIF89a"u8, 0, 0, 0, 0], [0xFF, 0xD8, 0xFF, 0xD9], [0xFF, 0xD8, 0xFF, 0xE0, 0, 0],
        })
        {
            using var stream = new MemoryStream(file);
            Assert.Null(await ImageHeader.ReadSizeAsync(stream));
        }
    }
}
