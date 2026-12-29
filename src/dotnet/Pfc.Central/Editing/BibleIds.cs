// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Central.Resources;
using Pfc.Central.Services;

namespace Pfc.Central.Editing;

/// <summary>Keeps translation ids unique among the Bibles that people save here.</summary>
public static class BibleIds
{
    // One server instance (design CS5), so one lock for the process is enough.
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>
    /// Checks the form and, when it is in order, runs <paramref name="write"/>, with no other save in between. Returns the
    /// problems; empty when <paramref name="write"/> ran.
    /// </summary>
    public static async Task<IReadOnlyList<string>> SaveAsync(LibraryStore store, BibleForm form, Guid? id, Func<Task> write, UiText text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(write);
        await Lock.WaitAsync(cancellationToken);
        try
        {
            PagedList<LibraryEntry> bibles = await store.ListAsync(ItemKinds.Bible, pageSize: int.MaxValue, cancellationToken: cancellationToken);
            IReadOnlyList<string> problems = form.Validate(bibles.Items.Where(b => b.Id != id)
                .Select(b => b.Payload<BiblePayload>()?.TranslationId).OfType<string>(), text);
            if (problems.Count == 0)
            {
                await write();
            }

            return problems;
        }
        finally
        {
            Lock.Release();
        }
    }
}
