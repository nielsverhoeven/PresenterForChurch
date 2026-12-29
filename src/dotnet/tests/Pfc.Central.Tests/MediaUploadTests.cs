// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using Pfc.Central.Contracts;
using Pfc.Central.Resources;
using Pfc.Central.Services;

namespace Pfc.Central.Tests;

public sealed class MediaUploadTests
{
    // The first bytes of a PNG of 64 x 36.
    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 64, 0, 0, 0, 36, 8, 2, 0, 0, 0, 0, 0, 0, 0,
    ];

    [Fact]
    public async Task A_picture_becomes_a_media_item_with_its_size_and_a_name_without_folders()
    {
        await using var server = new CentralFactory();
        MediaUploadResult result = await server.Get<MediaUploadService>().AddAsync(new FakeFile("folder/sunrise.png", Png), "editor@example.org", new UiText());

        Assert.Null(result.Problem);
        Assert.Equal(("sunrise.png", "image"), (result.Name, result.MediaType));
        LibraryEntry item = (await server.Get<LibraryStore>().GetAsync(result.Id!.Value))!;
        MediaPayload media = item.Payload<MediaPayload>()!;
        Assert.Equal(("sunrise.png", 64, 36), (media.FileName, media.Width, media.Height));
        Assert.Equal("editor@example.org", item.UpdatedBy);
    }

    [Fact]
    public async Task A_file_that_is_too_large_is_refused_before_it_is_sent()
    {
        await using var server = new CentralFactory();
        MediaUploadService uploads = server.Get<MediaUploadService>();
        var file = new FakeFile("long.mp4", Png) { Size = uploads.MaxBytes + 1 };
        MediaUploadResult result = await uploads.AddAsync(file, "editor@example.org", new UiText());

        Assert.Null(result.Id);
        Assert.StartsWith("The file is larger than", result.Problem, StringComparison.Ordinal);
        Assert.False(file.Opened);
    }

    [Fact]
    public async Task A_page_that_is_left_during_the_upload_gives_a_result_and_no_item()
    {
        await using var server = new CentralFactory();
        MediaUploadResult result = await server.Get<MediaUploadService>()
            .AddAsync(new FakeFile("a.png", Png) { Failure = new JSException("There is no file with this id.") }, "editor@example.org", new UiText());

        Assert.Null(result.Id);
        Assert.Equal("The upload did not finish.", result.Problem);
        Assert.Equal(0, (await server.Get<LibraryStore>().ListAsync(ItemKinds.Media)).Total);
    }

    private sealed class FakeFile(string name, byte[] content) : IBrowserFile
    {
        public string Name => name;

        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;

        public long Size { get; init; } = content.Length;

        public string ContentType => string.Empty;

        public Exception? Failure { get; init; }

        public bool Opened { get; private set; }

        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default)
        {
            Opened = true;
            return Failure is null ? new MemoryStream(content) : throw Failure;
        }
    }
}
