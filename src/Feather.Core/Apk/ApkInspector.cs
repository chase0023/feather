using System.IO.Compression;

namespace Feather.Core.Apk;

/// <summary>Reads package facts straight out of the APK — no Android tooling required.</summary>
public static class ApkInspector
{
    private const long MaxManifestBytes = 8 * 1024 * 1024;

    public static ApkInfo Inspect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new FeatherException("No APK was selected.");
        }

        filePath = Path.GetFullPath(filePath);

        if (!File.Exists(filePath))
        {
            throw new FeatherException("That APK no longer exists.", filePath);
        }

        var file = new FileInfo(filePath);
        if (file.Length == 0)
        {
            throw new FeatherException("That APK is empty.", "The file has zero bytes — pick a different APK.");
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

            var manifestEntry = archive.Entries.FirstOrDefault(entry =>
                string.Equals(entry.FullName, "AndroidManifest.xml", StringComparison.OrdinalIgnoreCase));

            if (manifestEntry is null)
            {
                throw new FeatherException(
                    "That file is a ZIP archive, not an Android APK.",
                    "AndroidManifest.xml is missing. APK bundles (.apks, .xapk, .aab) must be exported as a single .apk first.");
            }

            var manifestBytes = ReadEntry(manifestEntry);
            var manifest = AndroidManifestParser.Parse(manifestBytes);

            if (manifest.IsSplit)
            {
                throw new FeatherException(
                    "This is a split (configuration) APK, not a runnable app.",
                    "Pick the base APK. Split bundles such as .apks or .xapk are not supported yet.");
            }

            var abis = ReadNativeAbis(archive);

            return new ApkInfo
            {
                FilePath = filePath,
                FileName = file.Name,
                FileSize = file.Length,
                Package = manifest.Package,
                Label = manifest.Label,
                VersionCode = manifest.VersionCode,
                VersionName = manifest.VersionName,
                MinSdk = manifest.MinSdk,
                TargetSdk = manifest.TargetSdk,
                LaunchActivity = manifest.LaunchActivity,
                NativeAbis = abis,
                Permissions = manifest.Permissions
            };
        }
        catch (FeatherException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            throw new FeatherException(
                "That file is not a valid APK.",
                "It could not be opened as a ZIP archive. If it came from a download, the download may be incomplete.",
                ex);
        }
        catch (IOException ex)
        {
            throw new FeatherException("That APK could not be read.", ex.Message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new FeatherException("Windows denied access to that APK.", ex.Message, ex);
        }
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxManifestBytes)
        {
            throw new FeatherException("This APK has an oversized manifest and was rejected.");
        }

        using var entryStream = entry.Open();
        using var memory = new MemoryStream(entry.Length > 0 ? (int)Math.Min(entry.Length, MaxManifestBytes) : 4096);
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (memory.Length + read > MaxManifestBytes)
            {
                throw new FeatherException("This APK has an oversized manifest and was rejected.");
            }

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }

    private static IReadOnlyList<string> ReadNativeAbis(ZipArchive archive)
    {
        var abis = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if (name.Length < 6 || !name.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)) continue;

            var segments = name.Split('/');
            if (segments.Length < 3 || string.IsNullOrWhiteSpace(segments[1])) continue;
            if (entry.Length == 0) continue;

            abis.Add(segments[1]);
        }

        return abis.ToArray();
    }
}
