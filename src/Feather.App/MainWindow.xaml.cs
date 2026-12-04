using System.ComponentModel;
using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Feather.Core;
using Feather.Core.Android;
using Feather.Core.Apk;
using Feather.Core.Settings;
using Microsoft.Win32;

namespace Feather.App;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private AndroidEnvironment _environment;
    private RuntimeManager? _runtime;
    private ScrcpySession? _scrcpy;
    private ApkInfo? _currentApk;
    private CancellationTokenSource? _operation;
    private string? _pendingPath;
    private bool _busy;
    private bool _closing;
    private bool _suppressDisplayExit = true;

    public MainWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        _environment = AndroidEnvironment.Detect(settings);
        VersionText.Text = "v" + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0");
        UpdateRuntimeStatus();
    }

    public void OpenFromExternalLaunch(string path)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OpenFromExternalLaunch(path)));
            return;
        }

        if (!string.IsNullOrWhiteSpace(path)) _ = OpenApkAsync(path);
    }

    private async Task OpenApkAsync(string path)
    {
        if (_closing) return;

        if (_busy)
        {
            _pendingPath = path;
            StatusText.Text = $"Queued {Path.GetFileName(path)}.";
            return;
        }

        if (!File.Exists(path))
        {
            ShowError($"Feather could not find {path}.", "The file may have been moved or deleted.");
            return;
        }

        _busy = true;
        _operation?.Dispose();
        _operation = new CancellationTokenSource();
        var token = _operation.Token;

        CloseDisplay();

        try
        {
            ShowBusy($"Reading {Path.GetFileName(path)}…");
            var apk = await Task.Run(() => ApkInspector.Inspect(path), token);

            _settings.LastApkDirectory = Path.GetDirectoryName(path);
            SettingsStore.Save(_settings);

            _runtime ??= new RuntimeManager(_environment, _settings);
            IProgress<string> progress = new Progress<string>(message =>
            {
                BusyText.Text = message;
                StatusText.Text = message;
            });

            var device = await _runtime.EnsureReadyAsync(progress, token);
            if (!device.IsEmulator && !_runtime.StartedByUs)
            {
                var choice = MessageBox.Show(
                    this,
                    $"Feather will install:\n\n{apk.FileName}\n\non the connected Android device:\n\n{device.DisplayName} ({device.Serial})\n\nOnly continue if you trust this APK.",
                    "Install on connected device?",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);

                if (choice != MessageBoxResult.Yes)
                {
                    ShowDrop();
                    StatusText.Text = "Cancelled. Nothing was installed.";
                    UpdateRuntimeStatus();
                    return;
                }
            }

            if (_currentApk is { } previous &&
                !string.Equals(previous.Package, apk.Package, StringComparison.Ordinal))
            {
                progress.Report($"Stopping {previous.DisplayName}…");
                await _runtime.StopAppAsync(previous, token);
            }

            await _runtime.InstallAsync(apk, progress, token);
            await _runtime.LaunchAsync(apk, progress, token);
            _currentApk = apk;
            await ShowDisplayAsync(apk, progress, token);

            ShowRunning(apk);
            StatusText.Text = $"Running {apk.DisplayName}";
            UpdateRuntimeStatus();
        }
        catch (OperationCanceledException)
        {
            CloseDisplay();
            ShowDrop();
            StatusText.Text = "Cancelled.";
            UpdateRuntimeStatus();
        }
        catch (FeatherException ex)
        {
            Log.Warn("Run failed: " + ex.Message + (ex.Hint is null ? string.Empty : " | " + ex.Hint));
            CloseDisplay();
            ShowError(ex.Message, ex.Hint);
        }
        catch (Exception ex)
        {
            Log.Error("Unexpected run failure", ex);
            CloseDisplay();
            ShowError("Feather hit an unexpected problem while running this APK.", ex.Message);
        }
        finally
        {
            _busy = false;
            if (_pendingPath is { } pending)
            {
                _pendingPath = null;
                await OpenApkAsync(pending);
            }
        }
    }

    private async Task ShowDisplayAsync(ApkInfo apk, IProgress<string> progress, CancellationToken token)
    {
        var scrcpyPath = _environment.FindScrcpy();
        if (scrcpyPath is null)
        {
            progress.Report("Downloading display component…");
            var percent = new Progress<double>(value =>
            {
                if (_busy) BusyText.Text = $"Downloading display component… {value:P0}";
            });

            scrcpyPath = await ScrcpyProvisioner.DownloadAsync(percent, token);
            _environment = AndroidEnvironment.Detect(_settings);
        }

        var serial = _runtime?.Device?.Serial;
        if (serial is null) throw new FeatherException("The Android runtime is not ready.");

        progress.Report("Starting the app display…");
        var session = await ScrcpySession.StartAsync(scrcpyPath, serial, _settings.MaxDisplaySize, token);
        _scrcpy = session;
        _suppressDisplayExit = false;
        session.Exited += OnDisplayExited;

        try
        {
            var handle = await session.WaitForWindowAsync(TimeSpan.FromSeconds(30), token);
            await session.WaitForRendererAsync(TimeSpan.FromSeconds(12), token);

            // Build and size the host before reparenting; scrcpy crashes when attached at 1x1.
            RunningTitle.Text = apk.DisplayName;
            RunningSubtitle.Text = $"{apk.Package} · {apk.SizeText} · Android {apk.MinSdk}+";
            SetView(RunningView);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);

            for (var attempt = 0; attempt < 30 && DeviceHost.ActualWidth < 2; attempt++)
            {
                await Task.Delay(50, token);
            }

            DeviceHost.Attach(handle);
            DisplayOverlay.Visibility = Visibility.Collapsed;
        }
        catch
        {
            CloseDisplay();
            throw;
        }
    }

    private void ShowRunning(ApkInfo apk)
    {
        RunningTitle.Text = apk.DisplayName;
        RunningSubtitle.Text = $"{apk.Package} · {apk.SizeText} · Android {apk.MinSdk}+";
        SetView(RunningView);
    }

    private void ShowBusy(string message)
    {
        BusyText.Text = message;
        StatusText.Text = message;
        SetView(BusyView);
    }

    private void ShowDrop()
    {
        SetView(DropView);
    }

    private void ShowError(string message, string? hint)
    {
        ErrorText.Text = message;
        if (string.IsNullOrWhiteSpace(hint))
        {
            ErrorHint.Text = string.Empty;
            ErrorHint.Visibility = Visibility.Collapsed;
        }
        else
        {
            ErrorHint.Text = hint;
            ErrorHint.Visibility = Visibility.Visible;
        }

        SetView(ErrorView);
        StatusText.Text = "Couldn't run this APK";
        UpdateRuntimeStatus();
    }

    private void SetView(UIElement view)
    {
        DropView.Visibility = ReferenceEquals(view, DropView) ? Visibility.Visible : Visibility.Collapsed;
        BusyView.Visibility = ReferenceEquals(view, BusyView) ? Visibility.Visible : Visibility.Collapsed;
        RunningView.Visibility = ReferenceEquals(view, RunningView) ? Visibility.Visible : Visibility.Collapsed;
        ErrorView.Visibility = ReferenceEquals(view, ErrorView) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CloseDisplay()
    {
        _suppressDisplayExit = true;

        if (_scrcpy is not null)
        {
            _scrcpy.Exited -= OnDisplayExited;
            try { _scrcpy.Dispose(); } catch { }
            _scrcpy = null;
        }

        DeviceHost.Clear();
        DisplayOverlay.Visibility = Visibility.Visible;
        DisplayOverlayText.Text = "Starting display…";
    }

    private void OnDisplayExited(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closing || _suppressDisplayExit) return;
            DeviceHost.Clear();
            if (RunningView.Visibility == Visibility.Visible)
            {
                // Stay on the running view so Stop app stays reachable; the app outlived its display.
                DisplayOverlayText.Text = "Display closed. The app is still running.";
                DisplayOverlay.Visibility = Visibility.Visible;
                StatusText.Text = "Display closed. The app is still running.";
                UpdateRuntimeStatus();
            }
        }));
    }

    private void UpdateRuntimeStatus()
    {
        var device = _runtime?.Device;
        if (device is null)
        {
            RuntimeText.Text = "Android: not running";
            StopRuntimeButton.Visibility = Visibility.Collapsed;
            StatusDot.Fill = (Brush)FindResource("MutedBrush");
        }
        else
        {
            RuntimeText.Text = $"Android: {device.DisplayName} ({device.Serial})";
            StopRuntimeButton.Visibility = _runtime!.StartedByUs ? Visibility.Visible : Visibility.Collapsed;
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x6B));
        }
    }

    private void OpenApk_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open an Android app",
            Filter = "Android app (*.apk)|*.apk|All files (*.*)|*.*",
            CheckFileExists = true
        };

        if (!string.IsNullOrWhiteSpace(_settings.LastApkDirectory) &&
            Directory.Exists(_settings.LastApkDirectory))
        {
            dialog.InitialDirectory = _settings.LastApkDirectory;
        }

        if (dialog.ShowDialog(this) == true) _ = OpenApkAsync(dialog.FileName);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _operation?.Cancel();
        BusyText.Text = "Cancelling…";
        StatusText.Text = "Cancelling…";
    }

    private async void StopApp_Click(object sender, RoutedEventArgs e)
    {
        var apk = _currentApk;
        var runtime = _runtime;
        if (apk is null || runtime is null) return;

        try
        {
            await runtime.StopAppAsync(apk);
            Log.Info($"Stopped {apk.Package}.");
        }
        catch (Exception ex)
        {
            Log.Warn("Stop app failed: " + ex.Message);
        }

        _currentApk = null;
        CloseDisplay();
        ShowDrop();
        StatusText.Text = $"{apk.DisplayName} stopped.";
        UpdateRuntimeStatus();
    }

    private async void StopRuntime_Click(object sender, RoutedEventArgs e)
    {
        var runtime = _runtime;
        if (runtime is null) return;

        StopRuntimeButton.IsEnabled = false;
        try
        {
            CloseDisplay();
            if (_currentApk is not null)
            {
                try { await runtime.StopAppAsync(_currentApk); } catch { }
                _currentApk = null;
            }

            await runtime.StopRuntimeAsync();
            await runtime.DisposeAsync();
            _runtime = null;
            ShowDrop();
            StatusText.Text = "Android runtime stopped.";
            UpdateRuntimeStatus();
        }
        catch (Exception ex)
        {
            Log.Error("Stopping the Android runtime failed", ex);
            ShowError("Could not stop the Android runtime.", ex.Message);
        }
        finally
        {
            StopRuntimeButton.IsEnabled = true;
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_settings, _environment) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var wasRunning = _runtime?.Device is not null;
        _environment = AndroidEnvironment.Detect(_settings);

        if (!wasRunning && _runtime is not null)
        {
            _runtime.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            _runtime = null;
        }

        UpdateRuntimeStatus();
        StatusText.Text = "Settings saved.";
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(FeatherPaths.LogsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{FeatherPaths.LogsDir}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open the log folder: " + ex.Message);
        }
    }

    private void CopyDetails_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var details = ErrorText.Text + Environment.NewLine + ErrorHint.Text +
                          Environment.NewLine + "Log: " + FeatherPaths.LogFile;
            Clipboard.SetText(details);
            StatusText.Text = "Details copied.";
        }
        catch (Exception ex)
        {
            Log.Warn("Clipboard unavailable: " + ex.Message);
        }
    }

    private void Window_DragEnter(object sender, DragEventArgs e) => UpdateDrag(e);

    private void Window_DragOver(object sender, DragEventArgs e) => UpdateDrag(e);

    private void UpdateDrag(DragEventArgs e)
    {
        var valid = GetDroppedApk(e) is not null;
        e.Effects = valid ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        DropZoneBorder.Stroke = valid
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("LineBrush");
        DropZoneBorder.Fill = valid
            ? (Brush)FindResource("AccentSoftBrush")
            : (Brush)FindResource("CardBrush");
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        ResetDropZone();
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ResetDropZone();

        var path = GetDroppedApk(e);
        if (path is null)
        {
            ShowError("Feather runs Android apps only.", "Drop a .apk file, or use Open APK… to pick one.");
            return;
        }

        _ = OpenApkAsync(path);
    }

    private void ResetDropZone()
    {
        DropZoneBorder.Stroke = (Brush)FindResource("LineBrush");
        DropZoneBorder.Fill = (Brush)FindResource("CardBrush");
    }

    private static string? GetDroppedApk(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return null;

        return files.FirstOrDefault(file =>
            file.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && File.Exists(file));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        _operation?.Cancel();
        CloseDisplay();

        var runtime = _runtime;
        _runtime = null;

        if (runtime is not null)
        {
            if (_currentApk is { } apk)
            {
                try { runtime.StopAppAsync(apk, CancellationToken.None).Wait(TimeSpan.FromSeconds(3)); }
                catch (Exception ex) { Log.Warn("Stopping the app on exit failed: " + ex.Message); }
            }

            try { runtime.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(12)); }
            catch (Exception ex) { Log.Warn("Runtime cleanup on exit failed: " + ex.Message); }
        }

        base.OnClosing(e);
    }
}
