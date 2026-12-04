# Feather APK

**Open an APK. It runs.** Feather APK is a small Windows desktop front end for the
Android runtime you already have: the Google Android Emulator (or a USB device),
`adb`, and the open-source [scrcpy](https://github.com/Genymobile/scrcpy) display.

Feather itself is one small WPF executable. There is no emulator engine, dashboard,
store, account, telemetry, or background service in it. The Android VM is a separate
process, started only when you open an APK and stopped when it is no longer needed.

> **Status: 0.1.0 prototype.** The full flow was verified end to end on one Windows 11
> machine with the included sample APK. It is not a universal APK player. Read
> [Compatibility and limits](#compatibility-and-limits) before trying an arbitrary app.

## Contents

- [What works](#what-works)
- [How it works](#how-it-works)
- [Requirements](#requirements)
- [Quick start](#quick-start)
- [Android runtime setup without Android Studio](#android-runtime-setup-without-android-studio)
- [Using Feather](#using-feather)
- [Compatibility and limits](#compatibility-and-limits)
- [Security model](#security-model)
- [Measured resource use](#measured-resource-use)
- [Files and settings](#files-and-settings)
- [Troubleshooting](#troubleshooting)
- [Build, test, package](#build-test-package)
- [Project layout](#project-layout)
- [Credits and licenses](#credits-and-licenses)

## What works

- Drag an `.apk` onto the window, or use **Open APK...**.
- Double-click `.apk` files after enabling the optional per-user association.
- Validates the APK before touching Android: package, a literal manifest label, versions,
  minimum SDK, native ABIs, permissions, and launcher activity. No Android Studio required.
- Reuses an already-running emulator or connected USB device instead of booting another.
- Asks for confirmation before installing onto a USB-connected phone or tablet; an emulator
  that Feather starts or reuses is automatic.
- Boots an AVD headless when no device is online, waits for Android to finish booting,
  installs the APK with `adb`, and launches its launcher activity.
- Starts scrcpy and embeds its window inside Feather. Mouse and keyboard input go to
  the app; the Android navigation bar is available in the mirrored display.
- **Stop app** force-stops the current package and returns to the drop view.
- **Stop Android** shuts down a runtime that Feather started. External devices are
  never shut down by Feather.
- Optional **Keep Android running after Feather closes** for faster subsequent opens.
- Clear, actionable errors for invalid APKs, missing SDK/AVD/scrcpy, Android version
  and CPU incompatibility, signature conflicts, and install failures.
- scrcpy is downloaded from the official GitHub release with a pinned URL and SHA-256
  check if it is not already present or configured.

## How it works

```text
+-------------------------+      +------------------------------------+
| Feather APK (WPF/.NET 8)|      | Android runtime (separate process) |
|                         |      |                                    |
|  drop zone / picker     |      |  emulator -avd ... -no-window      |
|  AXML manifest reader   |----->|  adb install / am start            |
|  compatibility checks   |      |                                    |
|  Win32 child-window host|<-----|  scrcpy H.264 display client       |
+-------------------------+      +------------------------------------+
```

1. The APK is read as a ZIP and its binary `AndroidManifest.xml` is decoded directly.
   Feather does not invoke `aapt`, Java, or Android Studio for this step.
2. `adb devices` is checked. An online emulator or USB device is reused. Otherwise
   Feather starts a configured AVD with `-no-window -no-audio -no-boot-anim
   -gpu swiftshader_indirect` on a free even adb port.
3. Feather waits for `sys.boot_completed`, checks that the device's API level and
   ABIs can run the APK, then runs `adb install -r` and `am start -W`.
4. If needed, Feather downloads the pinned scrcpy Windows release, verifies its
   SHA-256, and extracts it under `%LOCALAPPDATA%\FeatherAPK\runtime\scrcpy`.
5. Feather starts scrcpy with `--no-audio --stay-awake`, locates its SDL window,
   restyles it as a child window, and embeds it with Win32 `SetParent`/`MoveWindow`.
   scrcpy does the decoding and input forwarding; Feather only hosts the window.

Feather does **not** contain an emulator, a translation layer, or a fake runtime.
If no supported Android runtime is installed, it tells you what is missing.

## Requirements

- Windows 10 1809+ or Windows 11, x64.
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) for the
  portable build. (The source can also be built self-contained if you prefer a larger
  single file; the shipped `dist` build is framework-dependent.)
- An Android runtime:
  - Android SDK with `platform-tools\adb.exe` and `emulator\emulator.exe`, plus at
    least one AVD, **or**
  - a USB-connected Android device with USB debugging enabled.
- Hardware virtualization enabled (WHPX, or the Android Emulator Hypervisor Driver).
- Enough RAM for the emulator. The test AVD used 3 GB of guest RAM and roughly
  5 GB of private memory; 16 GB of system RAM is a comfortable target. On a 7.3 GB
  machine the emulator works but Android may show "System UI isn't responding" during
  a cold boot.
- No administrator rights are needed to run Feather or create its per-user shortcut
  and file association.

Android Studio is **not** required by Feather. It is one convenient way to get the
SDK and an AVD; the command-line tools are enough (see the next section).

## Quick start

### Portable

1. Publish or unzip the build so `Feather.exe` is available.
2. Run `Feather.exe`. If Windows blocks a downloaded zip, unblock it in file
   properties first, or build from source.
3. If Feather cannot find the SDK, open **Settings**, choose the SDK folder (the one
   containing `platform-tools` and `emulator`), then pick an AVD. Save.
4. Drag an APK onto the window and wait. The first cold boot of an AVD can take
   one to three minutes. Subsequent opens reuse the running runtime.

### Per-user installer

From a source checkout with the .NET 8 SDK installed:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
# optional: also make Feather the current user's .apk handler
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -Associate
```

The installer copies `Feather.exe` and `uninstall.ps1` to
`%LOCALAPPDATA%\Programs\FeatherAPK`, adds a Start Menu shortcut, and leaves the
Android SDK, AVDs, and their storage alone. It never requests elevation.

Uninstall (keeps settings/logs/scrcpy by default):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1
# also remove settings, logs, and the downloaded display component
powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1 -RemoveData
```

A packaged install also puts `uninstall.ps1` next to `Feather.exe`, so the same
uninstaller is available at
`%LOCALAPPDATA%\Programs\FeatherAPK\uninstall.ps1` without a source checkout.

The in-app settings dialog can toggle the same `.apk` association later. It is
stored under `HKCU\Software\Classes`, not machine-wide. If another application
owned `.apk` before, Feather replaces it for the current user; uninstall only removes
the association if it still points at Feather, and does not automatically restore the
previous handler. Use **Open with** to choose another app afterwards.

## Android runtime setup without Android Studio

If Android Studio is already installed, skip this section and point Feather at its
SDK folder. Otherwise:

1. Install a JDK 17 or newer (the Android command-line tools need Java).
2. Download **Command line tools only** from
   <https://developer.android.com/studio#command-line-tools-only> and extract it, for
   example to `C:\Android\cmdline-tools\latest`.
3. Use `sdkmanager` to install the tools and one x86_64 system image. Adjust the
   package versions if you prefer another Android release:

```powershell
$sdk = "$env:LOCALAPPDATA\Android\Sdk"
$sdkManager = "C:\Android\cmdline-tools\latest\bin\sdkmanager.bat"
& $sdkManager --sdk_root=$sdk --licenses
& $sdkManager --sdk_root=$sdk "platform-tools" "emulator" "platforms;android-36" `
    "system-images;android-36;google_apis;x86_64"
```

4. Create an AVD:

```powershell
$avdManager = "C:\Android\cmdline-tools\latest\bin\avdmanager.bat"
& $avdManager create avd -n Feather -k "system-images;android-36;google_apis;x86_64" `
    --device "pixel_6"
```

5. Start Feather and set **SDK folder** to `$sdk`. The AVD list should show
   `Feather`. If the emulator cannot start, run `emulator-check accel` and read the
   [emulator acceleration documentation](https://developer.android.com/studio/run/emulator-acceleration).

> The standard commands above are what the Android documentation prescribes. This
> build was verified against an SDK/AVD that was already installed; the blank-PC,
> command-line-only path was not repeated from scratch here.

Use a `google_apis` image if the app needs Google Play services; use
`google_apis_playstore` if it needs the Play Store. If you need a device image for
another architecture, create it yourself; Feather does not download system images.

A physical device also works: enable Developer options, enable USB debugging, connect
it, accept the RSA prompt, and make sure `adb devices` shows it as `device`. Feather
will reuse it instead of starting an AVD.

## Using Feather

- **Drop an APK** anywhere on the window, or press **Open APK...**. The app is
  validated, installed, started, and mirrored. The status bar shows what is happening.
- **Stop app** stops the current package. The APK stays installed in the Android VM,
  and the Android runtime stays available for another APK.
- **Stop Android** appears only when this Feather session started the emulator. It
  stops that emulator; it will not touch an external emulator or USB device.
- **Settings** lets you set the SDK folder, AVD name (editable; blank means the first
  available AVD), scrcpy path, and the two behaviors below. **Download** fetches and
  verifies the pinned scrcpy release.
- **Keep Android running after Feather closes** (off by default): leaves an emulator
  that Feather started running after the window closes. Closing Feather always kills
  the display and stops the current app; external devices and emulators are otherwise
  left alone.
- **Open .apk files with Feather APK**: writes the per-user association described
  above. If Feather is already running, a second `--open` launch forwards the path to
  the running instance through a local named pipe and exits.

Closing Feather while a display is embedded takes a few seconds while it stops the app
and shuts down an emulator it owns (unless **Keep Android running** is checked). The
window is not left running in the background.

## Compatibility and limits

Feather is deliberately honest about what it is: a front end for a real Android
device/emulator. It is not "run any APK on Windows" and does not emulate an
additional compatibility layer.

### It checks these before installing

- **Package and manifest**: the APK must be a ZIP with a decodable binary
  `AndroidManifest.xml` and a valid package name. Split/configuration APKs (`.apks`,
  `.xapk`, `.aab`) are rejected with an explanation; pick a single runnable base APK.
- **Minimum SDK**: `minSdkVersion` must be <= the runtime's API level.
- **CPU**: if the APK ships native libraries under `lib/`, at least one of its ABIs
  must be supported by the runtime. ARM-only APKs do not run on a stock x86_64
  emulator and are rejected before install with an ABI message.
- **Launcher activity**: Feather reads the MAIN/LAUNCHER activity. If none can be
  determined, starting the app fails with a clear message rather than pretending it
  launched.
- **Labels are best-effort**: `android:label` is only used when it is literal text. If the
  APK stores its name as a resource reference such as `@string/app_name`, Feather shows
  the package name instead of resolving `resources.arsc`.
- **Installing on a physical device is never automatic**: Feather asks before installing
  an APK onto a phone or tablet connected by USB. Confirm only APKs you trust.

### What can still go wrong

- **Google Play services / Play Integrity.** A stock `google_apis` image includes Play
  services, but SafetyNet/Play Integrity attestation, banking, DRM, and some sign-in
  flows commonly refuse emulators. Use a `google_apis_playstore` image only if you
  have accepted Google's terms; Feather does not include the Play Store.
- **ARM-only apps.** Many modern APKs are ARM-only. They fail the ABI check on an
  x86_64 image. Feather does not ship ARM translation, and ARM system images are slow
  or unsupported on many x64 PCs.
- **Apps that detect emulators/root**, require hardware-backed keystores, specific
  cameras/sensors, or multi-window/Chromebook features may behave incorrectly.
- **Split apps, instant apps, and app bundles** are not supported. One APK is opened
  at a time; previously installed apps stay installed in the AVD, and dependencies
  shipped separately are not installed for you.
- **Audio is off.** scrcpy runs with `--no-audio`; Feather does not provide a volume
  UI or Windows audio routing.
- **Performance** depends on the host. Software GPU rendering is used so headless
  boot is reliable; 3D apps and games may be slow. The first cold boot is the slowest
  part; keeping the runtime alive makes later opens faster.
- **Android data persists in the AVD.** Stopping an app does not uninstall it. Remove
  apps or reset the AVD with the Android tools if you need a clean state. Feather does
  not silently wipe user data.
- **Windows 10/11 x64 only.** Windows Subsystem for Android is not used; Microsoft
  ended WSA support in 2025, and Feather does not depend on it.
- **The front end targets .NET 8**, whose Microsoft support ended in November 2026.
  Moving to a supported target is a known follow-up; the shipped framework-dependent
  build still requires the .NET 8 Desktop Runtime.
- **No universal APK compatibility claim.** A successful install is not a guarantee
  that the app will run or be usable.

## Security model

- APKs are treated as untrusted input. Feather performs structural validation in a
  bounded parser (8 MB manifest limit, depth/element caps) before invoking Android.
- The APK executes inside the Android guest, not as a Windows process. Feather does
  not ask Android to auto-grant permissions (`adb install` is not given `-g`);
  dangerous runtime permissions are presented by Android for the user to decide.
- Feather does not disable Android security features or enable root. It uses the AVD
  or device as configured.
- **This is not a hard security boundary.** A malicious APK could try to exploit the
  emulator, the Android system image, or `adb`; Feather does not add a custom sandbox
  around them. Use a disposable AVD and current SDK/system images for hostile files.
- The emulator is a local process. `adb` is used over its normal local connection;
  Feather does not open a public network port or install a service.
- Only scrcpy is downloaded automatically, from its official GitHub release, after a
  SHA-256 check. The Android SDK and emulator are discovered, never downloaded or
  redistributed by Feather. Set a local scrcpy path to avoid the download entirely.
- No telemetry, analytics, accounts, or update checker. Logs stay on the PC and
  contain package names, paths, adb/scrcpy output, and errors; review them before
  sharing. scrcpy is started with `--no-audio` and `--no-clipboard-autosync`, so no
  audio is captured or routed and the Windows clipboard is not synchronized with Android.
- Feather asks before installing onto a physical USB-connected device. The prompt names
  the APK and device; declining installs and starts nothing.

## Measured resource use

Measured on 2026-12-04 on the development machine, not a controlled benchmark:

| Item | Measurement |
| --- | --- |
| Host | AMD Ryzen 3 7320U (4 cores / 8 threads), 7.3 GB RAM, Windows 11 25H2 (26200), WHPX |
| Test runtime | AVD `Medium_Phone_API_36.1`, Android 16 / API 36, x86_64, 1080x2400, 3 GB guest RAM |
| Feather front end, idle after launch | ~112 MB working set, ~64 MB private bytes |
| Feather start to main window | 1.16 s cold (framework-dependent build) |
| Feather idle CPU | ~0% sampled over 6 s; ~145 ms to close when no runtime is active |
| scrcpy display client | ~9-15 MB working set, ~105-113 MB private bytes |
| Android emulator (headless `qemu-system-x86_64-headless`) | ~790 MB working set, ~4.98 GB private bytes |
| First cold boot of the AVD | ~100-114 s on this host |
| Feather install | one 325 KB `Feather.exe` |
| Downloaded scrcpy 3.3.3 folder | 16.2 MB |
| Android SDK (installed separately) | 4.31 GB |
| Test AVD data (installed separately) | 6.1 GB |

The front end is small; the Android runtime is the heavy part. Working set varies with
window state and graphics activity, so the ranges above are more meaningful than a
single sample. The emulator's private bytes include its guest RAM allocation plus emulator overhead. Feather
does not keep polling or run a service in the background; CPU is consumed by the
emulator and scrcpy while they are active.

## Files and settings

The app writes no files next to `Feather.exe`; the installer only adds
`uninstall.ps1` there.

| Path | Purpose |
| --- | --- |
| `%APPDATA%\FeatherAPK\settings.json` | SDK/AVD/scrcpy paths and the two behavior flags |
| `%LOCALAPPDATA%\FeatherAPK\logs\feather.log` | Feather, adb, and scrcpy diagnostics (rotated at ~512 KB) |
| `%LOCALAPPDATA%\FeatherAPK\runtime\scrcpy` | Downloaded scrcpy when no local copy is configured |
| `%LOCALAPPDATA%\Programs\FeatherAPK` | Installer destination; also holds the installed `uninstall.ps1` |

Settings are saved atomically. If the file is damaged, Feather falls back to detection
defaults instead of refusing to start.

## Troubleshooting

### "Android platform tools (adb) were not found" or "No Android runtime was found"

Install Android SDK Platform-Tools and the Emulator, or set the SDK folder in
Settings to the directory containing `platform-tools` and `emulator`. The error view
includes the exact paths Feather inspected.

### "No Android virtual device (AVD) exists"

Create an AVD with Android Studio's Device Manager or `avdmanager` (see above). If
you have several, choose one in Settings; leaving the field blank uses the first.

### The emulator exits or never comes online

- Check that virtualization is enabled in firmware and in Windows Features (Windows
  Hypervisor Platform / Virtual Machine Platform), then verify with
  `emulator-check accel`.
- Try a smaller/older x86_64 system image or close memory-hungry applications.
- Look at `%LOCALAPPDATA%\FeatherAPK\logs\feather.log` for the emulator's own tail.
- A first boot may take minutes on a slow disk. Feather waits up to 4 minutes after
  the device appears, then reports the timeout instead of hanging forever.

### A connected device is "unauthorized" or "offline"

Unlock the device and accept the USB debugging prompt, or reconnect it and run
`adb kill-server`. Feather refuses to guess and explains the state.

### scrcpy download fails

The download needs access to `github.com`. If a proxy blocks it, download the release
manually, verify its SHA-256 against the value in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), extract it, and set the path to
`scrcpy.exe` in Settings. A local scrcpy can be used without any download.

### The display closes with "Display closed. The app is still running."

scrcpy exited (device disconnected, a crash, or its window was closed). The APK on the
Android device was not uninstalled. Press **Stop app**, check the log, and try opening
the APK again. If it repeats, run the same `scrcpy --serial ...` command manually to
see its output.

### "System UI isn't responding", black screens, or very slow input

The emulator is short on CPU/RAM or still finishing a cold boot. Close other heavy
apps, wait for boot to settle, or use a machine with more memory. Feather keeps
soft rendering (`swiftshader_indirect`) for headless reliability; that trade-off is
intentional.

### An install fails

The error view includes the relevant `adb` output and, where possible, a specific
hint: signature mismatch, insufficient storage, incompatible ABI/SDK, or verifier
rejection. Use **Copy details** for a bug report. Feather does not hide install
failures behind a generic "something went wrong".

## Build, test, package

Prerequisites: .NET 8 SDK (and, only for rebuilding the test APK, a JDK and Android
build-tools). The application has no NuGet package dependencies.

```powershell
dotnet build .\FeatherApk.sln -c Release
dotnet run --project .\src\Feather.App\Feather.App.csproj
powershell -ExecutionPolicy Bypass -File .\scripts\test.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
```

`publish.ps1` creates a framework-dependent single-file executable in `dist\Feather`
and a `dist\FeatherAPK-win-x64.zip`. The exe still needs the .NET 8 Desktop Runtime
on the target PC. Use a self-contained publish if you want to avoid that prerequisite:

```powershell
dotnet publish .\src\Feather.App\Feather.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -o .\dist\Feather-selfcontained
```

That is intentionally not the default: it makes the download much larger. Feather is
small on disk because it shares the installed .NET runtime.

Tests are a dependency-free console harness in `tests\Feather.Core.Tests`. They cover
manifest decoding, APK validation failures, and compatibility rules. `scripts\test.ps1`
returns a non-zero exit code on failure.

The included `testdata\feather-test.apk` is a tiny signed sample (`com.feather.sample`)
used for end-to-end checks. `scripts\build-test-apk.ps1` rebuilds it with `aapt2`,
`d8`, `zipalign`, and `apksigner` when a JDK and build-tools are available.

## Project layout

```text
src/Feather.App/          WPF window, drag/drop, settings, scrcpy window embedding
src/Feather.Core/
  Apk/                    APK ZIP reader, binary AXML parser, manifest facts
  Android/                SDK detection, adb, emulator lifecycle, scrcpy
  Settings/               settings model and atomic JSON store
tests/Feather.Core.Tests/ dependency-free test harness
scripts/                  publish, install, uninstall, test, sample APK builder
testdata/                 signed sample APK and its source
packaging/                (reserved) packaging assets
docs/                     (reserved) additional documentation
```

## Credits and licenses

Feather APK is MIT-licensed (see [LICENSE](LICENSE)). It uses:

- [scrcpy](https://github.com/Genymobile/scrcpy) by Genymobile, Apache-2.0, for the
  Android display and input client. Not bundled; downloaded only on demand and verified.
- The Android SDK and Android Emulator by Google, under Google's SDK terms. Not
  bundled or redistributed; you install and license them yourself.

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for versions, download URLs, and
the pinned SHA-256. Feather APK is independent and not affiliated with Google LLC or
Genymobile. "Android" is a trademark of Google LLC.
