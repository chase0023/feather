using System.Text.Json;

namespace Feather.Core.Settings;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FeatherPaths.SettingsFile))
            {
                var json = File.ReadAllText(FeatherPaths.SettingsFile);
                return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read settings; using defaults. " + ex.Message);
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(FeatherPaths.AppData);
            var temporary = FeatherPaths.SettingsFile + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Options));
            File.Move(temporary, FeatherPaths.SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            throw new FeatherException("Could not save settings.", FeatherPaths.AppData, ex);
        }
    }
}
