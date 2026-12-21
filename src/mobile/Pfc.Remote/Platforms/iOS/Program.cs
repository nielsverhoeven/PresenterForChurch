// SPDX-License-Identifier: GPL-3.0-only
using UIKit;

namespace Pfc.Remote;

public static class Program
{
    // PfcApplication adds the hardware-keyboard commands (arrows, Page Up/Down, Space).
    private static void Main(string[] args) => UIApplication.Main(args, typeof(PfcApplication), typeof(AppDelegate));
}
