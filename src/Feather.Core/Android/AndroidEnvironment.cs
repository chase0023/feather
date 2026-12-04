using Feather.Core.Settings;

namespace Feather.Core.Android;

/// <summary>Finds the Android SDK, adb, the emulator and scrcpy without any configuration in the common case.</summary>
public sealed class AndroidEnvironment
{
    private AndroidEnvironment(string? sdkPath, string? adbPath, string? emulatorPath, string? scrcpyPath)
    {
        SdkPath = sdkPath;
        AdbPath = adbPath;
        EmulatorPath = emulatorPath;
        ScrcpyPath = scrcpyPath;
    }

    public string? SdkPath { get; }
    public string? AdbPath { get; }
    public string? EmulatorPath { get; }
    public string? ScrcpyPath { get; }

    public bool HasAdb => !string.IsNullOrWhiteSpace(AdbPath);
    public bool HasEmulator => !string.IsNullOrWhiteSpace(EmulatorPath);

    public static AndroidEnvironment Detect(AppSettings settings)
    {
        var sdk = FirstSdk(
            NormalizeSdk(settings.AndroidSdkPath),
            NormalizeSdk(Environment.GetEnvironmentVariable("ANDROID_HOME")),
            NormalizeSdk(Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")),
            NormalizeSdk(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk")),
            NormalizeSdk(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Android", "android-sdk")),
            NormalizeSdk(@"C:\Android\Sdk"),
            NormalizeSdk(@"C:\Android"));

        var adb = sdk is null ? null : Existing(Path.Combine(sdk, "platform-tools", "adb.exe"));
        adb ??= FindOnPath("adb.exe");

        var emulator = sdk is null ? null : Existing(Path.Combine(sdk, "emulator", "emulator.exe"));
        emulator ??= FindOnPath("emulator.exe");

        var scrcpy = NormalizeScrcpy(settings.ScrcpyPath);
        scrcpy ??= FindScrcpyUnder(Path.Combine(FeatherPaths.RuntimeDir, "scrcpy"));
        scrcpy ??= FindScrcpyUnder(Path.Combine(AppContext.BaseDirectory, "tools", "scrcpy"));
        scrcpy ??= FindOnPath("scrcpy.exe");

        return new AndroidEnvironment(sdk, adb, emulator, scrcpy);
    }

    /// <summary>Raised only when the emulator itself is needed; an already-running device needs adb alone.</summary>
    public async Task<IReadOnlyList<string>> ListAvdsAsync(CancellationToken cancellationToken = default)
    {
        if (!HasEmulator) return Array.Empty<string>();

        try
        {
            var result = await ProcessRunner.RunAsync(
                EmulatorPath!,
                new[] { "-list-avds" },
                TimeSpan.FromSeconds(20),
                cancellationToken).ConfigureAwait(false);

            return result.StandardOutput
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(line => !line.StartsWith("INFO", StringComparison.OrdinalIgnoreCase))
                .Where(line => !line.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase))
                .Where(line => !line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase))
                .Where(line => !line.Contains(' '))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("Could not list AVDs: " + ex.Message);
            return Array.Empty<string>();
        }
    }

    public string? ChooseAvd(IReadOnlyList<string> avds, string? preferred)
    {
        if (avds.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var match = avds.FirstOrDefault(a => string.Equals(a, preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return avds[0];
    }

    public string? FindScrcpy()
    {
        var direct = NormalizeScrcpy(ScrcpyPath);
        if (direct is not null) return direct;

        return FindScrcpyUnder(Path.Combine(FeatherPaths.RuntimeDir, "scrcpy"))
               ?? FindScrcpyUnder(Path.Combine(AppContext.BaseDirectory, "tools", "scrcpy"))
               ?? FindOnPath("scrcpy.exe");
    }

    private static string? NormalizeScrcpy(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim().Trim('"');
        if (Directory.Exists(path)) path = Path.Combine(path, "scrcpy.exe");
        return Existing(path);
    }

    private static string? NormalizeSdk(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (path.Length == 0) return null;

        if (string.Equals(Path.GetFileName(path), "platform-tools", StringComparison.OrdinalIgnoreCase))
        {
            path = Directory.GetParent(path)?.FullName ?? path;
        }

        return Directory.Exists(path) ? path : null;
    }

    private static string? FirstSdk(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (candidate is null) continue;
            if (Existing(Path.Combine(candidate, "platform-tools", "adb.exe")) is not null ||
                Existing(Path.Combine(candidate, "emulator", "emulator.exe")) is not null)
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? FindScrcpyUnder(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return null;
            return Directory.EnumerateFiles(directory, "scrcpy.exe", SearchOption.AllDirectories)
                .FirstOrDefault(File.Exists);
        }
        catch
        {
            return null;
        }
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Existing(Path.Combine(directory.Trim('"'), fileName));
            if (candidate is not null) return candidate;
        }

        return null;
    }

    private static string? Existing(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
}
