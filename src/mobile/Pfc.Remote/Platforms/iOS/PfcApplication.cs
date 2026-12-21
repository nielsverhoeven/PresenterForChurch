// SPDX-License-Identifier: GPL-3.0-only
using Foundation;
using ObjCRuntime;
using Pfc.Remote.Core;
using UIKit;

namespace Pfc.Remote;

/// <summary>
/// The application object, last in the responder chain. Its <see cref="KeyCommands"/> make a Bluetooth clicker or a hardware
/// keyboard page through the service: the arrows, Page Up/Down and Space. A text field that has focus handles these keys
/// first (they never reach here), and <see cref="KeyRouter"/> only acts while the control screen is in front.
/// iOS does not allow an app to use the volume buttons (App Store guideline 2.5.9), so there is no volume handling here.
/// </summary>
/// <remarks>UNVERIFIED on a device: written from the UIKit documentation; see src/mobile/AGENTS.md.</remarks>
[Register("PfcApplication")]
public class PfcApplication : UIApplication
{
    private static readonly UIKeyCommand[] Commands =
    [
        Key(UIKeyCommand.RightArrow, "pfcNext:"),
        Key(UIKeyCommand.DownArrow, "pfcNext:"),
        Key(UIKeyCommand.PageDown, "pfcNext:"),
        Key(new NSString(" "), "pfcNext:"),
        Key(UIKeyCommand.LeftArrow, "pfcPrevious:"),
        Key(UIKeyCommand.UpArrow, "pfcPrevious:"),
        Key(UIKeyCommand.PageUp, "pfcPrevious:"),
    ];

    /// <summary>Creates the object (iOS creates it from <c>Program.cs</c>).</summary>
    protected PfcApplication()
    {
    }

    /// <summary>Creates the managed side of an object iOS already created.</summary>
    protected PfcApplication(NativeHandle handle)
        : base(handle)
    {
    }

    private static UIKeyCommand Key(NSString input, string action)
    {
        UIKeyCommand command = UIKeyCommand.Create(input, (UIKeyModifierFlags)0, new Selector(action));
        if (OperatingSystem.IsIOSVersionAtLeast(15))
        {
            // Without this a focused scroll view or the system takes the arrow keys before the app sees them.
            command.WantsPriorityOverSystemBehavior = true;
        }

        return command;
    }

#pragma warning disable CS8764 // the UIKit binding's nullability differs between SDK versions
    public override UIKeyCommand[] KeyCommands => Commands;
#pragma warning restore CS8764

    [Export("pfcNext:")]
    public void OnNext(UIKeyCommand command) => Route(RemoteKey.PageDown);

    [Export("pfcPrevious:")]
    public void OnPrevious(UIKeyCommand command) => Route(RemoteKey.PageUp);

    private static void Route(RemoteKey key) =>
        IPlatformApplication.Current?.Services.GetService<KeyRouter>()?.TryHandle(key, isRepeat: false);
}
