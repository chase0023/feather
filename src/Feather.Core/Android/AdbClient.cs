using System.Globalization;
using System.Text.RegularExpressions;

namespace Feather.Core.Android;

public sealed record AdbDevice(string Serial, string State, string Details);

public sealed record InstallOutcome(bool Success, string Output, string? FailureCode);

public sealed record LaunchOutcome(bool Success, string Output);

/// <summary>Thin wrapper over the platform-tools adb executable. Every value is passed as an argument, never concatenated.</summary>
public sealed class AdbClient
{
    private static readonly Regex SafeComponent = new(@"^[A-Za-z0-9_.$]+$", RegexOptions.Compiled);
    private static readonly Regex FailureCodePattern = new(@"\b(INSTALL_[A-Z0-9_]+)\b", RegexOptions.Compiled);

    private readonly string _adbPath;

    public AdbClient(string adbPath)
    {
        _adbPath = adbPath;
    }

    public string AdbPath => _adbPath;

    public async Task<IReadOnlyList<AdbDevice>> DevicesAsync(CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner.RunAsync(
            _adbPath,
            new[] { "devices", "-l" },
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        if (!result.Success)
        {
            throw new FeatherException("adb could not list Android devices.", Trim(result.CombinedOutput));
        }

        var devices = new List<AdbDevice>();
        foreach (var raw in result.StandardOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;

            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            devices.Add(new AdbDevice(parts[0], parts[1], parts.Length > 2 ? string.Join(' ', parts.Skip(2)) : string.Empty));
        }

        return devices;
    }

    public async Task<bool> IsOnlineAsync(string serial, CancellationToken cancellationToken = default)
    {
        var devices = await DevicesAsync(cancellationToken).ConfigureAwait(false);
        return devices.Any(d => string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase) && d.State == "device");
    }

    public async Task<string> ShellAsync(string serial, string command, CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner.RunAsync(
            _adbPath,
            new[] { "-s", serial, "shell", command },
            TimeSpan.FromSeconds(45),
            cancellationToken).ConfigureAwait(false);

        if (!result.Success)
        {
            throw new FeatherException($"The Android runtime rejected a command: {command}", Trim(result.CombinedOutput));
        }

        return result.StandardOutput.Trim();
    }

    public async Task<string?> GetPropAsync(string serial, string property, CancellationToken cancellationToken = default)
    {
        var value = await ShellAsync(serial, "getprop " + property, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public async Task WaitForBootAsync(
        string serial,
        TimeSpan timeout,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        var started = DateTime.UtcNow;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (await IsOnlineAsync(serial, cancellationToken).ConfigureAwait(false))
                {
                    var booted = await GetPropAsync(serial, "sys.boot_completed", cancellationToken).ConfigureAwait(false);
                    if (booted == "1") return;
                }
            }
            catch (FeatherException)
            {
                // The device is still coming up; keep polling.
            }

            if (progress is not null && (DateTime.UtcNow - started).TotalSeconds % 20 < 2.5)
            {
                progress.Report($"Waiting for Android to finish booting… ({(int)(DateTime.UtcNow - started).TotalSeconds}s)");
            }

            await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
        }

        throw new FeatherException(
            "Android did not finish booting in time.",
            "The emulator can be slow on first boot. Try again, or start the AVD once from Android Studio / emulator.exe to warm its snapshot.");
    }

    public async Task<InstallOutcome> InstallAsync(string serial, string apkPath, CancellationToken cancellationToken = default)
    {
        var first = await RunInstallAsync(serial, apkPath, testOnly: false, cancellationToken).ConfigureAwait(false);
        var code = FailureCode(first.Output);

        if (!first.Success && string.Equals(code, "INSTALL_FAILED_TEST_ONLY", StringComparison.Ordinal))
        {
            first = await RunInstallAsync(serial, apkPath, testOnly: true, cancellationToken).ConfigureAwait(false);
            code = FailureCode(first.Output);
        }

        return new InstallOutcome(first.Success, first.Output, code);
    }

    private async Task<(bool Success, string Output)> RunInstallAsync(
        string serial,
        string apkPath,
        bool testOnly,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "-s", serial, "install", "-r" };
        if (testOnly) arguments.Add("-t");
        arguments.Add(apkPath);

        var result = await ProcessRunner.RunAsync(
            _adbPath,
            arguments,
            TimeSpan.FromMinutes(4),
            cancellationToken).ConfigureAwait(false);

        var output = result.CombinedOutput.Trim();
        var success = result.ExitCode == 0 &&
                      output.Contains("Success", StringComparison.Ordinal) &&
                      !output.Contains("Failure", StringComparison.OrdinalIgnoreCase);

        return (success, output);
    }

    public async Task<LaunchOutcome> LaunchAsync(
        string serial,
        string package,
        string? activity,
        CancellationToken cancellationToken = default)
    {
        if (!SafeComponent.IsMatch(package))
        {
            throw new FeatherException("The APK's package name is not a valid Android component.");
        }

        string explicitOutput = string.Empty;
        if (!string.IsNullOrWhiteSpace(activity))
        {
            var component = package + "/" + activity;
            if (!SafeComponent.IsMatch(activity))
            {
                throw new FeatherException("The APK's launch activity is not a valid Android component.");
            }

            var result = await ProcessRunner.RunAsync(
                _adbPath,
                new[] { "-s", serial, "shell", "am", "start", "-W", "-n", component },
                TimeSpan.FromSeconds(60),
                cancellationToken).ConfigureAwait(false);

            explicitOutput = result.CombinedOutput.Trim();
            if (result.ExitCode == 0 &&
                !explicitOutput.Contains("Error", StringComparison.OrdinalIgnoreCase) &&
                !explicitOutput.Contains("Exception", StringComparison.OrdinalIgnoreCase))
            {
                return new LaunchOutcome(true, explicitOutput);
            }
        }

        var monkey = await ProcessRunner.RunAsync(
            _adbPath,
            new[]
            {
                "-s", serial, "shell", "monkey",
                "-p", package,
                "-c", "android.intent.category.LAUNCHER",
                "1"
            },
            TimeSpan.FromSeconds(60),
            cancellationToken).ConfigureAwait(false);

        var monkeyOutput = monkey.CombinedOutput.Trim();
        var launched = monkey.ExitCode == 0 &&
                       (monkeyOutput.Contains("Events injected", StringComparison.OrdinalIgnoreCase) ||
                        monkeyOutput.Contains(":Monkey: seed=", StringComparison.Ordinal)) &&
                       !monkeyOutput.Contains("No activities found", StringComparison.OrdinalIgnoreCase);

        var combined = string.IsNullOrWhiteSpace(explicitOutput)
            ? monkeyOutput
            : explicitOutput + Environment.NewLine + monkeyOutput;

        return new LaunchOutcome(launched, combined);
    }

    public async Task ForceStopAsync(string serial, string package, CancellationToken cancellationToken = default)
    {
        if (!SafeComponent.IsMatch(package)) return;
        await ProcessRunner.RunAsync(
            _adbPath,
            new[] { "-s", serial, "shell", "am", "force-stop", package },
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task EmulatorKillAsync(string serial, CancellationToken cancellationToken = default)
    {
        await ProcessRunner.RunAsync(
            _adbPath,
            new[] { "-s", serial, "emu", "kill" },
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);
    }

    private static string? FailureCode(string output)
    {
        var match = FailureCodePattern.Match(output);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string Trim(string value) =>
        value.Length <= 2000 ? value.Trim() : value[..2000].Trim() + "…";
}
