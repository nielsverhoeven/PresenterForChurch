// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;

namespace Pfc.Remote.Core;

/// <summary>Base of the view models: subscribes to the session and applies every state on the UI thread.</summary>
public abstract class SessionViewModel : ObservableObject, IDisposable
{
    private readonly Action<RemoteState> _handler;
    private bool _disposed;
    private int _revision;

    /// <summary>Creates the view model and applies the current state once.</summary>
    protected SessionViewModel(RemoteSession session, IUiDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dispatcher);
        Session = session;
        Dispatcher = dispatcher;
        _handler = state => Dispatcher.Post(() =>
        {
            if (!_disposed)
            {
                ApplyAndPublish(state);
            }
        });
    }

    /// <summary>The session.</summary>
    protected RemoteSession Session { get; }

    /// <summary>Runs actions on the UI thread.</summary>
    protected IUiDispatcher Dispatcher { get; }

    /// <summary>Call at the end of the derived constructor.</summary>
    protected void Attach()
    {
        Session.StateChanged += _handler;
        ApplyAndPublish(Session.State);
    }

    /// <summary>
    /// Counts the states applied. It changes last, after every other property of that state was set, so a reader that waits
    /// for this property sees a consistent view model (tests do; so can the UI).
    /// </summary>
    public int Revision
    {
        get => _revision;
        private set => SetProperty(ref _revision, value);
    }

    private void ApplyAndPublish(RemoteState state)
    {
        Apply(state);
        Revision++;
    }

    /// <summary>Updates the properties from a state. Runs on the UI thread.</summary>
    protected abstract void Apply(RemoteState state);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Session.StateChanged -= _handler;
        GC.SuppressFinalize(this);
    }
}

/// <summary>Maps a failed command to the localised text shown under the status header.</summary>
public static class FeedbackText
{
    /// <summary>The text for a command outcome, or null when it needs none.</summary>
    public static string? For(CommandOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.Kind switch
        {
            CommandResultKind.Ok => null,
            CommandResultKind.Conflict => AppResources.Get("Feedback_Conflict"),
            CommandResultKind.Rejected => AppResources.Get("Feedback_Rejected"),
            CommandResultKind.Forbidden => AppResources.Get("Feedback_Forbidden"),
            CommandResultKind.NotConnected => AppResources.Get("Feedback_NotConnected"),
            CommandResultKind.ConnectionLost => AppResources.Get("Feedback_ConnectionLost"),
            CommandResultKind.TimedOut => AppResources.Get("Feedback_TimedOut"),
            _ => AppResources.Get("Feedback_Rejected"),
        };
    }
}
