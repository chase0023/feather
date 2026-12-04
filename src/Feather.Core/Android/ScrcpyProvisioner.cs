using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Feather.Core.Android;

/// <summary>
/// Fetches the pinned scrcpy release into LOCALAPPDATA on first use. scrcpy is Apache-2.0
/// and is redistributed unmodified, so Feather does not bundle or alter it.
/// </summary>
public static class ScrcpyProvisioner
{
    public const string Version = "3.3.3";
    public const string DownloadUrl =
        "https://github.com/Genymobile/scrcpy/releases/download/v3.3.3/scrcpy-win64-v3.3.3.zip";
    public const string Sha256 = "4B458D33D0436688C69875CD267CAE6FA8BE08AA3C17772EDF3A940A3DC4B17E";

    public static async Task<string> DownloadAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        FeatherPaths.EnsureCreated();
        var temporary = Path.Combine(Path.GetTempPath(), "feather-scrcpy-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(temporary);
            var zipPath = Path.Combine(temporary, "scrcpy.zip");

            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("FeatherAPK/0.1");
                using var response = await http
                    .GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var total = response.Content.Headers.ContentLength ?? -1;
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var target = File.Create(zipPath);

                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    if (total > 0) progress?.Report(Math.Clamp((double)received / total, 0, 1));
                }
            }

            var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(zipPath, cancellationToken)
                .ConfigureAwait(false)));

            if (!hash.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new FeatherException(
                    "The display component download failed its integrity check.",
                    $"Expected SHA-256 {Sha256}, got {hash}. Nothing was installed.");
            }

            var extractDir = Path.Combine(temporary, "extract");
            ZipFile.ExtractToDirectory(zipPath, extractDir);

            var extractedExe = Directory
                .EnumerateFiles(extractDir, "scrcpy.exe", SearchOption.AllDirectories)
                .FirstOrDefault()
                ?? throw new FeatherException("The display component archive did not contain scrcpy.exe.");

            var sourceDir = Path.GetDirectoryName(extractedExe)!;
            var targetDir = Path.Combine(FeatherPaths.RuntimeDir, "scrcpy");

            Directory.CreateDirectory(FeatherPaths.RuntimeDir);
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
            CopyDirectory(sourceDir, targetDir);

            var exe = Path.Combine(targetDir, "scrcpy.exe");
            if (!File.Exists(exe))
            {
                exe = Directory.EnumerateFiles(targetDir, "scrcpy.exe", SearchOption.AllDirectories).First();
            }

            Log.Info($"scrcpy {Version} installed at {exe}.");
            return exe;
        }
        catch (HttpRequestException ex)
        {
            throw new FeatherException(
                "Could not download the display component (scrcpy).",
                "Check your internet connection, or install scrcpy yourself and point Feather at scrcpy.exe in Settings.\n" +
                DownloadUrl,
                ex);
        }
        finally
        {
            try { if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true); } catch { }
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}
