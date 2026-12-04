using System.IO;
using System.Windows;
using System.Windows.Threading;
using Feather.Core;
using Feather.Core.Settings;

namespace Feather.App;

public partial class App : Application
{
    private SingleInstance? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        FeatherPaths.EnsureCreated();
        var startupApk = ParseApkArgument(e.Args);

        _singleInstance = new SingleInstance();
        if (!_singleInstance.IsFirstInstance)
        {
            if (startupApk is not null) _singleInstance.TrySend(startupApk, TimeSpan.FromSeconds(2));
            Shutdown();
            return;
        }

        var settings = SettingsStore.Load();
        var window = new MainWindow(settings);
        MainWindow = window;

        _singleInstance.ApkPathReceived += path =>
            Dispatcher.BeginInvoke(new Action(() => window.OpenFromExternalLaunch(path)),
                DispatcherPriority.Normal);

        window.Show();
        if (startupApk is not null) window.OpenFromExternalLaunch(startupApk);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private static string? ParseApkArgument(string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (string.Equals(argument, "--open", StringComparison.OrdinalIgnoreCase))
            {
                return FindPath(args, index + 1);
            }

            if (argument.StartsWith("--open=", StringComparison.OrdinalIgnoreCase))
            {
                return FindPath(args, 0, argument["--open=".Length..].Trim('"'));
            }

            if (!argument.StartsWith('-'))
            {
                return FindPath(args, index);
            }
        }

        return null;
    }

    /// <summary>
    /// Rebuilds a path that a caller passed without quotes, where Windows split it at spaces.
    /// </summary>
    private static string? FindPath(string[] args, int start, string? prefix = null)
    {
        if (start >= args.Length) return prefix;

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(prefix)) parts.Add(prefix);

        for (var index = start; index < args.Length; index++)
        {
            parts.Add(args[index].Trim('"'));
            var candidate = string.Join(" ", parts);
            if (File.Exists(candidate)) return candidate;
        }

        return string.Join(" ", parts);
    }
}
