// SPDX-License-Identifier: GPL-3.0-only
using Foundation;

namespace Pfc.Remote;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
