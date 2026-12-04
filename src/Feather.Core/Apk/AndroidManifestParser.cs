using System.Text.RegularExpressions;

namespace Feather.Core.Apk;

internal sealed record ManifestData(
    string Package,
    string? Label,
    long VersionCode,
    string? VersionName,
    int MinSdk,
    int TargetSdk,
    string? LaunchActivity,
    bool IsSplit,
    IReadOnlyList<string> Permissions);

/// <summary>Maps the decoded AXML tree onto the handful of manifest facts Feather needs.</summary>
internal static class AndroidManifestParser
{
    private static readonly Regex PackagePattern = new(
        @"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static ManifestData Parse(byte[] manifest)
    {
        var document = AxmlReader.Parse(manifest);
        var root = document.Root;

        if (!string.Equals(root.Name, "manifest", StringComparison.Ordinal))
        {
            throw new FeatherException(
                "This APK's manifest is not an Android manifest.",
                "The root element is <" + root.Name + "> instead of <manifest>.");
        }

        var package = root.Attribute("package")?.StringValue?.Trim();
        if (string.IsNullOrEmpty(package) || !PackagePattern.IsMatch(package))
        {
            throw new FeatherException(
                "This APK has an invalid package name.",
                "The manifest package is missing or malformed, so Android cannot install it.");
        }

        var split = root.Attribute("split", AxmlReader.AndroidNamespace)?.StringValue
                    ?? root.Attribute("split")?.StringValue;
        var isSplit = !string.IsNullOrWhiteSpace(split);

        var versionCode = GetLong(root, "versionCode") ?? 0;
        var versionName = GetString(root, "versionName");
        if (string.IsNullOrWhiteSpace(versionName)) versionName = null;

        var usesSdk = root.Children.FirstOrDefault(c => c.Name == "uses-sdk");
        var minSdk = (int)(GetLong(usesSdk, "minSdkVersion") ?? 1);
        var targetSdk = (int)(GetLong(usesSdk, "targetSdkVersion") ?? minSdk);
        if (minSdk < 1) minSdk = 1;
        if (targetSdk < minSdk) targetSdk = minSdk;

        var application = root.Children.FirstOrDefault(c => c.Name == "application");
        var label = application?.Attribute("label", AxmlReader.AndroidNamespace)?.StringValue;
        if (string.IsNullOrWhiteSpace(label)) label = null;

        var launchActivity = FindLauncherActivity(application, package);

        var permissions = new List<string>();
        foreach (var element in root.Children)
        {
            if (element.Name is not ("uses-permission" or "uses-permission-sdk-23")) continue;
            var name = element.Attribute("name", AxmlReader.AndroidNamespace)?.StringValue;
            if (!string.IsNullOrWhiteSpace(name) && !permissions.Contains(name)) permissions.Add(name);
        }

        return new ManifestData(
            package,
            label,
            versionCode,
            versionName,
            minSdk,
            targetSdk,
            launchActivity,
            isSplit,
            permissions);
    }

    private static string? FindLauncherActivity(AxmlElement? application, string package)
    {
        if (application is null) return null;

        foreach (var activity in application.Children)
        {
            if (activity.Name is not ("activity" or "activity-alias")) continue;

            var enabled = activity.Attribute("enabled", AxmlReader.AndroidNamespace)?.BoolValue;
            if (enabled == false) continue;

            var isLauncher = activity.Children
                .Where(filter => filter.Name == "intent-filter")
                .Any(filter => HasAction(filter, "android.intent.action.MAIN") &&
                               HasCategory(filter, "android.intent.category.LAUNCHER"));

            if (!isLauncher) continue;

            var name = activity.Attribute("name", AxmlReader.AndroidNamespace)?.StringValue;
            if (string.IsNullOrWhiteSpace(name)) continue;

            return ResolveClass(name, package);
        }

        return null;
    }

    private static bool HasAction(AxmlElement filter, string expected) =>
        filter.Children.Any(c => c.Name == "action" &&
                                 string.Equals(c.Attribute("name", AxmlReader.AndroidNamespace)?.StringValue,
                                     expected, StringComparison.Ordinal));

    private static bool HasCategory(AxmlElement filter, string expected) =>
        filter.Children.Any(c => c.Name == "category" &&
                                 string.Equals(c.Attribute("name", AxmlReader.AndroidNamespace)?.StringValue,
                                     expected, StringComparison.Ordinal));

    private static string ResolveClass(string name, string package)
    {
        name = name.Trim();
        if (name.StartsWith('.')) return package + name;
        if (name.Contains('.')) return name;
        return package + "." + name;
    }

    private static string? GetString(AxmlElement? element, string name)
    {
        if (element is null) return null;
        var attribute = element.Attribute(name, AxmlReader.AndroidNamespace) ?? element.Attribute(name);
        if (attribute is null) return null;
        if (!string.IsNullOrEmpty(attribute.StringValue)) return attribute.StringValue;
        return attribute.IntValue?.ToString();
    }

    private static long? GetLong(AxmlElement? element, string name)
    {
        if (element is null) return null;
        var attribute = element.Attribute(name, AxmlReader.AndroidNamespace) ?? element.Attribute(name);
        if (attribute is null) return null;
        if (attribute.IntValue.HasValue) return attribute.IntValue.Value;
        if (long.TryParse(attribute.StringValue, out var parsed)) return parsed;
        return null;
    }
}
