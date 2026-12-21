// SPDX-License-Identifier: GPL-3.0-only
using Android.App;
using Android.Runtime;

namespace Pfc.Remote;

[Application]
public class MainApplication : MauiApplication
{
    public MainApplication(IntPtr handle, JniHandleOwnership ownership)
        : base(handle, ownership)
    {
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
