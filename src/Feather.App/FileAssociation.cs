using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Feather.Core;

namespace Feather.App;

/// <summary>
/// HKCU-only .apk association. No elevation is required and nothing outside the current
/// user's profile changes.
/// </summary>
internal static class FileAssociation
{
    private const string ProgId = "FeatherAPK.apk";
    private const uint ShcneAssocChanged = 0x08000000;

    public static bool IsRegistered()
    {
        try
        {
            using var extension = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\.apk");
            if (!string.Equals(extension?.GetValue(null) as string, ProgId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            using var command = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                $@"Software\Classes\{ProgId}\shell\open\command");

            var value = command?.GetValue(null) as string;
            return value is not null &&
                   value.Contains("Feather", StringComparison.OrdinalIgnoreCase) &&
                   value.Contains("--open", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void Register()
    {
        var exe = Environment.ProcessPath
                  ?? throw new FeatherException("Feather could not determine its own location.");
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            throw new FeatherException(
                "File association needs the published Feather.exe.",
                "Run the packaged app (Feather.exe), then enable the association in Settings.");
        }

        using (var extension = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\.apk"))
        {
            extension.SetValue(null, ProgId);
        }

        using (var progId = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progId.SetValue(null, "Android application package");
            progId.SetValue("FriendlyTypeName", "Android app");
        }

        using (var icon = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}\DefaultIcon"))
        {
            icon.SetValue(null, $"\"{exe}\",0");
        }

        using (var command = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                   $@"Software\Classes\{ProgId}\shell\open\command"))
        {
            command.SetValue(null, $"\"{exe}\" --open \"%1\"");
        }

        Log.Info(".apk association registered for " + exe);
        NotifyShell();
    }

    public static void Unregister()
    {
        try
        {
            using (var extension = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\.apk", writable: true))
            {
                if (string.Equals(extension?.GetValue(null) as string, ProgId, StringComparison.OrdinalIgnoreCase))
                {
                    extension!.DeleteValue(string.Empty, throwOnMissingValue: false);
                }
            }

            try
            {
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(
                    $@"Software\Classes\{ProgId}", throwOnMissingSubKey: false);
            }
            catch
            {
                // Another instance may still be holding the key open.
            }

            Log.Info(".apk association removed.");
            NotifyShell();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not remove .apk association: " + ex.Message);
        }
    }

    private static void NotifyShell() => SHChangeNotify(ShcneAssocChanged, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
