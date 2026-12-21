// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Remote;

/// <summary>
/// Event handlers of pages are <c>async void</c>: an exception that escapes one crashes the whole app, in the middle of a service.
/// Every handler runs its work through <see cref="RunAsync"/>, which logs the exception type (never its message: it may hold an address) and carries on.
/// </summary>
internal static class UiGuard
{
    /// <summary>Runs <paramref name="action"/>; any exception except out-of-memory is swallowed after logging.</summary>
    public static async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"UI action failed: {ex.GetType().Name}");
        }
    }
}
