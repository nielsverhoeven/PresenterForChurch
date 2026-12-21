// SPDX-License-Identifier: GPL-3.0-only
using Android.App;
using Android.Content.PM;
using Android.Views;
using Pfc.Remote.Core;

namespace Pfc.Remote;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    // Key codes we consumed on key-down: their key-up must be consumed too, or the system would still react (volume).
    private readonly HashSet<Keycode> _consumed = [];

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is not null && Map(e.KeyCode) is { } key
            && IPlatformApplication.Current?.Services.GetService<KeyRouter>() is { } router)
        {
            if (e.Action == KeyEventActions.Down)
            {
                if (router.TryHandle(key, e.RepeatCount > 0))
                {
                    _consumed.Add(e.KeyCode);
                    return true;
                }
            }
            else if (e.Action == KeyEventActions.Up && _consumed.Remove(e.KeyCode))
            {
                return true;
            }
        }

        return base.DispatchKeyEvent(e);
    }

    // Volume keys, hardware keyboards and Bluetooth presenter clickers (which send arrows, Page Up/Down or media keys).
    private static RemoteKey? Map(Keycode code) => code switch
    {
        Keycode.VolumeDown => RemoteKey.VolumeDown,
        Keycode.VolumeUp => RemoteKey.VolumeUp,
        Keycode.DpadRight => RemoteKey.Right,
        Keycode.DpadLeft => RemoteKey.Left,
        Keycode.DpadDown => RemoteKey.Down,
        Keycode.DpadUp => RemoteKey.Up,
        Keycode.PageDown or Keycode.MediaNext => RemoteKey.PageDown,
        Keycode.PageUp or Keycode.MediaPrevious => RemoteKey.PageUp,
        Keycode.Space => RemoteKey.Space,
        Keycode.Del => RemoteKey.Backspace,
        _ => null,
    };
}
