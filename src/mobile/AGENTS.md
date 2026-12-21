<!-- SPDX-License-Identifier: GPL-3.0-only -->
# src/mobile — remote app `Pfc.Mobile.sln`

Purpose: `Pfc.Remote`, the one .NET MAUI app (Android + iOS) that pages through the service (design
`04-remote-control.md`, spec B10). Contract with the server: `../dotnet/Pfc.Contracts` (MIT).

| Project | Purpose |
|---|---|
| `Pfc.Remote` | MAUI single project, app id `org.presenterforchurch.remote`, name "PfC Remote". Views, platform code, DI. Targets `net10.0-android`; `net10.0-ios` is added only on macOS. Min Android 10 (API 29), min iOS 17 |
| `Pfc.Remote.Core` | Plain `net10.0`, **no MAUI dependency**: connection, state, view models. Everything testable lives here |
| `tests/Pfc.Remote.Core.Tests` | xunit; runs on Linux without any workload |

Rules
- Put logic in `Pfc.Remote.Core`; `Pfc.Remote` stays thin (XAML, platform services, composition root).
- MVVM with CommunityToolkit.Mvvm. Warnings are errors. SPDX header on every file.
- The repository uses SHA-256 git object ids: keep `EnableSourceControlManagerQueries=false` and `EnableSourceLink=false`.
- Test the core without MAUI: `dotnet test src/mobile/tests/Pfc.Remote.Core.Tests`.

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
dotnet publish src/mobile/Pfc.Remote -f net10.0-android -c Release -p:AndroidPackageFormat=apk \
  -p:RuntimeIdentifier=android-arm64 -o out/apk     # -> out/apk/org.presenterforchurch.remote-Signed.apk
```
The Release APK is signed with a generated debug key; real signing (keystore from CI secrets) is a CI concern.
iOS: build on macOS only (`dotnet build -f net10.0-ios`), signing through the existing pipeline.
