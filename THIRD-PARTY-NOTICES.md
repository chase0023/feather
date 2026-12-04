# Third-party notices

Feather APK is a small front end. It does not contain a bundled Android runtime,
Android SDK, or display server. It uses components that are installed separately
on the PC or downloaded by the user at runtime.

## scrcpy

- Project: https://github.com/Genymobile/scrcpy
- Version used by this build: 3.3.3 (Windows x64 release)
- License: Apache License 2.0 (https://www.apache.org/licenses/LICENSE-2.0)
- Role: provides the low-latency Android display and input window that Feather
  embeds. The scrcpy release archive also contains its own LICENSE file.
- Distribution: not bundled with Feather. If `scrcpy.exe` is not configured,
  Feather downloads the official Windows release at runtime into
  `%LOCALAPPDATA%\FeatherAPK\runtime\scrcpy` after verifying the SHA-256 below.

Pinned download:

```text
https://github.com/Genymobile/scrcpy/releases/download/v3.3.3/scrcpy-win64-v3.3.3.zip
SHA-256: 4B458D33D0436688C69875CD267CAE6FA8BE08AA3C17772EDF3A940A3DC4B17E
```

The hash above is for the source zip downloaded from the official GitHub release,
not for a re-packed archive. Feather checks it before extracting.

## Android SDK and Android Emulator

- Project: https://developer.android.com/studio
- Copyright Google LLC.
- License: Android SDK License Agreement and the Android Emulator terms.
- Role: Feather discovers and runs the SDK tools (`adb`, `emulator`) and an
  Android virtual device that the user has installed. Feather does not download,
  bundle, modify, or redistribute Google's SDK, system images, Play services, or
  emulator binaries.
- The terms that apply to your Android SDK installation are between you and Google.

## Windows and .NET

- Feather targets .NET 8 on Windows. The .NET runtime and WPF are MIT-licensed
  Microsoft components governed by their own notices.
- Windows is a Microsoft product. Feather installs per user and does not modify
  system-wide Windows components.

## Attribution

Feather APK is an independent project. It is not affiliated with, endorsed by,
or sponsored by Google LLC or Genymobile. "Android" is a trademark of Google LLC.
