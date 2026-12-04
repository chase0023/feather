using System.IO;
using System.Windows;
using Feather.Core;
using Feather.Core.Android;
using Feather.Core.Settings;
using Microsoft.Win32;

namespace Feather.App;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private AndroidEnvironment _environment;

    public SettingsWindow(AppSettings settings, AndroidEnvironment environment)
    {
        _settings = settings;
        _environment = environment;
        InitializeComponent();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        SdkBox.Text = _settings.AndroidSdkPath ?? string.Empty;
        ScrcpyBox.Text = _settings.ScrcpyPath ?? string.Empty;
        KeepRuntimeBox.IsChecked = _settings.KeepRuntimeOnExit;

        try
        {
            AssociateBox.IsChecked = FileAssociation.IsRegistered();
        }
        catch
        {
            AssociateBox.IsChecked = false;
        }

        RefreshDetection(_environment);

        // Show the detected locations instead of blank fields; the summary explains what was found.
        if (string.IsNullOrWhiteSpace(SdkBox.Text) && _environment.SdkPath is not null)
        {
            SdkBox.Text = _environment.SdkPath;
        }

        if (string.IsNullOrWhiteSpace(ScrcpyBox.Text) && _environment.FindScrcpy() is { } scrcpy)
        {
            ScrcpyBox.Text = scrcpy;
        }

        if (!_environment.HasEmulator)
        {
            AvdBox.IsEnabled = false;
            return;
        }

        try
        {
            var avds = await _environment.ListAvdsAsync();
            AvdBox.ItemsSource = avds;
            AvdBox.Text = _settings.AvdName
                          ?? (avds.Count == 1 ? avds[0] : string.Empty);
            if (avds.Count == 0) AvdBox.ToolTip = "No AVDs found. Create one in Android Studio's Device Manager.";
        }
        catch (Exception ex)
        {
            Log.Warn("Could not list AVDs: " + ex.Message);
            AvdBox.IsEnabled = false;
        }
    }

    private AppSettings Candidate() => new()
    {
        AndroidSdkPath = Normalize(SdkBox.Text),
        AvdName = Normalize(AvdBox.Text),
        ScrcpyPath = Normalize(ScrcpyBox.Text),
        DeviceSerial = _settings.DeviceSerial,
        KeepRuntimeOnExit = KeepRuntimeBox.IsChecked == true,
        MaxDisplaySize = _settings.MaxDisplaySize,
        LastApkDirectory = _settings.LastApkDirectory
    };

    private void BrowseSdk_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select the Android SDK folder",
            Multiselect = false
        };

        if (Directory.Exists(SdkBox.Text)) dialog.InitialDirectory = SdkBox.Text;

        if (dialog.ShowDialog(this) != true) return;

        SdkBox.Text = dialog.FolderName;
        ClearError();
        _environment = AndroidEnvironment.Detect(Candidate());
        RefreshDetection(_environment);

        if (_environment.HasEmulator)
        {
            _ = LoadAvdsAsync();
        }
    }

    private void BrowseScrcpy_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select scrcpy.exe",
            Filter = "scrcpy (scrcpy.exe)|scrcpy.exe|Executables (*.exe)|*.exe",
            CheckFileExists = true
        };

        var current = Normalize(ScrcpyBox.Text);
        if (current is not null && File.Exists(current)) dialog.InitialDirectory = Path.GetDirectoryName(current);

        if (dialog.ShowDialog(this) != true) return;

        ScrcpyBox.Text = dialog.FileName;
        ClearError();
        RefreshDetection(Candidate());
    }

    private async void DownloadScrcpy_Click(object sender, RoutedEventArgs e)
    {
        DownloadButton.IsEnabled = false;
        ClearError();
        DownloadStatus.Text = "Contacting the scrcpy release page…";

        var progress = new Progress<double>(value =>
            DownloadStatus.Text = $"Downloading scrcpy… {value:P0}");

        try
        {
            var exe = await ScrcpyProvisioner.DownloadAsync(progress, CancellationToken.None);
            ScrcpyBox.Text = exe;
            DownloadStatus.Text = "Downloaded and verified.";
            RefreshDetection(Candidate());
        }
        catch (FeatherException ex)
        {
            DownloadStatus.Text = "Download failed.";
            ShowError(ex.Message, ex.Hint);
        }
        catch (Exception ex)
        {
            Log.Error("scrcpy download failed", ex);
            DownloadStatus.Text = "Download failed.";
            ShowError("Could not download scrcpy.", ex.Message);
        }
        finally
        {
            DownloadButton.IsEnabled = true;
        }
    }

    private async Task LoadAvdsAsync()
    {
        AvdBox.IsEnabled = true;
        try
        {
            var avds = await _environment.ListAvdsAsync();
            var previous = AvdBox.Text;
            AvdBox.ItemsSource = avds;
            AvdBox.Text = previous;
            if (avds.Count == 0) AvdBox.ToolTip = "No AVDs found. Create one in Android Studio's Device Manager.";
        }
        catch (Exception ex)
        {
            Log.Warn("Could not list AVDs: " + ex.Message);
        }
    }

    private void RefreshDetection(AppSettings settings) =>
        RefreshDetection(AndroidEnvironment.Detect(settings));

    private void RefreshDetection(AndroidEnvironment environment)
    {
        var lines = new List<string>();

        if (environment.HasAdb && environment.HasEmulator)
        {
            lines.Add($"Android tools found at {environment.SdkPath}");
        }
        else
        {
            if (!environment.HasAdb)
            {
                lines.Add("adb was not found. Install Android SDK Platform-Tools (sdkmanager \"platform-tools\"), then set the SDK folder here.");
            }

            if (!environment.HasEmulator)
            {
                lines.Add("The Android emulator was not found. Install it with sdkmanager \"emulator\", or connect a device and enable USB debugging.");
            }
        }

        if (environment.FindScrcpy() is null)
        {
            lines.Add("scrcpy is not installed yet. Feather downloads and verifies a pinned copy automatically the first time you open an app.");
        }
        else
        {
            lines.Add("Display component: ready.");
        }

        DetectionText.Text = string.Join(Environment.NewLine, lines);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var candidate = Candidate();

        if (candidate.AndroidSdkPath is not null && !Directory.Exists(candidate.AndroidSdkPath))
        {
            ShowError("That SDK folder does not exist.", "Choose the folder that contains platform-tools and emulator.");
            return;
        }

        if (candidate.ScrcpyPath is not null && !File.Exists(candidate.ScrcpyPath))
        {
            ShowError("That scrcpy path does not exist.", "Choose scrcpy.exe, or leave it blank and use Download.");
            return;
        }

        try
        {
            if (AssociateBox.IsChecked == true) FileAssociation.Register();
            else FileAssociation.Unregister();
        }
        catch (Exception ex)
        {
            ShowError("Could not update the .apk association.", ex.Message);
            return;
        }

        _settings.AndroidSdkPath = candidate.AndroidSdkPath;
        _settings.AvdName = candidate.AvdName;
        _settings.ScrcpyPath = candidate.ScrcpyPath;
        _settings.KeepRuntimeOnExit = candidate.KeepRuntimeOnExit;

        try
        {
            SettingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            ShowError("Could not save settings.", ex.Message);
            return;
        }

        DialogResult = true;
    }

    private void ShowError(string message, string? hint = null)
    {
        ErrorText.Text = hint is null ? message : message + Environment.NewLine + hint;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorText.Text = string.Empty;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private static string? Normalize(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? null : trimmed;
    }
}
