namespace Feather.Core;

public sealed record CompatibilityResult(
    bool Compatible,
    string? Error,
    string? Hint,
    IReadOnlyList<string> Warnings);

public static class Compatibility
{
    public static CompatibilityResult Check(Apk.ApkInfo apk, Android.DeviceInfo device)
    {
        if (apk.MinSdk > device.Sdk)
        {
            return new CompatibilityResult(
                false,
                $"{apk.DisplayName} needs Android {ApiName(apk.MinSdk)} or newer, but the runtime is Android {device.Release} (API {device.Sdk}).",
                "Use a runtime with a newer Android system image, or try an older release of the app.",
                Array.Empty<string>());
        }

        var supported = new HashSet<string>(device.Abis, StringComparer.OrdinalIgnoreCase);
        if (apk.NativeAbis.Count > 0 && !apk.NativeAbis.Any(supported.Contains))
        {
            return new CompatibilityResult(
                false,
                $"{apk.DisplayName} includes native code for {string.Join(", ", apk.NativeAbis)}, which this runtime does not support.",
                $"The runtime supports {string.Join(", ", device.Abis)}. ARM-only apps need an ARM device; this PC's emulator is x86_64.",
                Array.Empty<string>());
        }

        var warnings = new List<string>();
        if (apk.TargetSdk < 23)
        {
            warnings.Add("This app targets a very old Android version and current Android releases may refuse to install it.");
        }

        if (apk.Permissions.Count > 0)
        {
            warnings.Add($"The app declares {apk.Permissions.Count} permission(s). Feather does not grant any of them automatically.");
        }

        return new CompatibilityResult(true, null, null, warnings);
    }

    private static string ApiName(int api) => api switch
    {
        <= 23 => $"6.0 (API {api})",
        <= 26 => $"8.0 (API {api})",
        <= 29 => $"10 (API {api})",
        <= 31 => $"12 (API {api})",
        <= 33 => $"13 (API {api})",
        <= 34 => $"14 (API {api})",
        <= 35 => $"15 (API {api})",
        _ => $"API {api}"
    };
}
