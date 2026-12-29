// SPDX-License-Identifier: GPL-3.0-only
using System.Data.Common;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;
using Pfc.Central.Contracts;
using Pfc.Central.Editing;
using Pfc.Central.Resources;

namespace Pfc.Central.Services;

/// <summary>What became of one uploaded file: the media item, or the reason why there is none, in the language of the person.</summary>
public sealed record MediaUploadResult(string Name, Guid? Id, string MediaType, string? Problem);

/// <summary>Puts files that a person chose or dropped on a page in the media library. The page checks the rights.</summary>
public sealed class MediaUploadService(LibraryStore store, BlobStore blobs)
{
    /// <summary>The most files in one go.</summary>
    public const int MaxFiles = 100;

    /// <summary>The largest file, in bytes.</summary>
    public long MaxBytes => blobs.MaxBytes;

    public async Task<MediaUploadResult> AddAsync(IBrowserFile file, string actor, UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(file);
        string name = MediaFiles.SafeName(file.Name);
        string contentType = MediaFiles.ContentType(name, file.ContentType);
        string type = MediaFiles.MediaType(contentType);
        MediaUploadResult NotAdded(string reason) => new(name, null, type, reason);

        if (file.Size > blobs.MaxBytes)
        {
            return NotAdded(text["Media.Problem.TooLarge", Format.Size(blobs.MaxBytes)]);
        }

        try
        {
            BlobSaveResult saved;
            await using (Stream content = file.OpenReadStream(blobs.MaxBytes))
            {
                saved = await blobs.SaveAsync(content, null, contentType, blobs.MaxBytes);
            }

            (int Width, int Height)? size = null;
            if (type == "image")
            {
                await using FileStream stored = blobs.OpenRead(saved.Blob.Hash);
                size = await ImageHeader.ReadSizeAsync(stored);
            }

            UpsertResult item = await store.UpsertAsync(ItemKinds.Media, null,
                new MediaPayload { FileName = name, MediaType = type, Width = size?.Width, Height = size?.Height },
                saved.Blob.Hash, actor);
            return new MediaUploadResult(name, item.Item!.Id, type, null);
        }
        catch (CentralException ex)
        {
            return NotAdded(text.Of(ex));
        }
        catch (Exception ex) when (ex is IOException or JSException or OperationCanceledException or TimeoutException)
        {
            // Also when the person leaves the page while the browser is still sending.
            return NotAdded(text["Media.Problem.NotFinished"]);
        }
        catch (Exception ex) when (ex is DbUpdateException or DbException or UnauthorizedAccessException)
        {
            return NotAdded(text["Media.Problem.NotStored"]);
        }
    }
}
