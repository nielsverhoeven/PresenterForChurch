// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Central.Mcp;

/// <summary>
/// Lets changes of one service through this program take turns. An assistant often calls several tools at once; without turns they
/// would all start from the same version of the service and refuse each other.
/// </summary>
internal sealed class ServiceTurns : IDisposable
{
    // A fixed number: two services that share a turn only wait a little.
    private readonly SemaphoreSlim[] _turns = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];

    public async Task<T> TakeAsync<T>(Guid serviceId, Func<Task<T>> work, CancellationToken cancellationToken)
    {
        SemaphoreSlim turn = _turns[(uint)serviceId.GetHashCode() % (uint)_turns.Length];
        await turn.WaitAsync(cancellationToken);
        try
        {
            return await work();
        }
        finally
        {
            turn.Release();
        }
    }

    public void Dispose() => Array.ForEach(_turns, t => t.Dispose());
}
