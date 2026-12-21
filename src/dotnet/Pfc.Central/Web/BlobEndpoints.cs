// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Pfc.Central.Auth;
using Pfc.Central.Editing;
using Pfc.Central.Persistence;
using Pfc.Central.Services;

namespace Pfc.Central.Web;

/// <summary>Files for the browser of a signed-in person: thumbnails, theme backgrounds and downloads.</summary>
internal static class BlobEndpoints
{
    public static void MapBlobEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/files/{hash}", GetAsync).RequireAuthorization(Policies.LibraryRead);

    private static async Task<IResult> GetAsync(
        string hash, HttpContext context, BlobStore blobs, IDbContextFactory<CentralDbContext> contexts, CancellationToken cancellationToken)
    {
        if (!BlobStore.IsHash(hash) || await blobs.GetAsync(hash, cancellationToken) is not { } blob)
        {
            return Results.NotFound();
        }

        // Only files that an item of the library uses.
        string? name;
        await using (CentralDbContext db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            name = await db.Items.AsNoTracking().Where(i => i.BlobHash == hash && !i.Deleted)
                .OrderBy(i => i.Revision).Select(i => i.Name).FirstOrDefaultAsync(cancellationToken);
        }

        if (name is null)
        {
            return Results.NotFound();
        }

        FileStream file;
        try
        {
            file = blobs.OpenRead(hash);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Results.NotFound();
        }

        // Anything a browser could run (HTML, SVG, ...) is never shown from this origin.
        bool inline = MediaFiles.MayShowInline(blob.ContentType);
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.CacheControl = "private, no-cache"; // asked again every time, so a sign-out counts; the ETag gives 304
        return Results.File(
            file,
            inline ? blob.ContentType : "application/octet-stream",
            fileDownloadName: inline ? null : MediaFiles.SafeName(name),
            entityTag: new EntityTagHeaderValue($"\"{hash}\""),
            enableRangeProcessing: true);
    }
}
