namespace Feather.Core.Settings;

public sealed class AppSettings
{
    /// <summary>Android SDK root. Empty means auto-detect.</summary>
    public string? AndroidSdkPath { get; set; }

    /// <summary>AVD to boot. Empty means the first AVD installed.</summary>
    public string? AvdName { get; set; }

    /// <summary>scrcpy.exe. Empty means auto-detect or download.</summary>
    public string? ScrcpyPath { get; set; }

    /// <summary>Use this adb serial instead of auto-selecting a running device.</summary>
    public string? DeviceSerial { get; set; }

    /// <summary>Leave the emulator running after Feather exits.</summary>
    public bool KeepRuntimeOnExit { get; set; }

    /// <summary>Longest screen edge passed to scrcpy (px). 0 = device native.</summary>
    public int MaxDisplaySize { get; set; } = 1600;

    public string? LastApkDirectory { get; set; }
}
