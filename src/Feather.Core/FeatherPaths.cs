namespace Feather.Core;

/// <summary>
/// Settings live in %APPDATA%; downloaded runtime components and logs live in
/// %LOCALAPPDATA%. Nothing is written next to the executable.
/// </summary>
public static class FeatherPaths
{
    public static string AppData { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FeatherAPK");

    public static string LocalData { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeatherAPK");

    public static string RuntimeDir => Path.Combine(LocalData, "runtime");
    public static string LogsDir => Path.Combine(LocalData, "logs");
    public static string SettingsFile => Path.Combine(AppData, "settings.json");
    public static string LogFile => Path.Combine(LogsDir, "feather.log");
    public static string EmulatorLogFile => Path.Combine(LogsDir, "emulator.log");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(AppData);
        Directory.CreateDirectory(LocalData);
        Directory.CreateDirectory(LogsDir);
    }
}
