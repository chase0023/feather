namespace Feather.Core.Apk;

/// <summary>Everything Feather understands about an APK before installing it.</summary>
public sealed record ApkInfo
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required long FileSize { get; init; }
    public required string Package { get; init; }
    public string? Label { get; init; }
    public long VersionCode { get; init; }
    public string? VersionName { get; init; }
    public int MinSdk { get; init; } = 1;
    public int TargetSdk { get; init; } = 1;
    public string? LaunchActivity { get; init; }
    public required IReadOnlyList<string> NativeAbis { get; init; }
    public IReadOnlyList<string> Permissions { get; init; } = Array.Empty<string>();

    public string DisplayName => string.IsNullOrWhiteSpace(Label) ? Package : Label!;

    public string SizeText => FileSize >= 1024 * 1024
        ? $"{FileSize / 1024.0 / 1024.0:0.0} MB"
        : $"{Math.Max(1, FileSize / 1024)} KB";
}
