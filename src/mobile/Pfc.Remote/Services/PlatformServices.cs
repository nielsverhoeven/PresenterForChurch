// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Remote.Core;

namespace Pfc.Remote;

/// <summary>Secrets (token, pin) in the OS keystore (Android Keystore, iOS Keychain).</summary>
internal sealed class MauiSecureStore : ISecureStore
{
    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            return await SecureStorage.Default.GetAsync(key).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The keystore can be unreadable after a restore or a lock-screen change. Treat as "not paired": the user pairs again.
            SecureStorage.Default.RemoveAll();
            System.Diagnostics.Debug.WriteLine($"Secure storage unreadable: {ex.GetType().Name}");
            return null;
        }
    }

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default) =>
        SecureStorage.Default.SetAsync(key, value);

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        SecureStorage.Default.Remove(key);
        return Task.CompletedTask;
    }
}

internal sealed class MauiSettingsStore : ISettingsStore
{
    public bool GetBool(string key, bool defaultValue) => Preferences.Default.Get(key, defaultValue);

    public void SetBool(string key, bool value) => Preferences.Default.Set(key, value);
}

internal sealed class MauiDispatcher : IUiDispatcher
{
    public void Post(Action action)
    {
        if (MainThread.IsMainThread)
        {
            action();
        }
        else
        {
            MainThread.BeginInvokeOnMainThread(action);
        }
    }
}

internal sealed class MauiHaptics : IHaptics
{
    public void Success() => Perform(HapticFeedbackType.Click);

    public void Failure() => Perform(HapticFeedbackType.LongPress);

    private static void Perform(HapticFeedbackType type) => MainThread.BeginInvokeOnMainThread(() =>
    {
        try
        {
            HapticFeedback.Default.Perform(type);
        }
        catch (FeatureNotSupportedException)
        {
            // No vibrator: nothing to do.
        }
        catch (PermissionException)
        {
        }
    });
}

internal sealed class MauiKeepAwake : IKeepAwake
{
    public void SetKeepAwake(bool keepOn) => MainThread.BeginInvokeOnMainThread(() => DeviceDisplay.Current.KeepScreenOn = keepOn);
}
