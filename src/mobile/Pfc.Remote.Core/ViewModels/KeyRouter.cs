// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Remote.Core;

/// <summary>Keys the app reacts to, independent of the platform's key codes.</summary>
public enum RemoteKey
{
    /// <summary>Volume up: previous (Android only; iOS does not allow it).</summary>
    VolumeUp,

    /// <summary>Volume down: next (Android only).</summary>
    VolumeDown,

    /// <summary>Right arrow.</summary>
    Right,

    /// <summary>Left arrow.</summary>
    Left,

    /// <summary>Down arrow.</summary>
    Down,

    /// <summary>Up arrow.</summary>
    Up,

    /// <summary>Page down (most presenter clickers).</summary>
    PageDown,

    /// <summary>Page up (most presenter clickers).</summary>
    PageUp,

    /// <summary>Space bar.</summary>
    Space,

    /// <summary>Backspace.</summary>
    Backspace,
}

/// <summary>
/// Turns hardware keys (volume buttons, Bluetooth clickers, keyboards) into Previous and Next. Only active while the control
/// screen is in the foreground, so that keys still work normally elsewhere (typing the code, system volume).
/// </summary>
public sealed class KeyRouter
{
    private readonly ControlViewModel _control;
    private readonly SettingsViewModel _settings;

    /// <summary>Creates the router.</summary>
    public KeyRouter(ControlViewModel control, SettingsViewModel settings)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(settings);
        _control = control;
        _settings = settings;
    }

    /// <summary>Set by the control page while it is visible.</summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// Handles a key press. Returns true when the key was used and the platform must not process it further (for example no
    /// volume change). Auto-repeats are swallowed but do nothing, so a held key never skips slides.
    /// </summary>
    public bool TryHandle(RemoteKey key, bool isRepeat)
    {
        if (!IsActive)
        {
            return false;
        }

        bool? forward = key switch
        {
            RemoteKey.VolumeDown when _settings.VolumeKeysEnabled => true,
            RemoteKey.VolumeUp when _settings.VolumeKeysEnabled => false,
            RemoteKey.Right or RemoteKey.Down or RemoteKey.PageDown or RemoteKey.Space => true,
            RemoteKey.Left or RemoteKey.Up or RemoteKey.PageUp or RemoteKey.Backspace => false,
            _ => null,
        };
        if (forward is null)
        {
            return false;
        }

        if (!isRepeat)
        {
            _ = _control.StepAsync(forward.Value);
        }

        return true;
    }
}

/// <summary>Keeps the platform's "screen on" in step with the connection and the setting.</summary>
public sealed class KeepAwakeCoordinator : IDisposable
{
    private readonly SettingsViewModel _settings;
    private readonly RemoteSession _session;
    private readonly IKeepAwake _keepAwake;
    private readonly Action<RemoteState> _handler;
    private readonly Action _changed;

    /// <summary>Creates the coordinator and applies the current state.</summary>
    public KeepAwakeCoordinator(RemoteSession session, SettingsViewModel settings, IKeepAwake keepAwake)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(keepAwake);
        _session = session;
        _settings = settings;
        _keepAwake = keepAwake;
        _handler = _ => Apply();
        _changed = Apply;
        _session.StateChanged += _handler;
        _settings.KeepAwakeChanged += _changed;
        Apply();
    }

    /// <summary>
    /// Applies the current state again. The platform can only keep the screen on while the app has a window, so the
    /// app calls this whenever its window becomes active (the first call, from the constructor, is before that).
    /// </summary>
    public void Apply() => _keepAwake.SetKeepAwake(_settings.ShouldKeepAwake);

    /// <inheritdoc />
    public void Dispose()
    {
        _session.StateChanged -= _handler;
        _settings.KeepAwakeChanged -= _changed;
        _keepAwake.SetKeepAwake(false);
    }
}
