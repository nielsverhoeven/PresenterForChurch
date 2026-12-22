<!-- SPDX-License-Identifier: GPL-3.0-only -->
# src/mobile — remote app `Pfc.Mobile.sln`

Purpose: `Pfc.Remote`, the one .NET MAUI app (Android + iOS) that pages through the service (design
`04-remote-control.md`, spec B10). Contract with the server: `../dotnet/Pfc.Contracts` (MIT).

| Project | Purpose |
|---|---|
| `Pfc.Remote` | MAUI single project, app id `org.presenterforchurch.remote`, name "PfC Remote". Pages, platform code, composition root. Targets `net10.0-android`; `net10.0-ios` is added only on macOS. Min Android 10 (API 29), min iOS 17 |
| `Pfc.Remote.Core` | Plain `net10.0`, **no MAUI dependency**: pairing, pinning, connection, state, view models, strings. Everything testable lives here |
| `tests/Pfc.Remote.Core.Tests` | xunit; runs on Linux without any workload, against the **real** `Pfc.Server.RemoteServer` in-process (127.0.0.1, ephemeral port) plus a scriptable fake server for cases the real one never produces |

Rules
- Put logic in `Pfc.Remote.Core`; `Pfc.Remote` stays thin (XAML, platform services, composition root).
- MVVM with CommunityToolkit.Mvvm. Warnings are errors. SPDX header on every file.
- The repository uses SHA-256 git object ids: keep `EnableSourceControlManagerQueries=false` and `EnableSourceLink=false`.
- JSON only through `PfcJsonContext` (source generated); the app is trimmed/AOT-compiled in Release. No reflection bindings: XAML with `x:DataType` (compiled bindings), no `new Binding("Path")` in code.
- Pinning is never weakened. The single provisional (accept-any) certificate callback is `SpkiPinValidator.Provisional()`, used for `pair/start` of the typed-code flow only, followed by an HMAC proof check *and* a check that the announced key is the presented certificate's key.
- Strings live in `Pfc.Remote.Core/Resources/AppResources.resx` (+ `.nl`, `.de` and `.fr.resx`); a test fails when a key is missing in a language or the placeholders differ. XAML uses `{app:Translate Key}`. The device language selects the language (English when it is another one); `InvariantGlobalization` is **false** in the app and in the test project for that reason.

## Structure of `Pfc.Remote.Core`
| Folder | Contents |
|---|---|
| `Pairing/` | `PairingClient` (QR and typed-code flows), `SpkiPinValidator` (shared by `SocketsHttpHandler` and `ClientWebSocket`), `PairedServer`, `ServerAddress` |
| `Connection/` | `RemoteConnection` (WSS client: hello/welcome, version check, ordered events, gap → `snapshot.request`, ping latency, reconnect with backoff, commands with `requestId`/`expectedSeq`, one navigation at a time), `RemoteSession` (owns the stored pairing and the current connection; forgets the pairing only on an explicit `bye revoked`), `CommandOutcome` |
| `State/` | `RemoteState` and the pure `RemoteStateReducer` (snapshot replaces; events only in sequence; duplicates ignored; gap → wait for snapshot) |
| `ViewModels/` | `PairingViewModel`, `ControlViewModel`, `ServiceViewModel`, `SlidesViewModel`, `SettingsViewModel`, `KeyRouter` (volume keys, clickers, keyboards), `KeepAwakeCoordinator`. `SessionViewModel.Revision` changes last in every update |
| `Platform/` | Abstractions the platform implements: `ISecureStore`, `IServiceDiscovery`, `IHaptics`, `IKeepAwake`, `ISettingsStore`, `IUiDispatcher` (+ in-memory fakes) |

## Behaviour that must not regress
- A command is sent **once**. If the connection breaks before its `result`, the caller gets `ConnectionLost`; after reconnecting the app starts from a fresh snapshot. Commands issued while not connected are refused (`NotConnected`), never queued.
- `slide.next`/`slide.prev` carry `expectedSeq` = the seq the UI shows; navigation is serialised (`_navLock`): a second tap waits for the first result and for its event, and uses `max(State.Seq, lastOk)`; `conflict` → snapshot if the state is behind, retried **once** only when an unrelated bump left the live item/slide unchanged (other remote moved the slide → no step); conflict feedback survives its own seq change.
- Reconnect: immediately, then 250 ms, 500 ms, 1 s, 2 s (repeating). `RemoteSession.OnResume()` (app returns to the foreground / network changed) reconnects at once.
- Explicit `bye revoked` → `Revoked`, pairing deleted, UI returns to pairing. An unknown token (`unauthorized`, 401 at upgrade or `bye unauthorized`) → `Unauthorized`: the pairing is **kept**, the banner says PfC no longer knows this phone and offers "Pair again" (user action). Different protocol version → `UnsupportedVersion`, no retry loop. Pin mismatch → `CertificateRejected`, no retry loop until the user retries.
- Volume keys are consumed only while the control screen is in front and the option is on (Android only; iOS forbids it, guideline 2.5.9). Auto-repeat never skips slides.

## Tests
```
dotnet test src/mobile/tests/Pfc.Remote.Core.Tests     # ~106 tests, a few seconds; no sleeps as synchronisation
```
Test classes: `PairingTests` (both flows, wrong code, tampered proof, key ≠ presented certificate, rate/open errors), `ReducerTests`, `ConnectionTests` (real server: snapshot, next/previous through every item type, two clients, conflict, duplicate request id, server restart, revoke, version, stage-viewer, loopback latency) and `ViewModelTests`. The server project references (`Pfc.Server`, `Pfc.Show`, `Pfc.Domain`) belong to the test project only.

## Building the Android app (Linux, also what CI does)
One-off set-up (no Visual Studio needed):
1. JDK 17 or 21 (`JAVA_HOME`), e.g. apt `openjdk-21-jdk-headless`.
2. `dotnet workload install maui-android` (installs into `~/.dotnet` when the SDK is distro-built).
3. Android SDK in `$ANDROID_HOME` (`cmdline-tools/latest`, then
   `sdkmanager "platform-tools" "platforms;android-36" "build-tools;36.0.0"`).

Build and package:
```
export ANDROID_HOME=$HOME/android-sdk ANDROID_SDK_ROOT=$HOME/android-sdk JAVA_HOME=/usr/lib/jvm/java-21-openjdk-amd64
dotnet build   src/mobile/Pfc.Remote -f net10.0-android
dotnet publish src/mobile/Pfc.Remote -f net10.0-android -c Release -p:AndroidPackageFormat=apk -o out/apk
#   -> out/apk/org.presenterforchurch.remote-Signed.apk   (~32 MB, arm64-v8a + x86_64)
```
The Release APK is signed with a generated debug key (sideloading only); real signing (keystore from CI secrets) is a CI concern.
iOS: build on macOS only (`dotnet build -f net10.0-ios`; with an Xcode older than the workload expects, name its iOS version: `-f net10.0-ios26.0 -p:PfcIosTarget=net10.0-ios26.0`), signing through the existing pipeline.
Try it without a phone: `dotnet run --project src/dotnet/Pfc.Server.Simulator -- --bind <lan-ip> --pair-code 123456 --print-qr`.

## Packages
`Microsoft.Maui.Controls` (MIT), `CommunityToolkit.Mvvm` (MIT), `ZXing.Net.Maui.Controls` 0.10.4 (MIT; pulls `ZXing.Net.Maui` MIT and `ZXing.Net` Apache-2.0; AndroidX CameraX on Android). QR scanning was chosen over ML Kit based scanners to stay free of proprietary Google components.

## Running on an emulator without hardware acceleration (first done 2026-12-21)
The Android emulator runs in the cloud build environment without KVM: `sdkmanager "emulator" "system-images;android-30;default;x86_64"`,
an AVD of that image, and `ANDROID_I_WANT_MY_TCG=yes emulator -avd <name> -no-window -no-audio -accel off -gpu swiftshader_indirect`.
It is slow (boot about 7 minutes, install about 4, the first HTTPS request can pass the 10 s pairing timeout: press Connect again).
On this software-emulated CPU a float-to-int conversion of NaN gives the largest integer, and MAUI then gives every view
without an explicit minimum size an endless minimum: pages are blank. That is the emulator, not the app (real phones and
emulators with hardware acceleration are not affected). For a screenshot run only, reset the minimum of such views in a
local, uncommitted `ViewHandler.ViewMapper.AppendToMapping` in `MauiProgram`.
An `android-34;google_atd` image works too, but its apps draw nothing (black screenshots) until
`adb shell setprop debug.hwui.drawing_enabled 1` is set before the app starts. If Connect keeps failing with "cannot be reached",
the emulator is too slow for the 5 s TLS handshake limit of the server; press Connect again, or lengthen the limits in a local,
uncommitted build.
Verified this way: start, pairing by address and code with the check code and Allow, connect, Next, service list, slide list.
Rule learned there: services built by the container must not touch Activity-bound platform APIs in their constructor
(`DeviceDisplay.KeepScreenOn` threw "current Activity cannot be detected" and killed the app at start); apply such state
when the window is active.

## Needs verification on real devices
1. **Pinning on both platforms**: `SocketsHttpHandler` and managed `ClientWebSocket` with `RemoteCertificateValidationCallback` against a PfC with a self-signed certificate (B10 AC1). The same code is exercised by the tests on Linux; Android and iOS use the same managed stack, but this must be confirmed once per OS.
2. **Android**: volume keys consumed in `MainActivity.DispatchKeyEvent` (and volume HUD not shown), Bluetooth clicker keys, `NsdManager` discovery (`AndroidServiceDiscovery`, uses the API-34-deprecated `ResolveService`), camera permission flow and ZXing scan, `SecureStorage`, haptics, keep-awake, the strings following the device language, reconnect within 2 s after Wi-Fi off/on.
3. **iOS (unverified, never compiled here)**: `Platforms/iOS/PfcApplication.cs` (hardware-keyboard `UIKeyCommand`s on the `UIApplication` subclass), `Platforms/iOS/IosServiceDiscovery.cs` (`NSNetServiceBrowser`), `Info.plist`, `Program.cs`, `AppDelegate.cs`. Check: local-network prompt and Bonjour discovery, manual address when the permission is refused (AC7), clicker keys, QR scan, socket revival after background (the app reconnects on resume), App Store guideline 2.5.9 (no volume handling exists on iOS).
4. Layout on a tablet (side-by-side threshold: width ≥ 720 and landscape), glare in a dark room, thumb reach of NEXT.

## Known gaps (v0.1)
- No Android foreground-service notification controls, no slide thumbnails, stage message, timers, lower thirds, Live Activity (all post-MVP in the design).
- iOS permission prompts (`NSLocalNetworkUsageDescription`, `NSCameraUsageDescription`) are translated in `Platforms/iOS/Resources/<language>.lproj/InfoPlist.strings`; not yet seen on a device.
- Discovery shows the server name and the address from mDNS; the SPKI hash in the TXT record is deliberately not trusted (pairing always proves the key).
- Needs a real phone: the check-code card, header-token WebSocket upgrade on Android/iOS, 401 detection by message text (`ClientWebSocket.HttpStatusCode` is 0 here), pinning on both OSes, `UiGuard` swallowing handler exceptions, iOS `UIKeyCommand` constants and `NativeHandle` constructor (iOS code was not compiled on Linux).
- `ClientWebSocket` redirect behaviour is the runtime default (only `SocketsHttpHandler`/`PairingClient` set `AllowAutoRedirect=false`).
- No UI automation tests (AC4 in CI is covered at view-model level against the real server and the simulator).
