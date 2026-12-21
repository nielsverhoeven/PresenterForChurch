// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Threading;

namespace Pfc.Desktop.Services;

/// <summary>Posts work to the UI thread. Abstracted so that view models can be tested without a running UI.</summary>
public interface IUiDispatcher
{
    /// <summary>True when the caller is on the UI thread.</summary>
    bool CheckAccess();

    /// <summary>Runs <paramref name="action"/> on the UI thread, asynchronously.</summary>
    void Post(Action action);
}

/// <summary>The Avalonia UI thread.</summary>
public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    /// <inheritdoc />
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    /// <inheritdoc />
    public void Post(Action action) => Dispatcher.UIThread.Post(action, DispatcherPriority.Normal);
}

/// <summary>Runs everything inline (tests), one action at a time, as the single UI thread would.</summary>
public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    private readonly Lock _gate = new();

    /// <inheritdoc />
    public bool CheckAccess() => true;

    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            action();
        }
    }
}
