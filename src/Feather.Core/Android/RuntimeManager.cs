using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Feather.Core.Apk;
using Feather.Core.Settings;

namespace Feather.Core.Android;

/// <summary>
/// Owns the Android runtime. It reuses any device that is already online, otherwise it
/// boots one headless AVD and keeps it alive while Feather is open.
/// </summary>
public sealed class RuntimeManager : IAsyncDisposable
{
    private readonly AndroidEnvironment _environment;
    private readonly AppSettings _settings;
    private readonly AdbClient? _adb;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private Process? _emulator;
    private string? _ownedSerial;
    private DeviceInfo? _device;

    public RuntimeManager(AndroidEnvironment environment, AppSettings settings)
    {
        _environment = environment;
        _settings = settings;
        if (environment.AdbPath is not null) _adb = new AdbClient(environment.AdbPath);
    }

    public DeviceInfo? Device => _device;
    public bool StartedByUs => _ownedSerial is not null;
    public string? AdbPath => _environment.AdbPath;

    public async Task<DeviceInfo> EnsureReadyAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_adb is null)
            {
                throw new FeatherException(
                    "Android platform tools (adb) were not found.",
                    SetupHint());
            }

            if (_device is not null)
            {
                if (await _adb.IsOnlineAsync(_device.Serial, cancellationToken).ConfigureAwait(false)) return _device;
                ResetState();
            }

            progress?.Report("Looking for an Android runtime…");
            var devices = await _adb.DevicesAsync(cancellationToken).ConfigureAwait(false);
            var existing = PickExternal(devices);
            if (existing is not null)
            {
                await _adb.WaitForBootAsync(existing, TimeSpan.FromSeconds(90), progress, cancellationToken)
                    .ConfigureAwait(false);
                _device = await ReadDeviceAsync(existing, cancellationToken).ConfigureAwait(false);
                Log.Info($"Using existing Android device {existing}: {_device.DisplayName}");
                return _device;
            }

            if (devices.Any(d => d.State == "unauthorized"))
            {
                throw new FeatherException(
                    "A connected Android device is not authorized.",
                    "Unlock it and accept the USB debugging prompt, then try again.");
            }

            if (devices.Any(d => d.State == "offline"))
            {
                throw new FeatherException(
                    "A connected Android device is offline.",
                    "Reconnect it, or run 'adb kill-server' and try again.");
            }

            await StartEmulatorAsync(devices, progress, cancellationToken).ConfigureAwait(false);
            return _device!;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<InstallOutcome> InstallAsync(
        ApkInfo apk,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var device = await EnsureReadyAsync(progress, cancellationToken).ConfigureAwait(false);

        var compatibility = Compatibility.Check(apk, device);
        if (!compatibility.Compatible)
        {
            throw new FeatherException(compatibility.Error!, compatibility.Hint);
        }

        progress?.Report($"Installing {apk.DisplayName}…");
        var outcome = await _adb!.InstallAsync(device.Serial, apk.FilePath, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            throw BuildInstallException(apk, outcome, device);
        }

        return outcome;
    }

    public async Task LaunchAsync(ApkInfo apk, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var device = await EnsureReadyAsync(progress, cancellationToken).ConfigureAwait(false);
        progress?.Report($"Starting {apk.DisplayName}…");
        var outcome = await _adb!.LaunchAsync(device.Serial, apk.Package, apk.LaunchActivity, cancellationToken)
            .ConfigureAwait(false);

        if (!outcome.Success)
        {
            throw new FeatherException(
                $"Android installed {apk.DisplayName} but could not start it.",
                "The APK may have no launcher activity, may crash on launch, or may need Google Play services.\n\n" +
                Tail(outcome.Output, 8));
        }
    }

    public async Task StopAppAsync(ApkInfo apk, CancellationToken cancellationToken = default)
    {
        if (_device is null) return;
        try
        {
            await _adb!.ForceStopAsync(_device.Serial, apk.Package, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("Could not force-stop " + apk.Package + ": " + ex.Message);
        }
    }

    public async Task StopRuntimeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ownedSerial is not null && _adb is not null)
            {
                try
                {
                    await _adb.EmulatorKillAsync(_ownedSerial, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn("adb emu kill failed: " + ex.Message);
                }
            }

            if (_emulator is { HasExited: false })
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                try
                {
                    await _emulator.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { _emulator.Kill(entireProcessTree: true); } catch { }
                }
            }

            Log.Info("Android runtime stopped.");
        }
        finally
        {
            _emulator?.Dispose();
            _emulator = null;
            ResetState();
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_device is not null && _ownedSerial is not null && !_settings.KeepRuntimeOnExit)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await StopRuntimeAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Runtime shutdown during dispose failed: " + ex.Message);
        }
        finally
        {
            _gate.Dispose();
        }
    }

    private async Task StartEmulatorAsync(
        IReadOnlyList<AdbDevice> devices,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (_environment.EmulatorPath is null)
        {
            throw new FeatherException(
                "No Android runtime was found.",
                SetupHint());
        }

        var avds = await _environment.ListAvdsAsync(cancellationToken).ConfigureAwait(false);
        var avd = _environment.ChooseAvd(avds, _settings.AvdName);
        if (avd is null)
        {
            throw new FeatherException(
                "No Android virtual device (AVD) exists.",
                "Create one once with Android Studio's Device Manager, or: avdmanager create avd -n Feather -k \"system-images;android-35;google_apis;x86_64\"\n\n" +
                SetupHint());
        }

        var port = ChoosePort(5554, devices);
        var serial = "emulator-" + port.ToString(CultureInfo.InvariantCulture);

        var arguments = new List<string>
        {
            "-avd", avd,
            "-no-window",
            "-no-audio",
            "-no-boot-anim",
            "-gpu", "swiftshader_indirect",
            "-netdelay", "none",
            "-netspeed", "full",
            "-no-snapshot-save",
            "-port", port.ToString(CultureInfo.InvariantCulture)
        };

        progress?.Report($"Starting Android runtime ({avd})…");
        _emulator = ProcessRunner.StartDetached(_environment.EmulatorPath, arguments, "Android emulator");

        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
            AdbDevice? online = null;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (_emulator.HasExited)
                {
                    throw new FeatherException(
                        "The Android emulator exited while starting.",
                        "emulator log tail:\n" + LogTail());
                }

                var current = await _adb!.DevicesAsync(cancellationToken).ConfigureAwait(false);
                online = current.FirstOrDefault(d =>
                    d.State == "device" &&
                    d.Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase) &&
                    !devices.Any(existing => string.Equals(existing.Serial, d.Serial, StringComparison.OrdinalIgnoreCase)));

                if (online is not null) break;
                await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
            }

            if (online is null)
            {
                throw new FeatherException(
                    "The Android emulator did not come online.",
                    "emulator log tail:\n" + LogTail());
            }

            _ownedSerial = online.Serial;
            progress?.Report("Android is booting…");
            await _adb!.WaitForBootAsync(online.Serial, TimeSpan.FromMinutes(4), progress, cancellationToken)
                .ConfigureAwait(false);

            _device = await ReadDeviceAsync(online.Serial, cancellationToken).ConfigureAwait(false);
            Log.Info($"Booted Android runtime {_device.DisplayName} on {_device.Serial}.");
        }
        catch
        {
            await KillOwnedEmulatorAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task KillOwnedEmulatorAsync()
    {
        if (_ownedSerial is not null && _adb is not null)
        {
            try { await _adb.EmulatorKillAsync(_ownedSerial, CancellationToken.None).ConfigureAwait(false); } catch { }
        }

        if (_emulator is { HasExited: false })
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _emulator.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch
            {
                try { _emulator.Kill(entireProcessTree: true); } catch { }
            }
        }

        _emulator?.Dispose();
        _emulator = null;
        ResetState();
    }

    private async Task<DeviceInfo> ReadDeviceAsync(string serial, CancellationToken cancellationToken)
    {
        var sdkText = await _adb!.GetPropAsync(serial, "ro.build.version.sdk", cancellationToken).ConfigureAwait(false);
        var release = await _adb.GetPropAsync(serial, "ro.build.version.release", cancellationToken).ConfigureAwait(false);
        var abiText = await _adb.GetPropAsync(serial, "ro.product.cpu.abilist", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(abiText))
        {
            abiText = await _adb.GetPropAsync(serial, "ro.product.cpu.abi", cancellationToken).ConfigureAwait(false);
        }

        var model = await _adb.GetPropAsync(serial, "ro.product.model", cancellationToken).ConfigureAwait(false);
        var qemu = await _adb.GetPropAsync(serial, "ro.kernel.qemu", cancellationToken).ConfigureAwait(false);

        var abis = (abiText ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new DeviceInfo(
            serial,
            int.TryParse(sdkText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sdk) ? sdk : 0,
            string.IsNullOrWhiteSpace(release) ? "unknown" : release!,
            string.IsNullOrWhiteSpace(model) ? "Android" : model!,
            abis.Length == 0 ? new[] { "unknown" } : abis,
            serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase) || qemu == "1");
    }

    private string? PickExternal(IReadOnlyList<AdbDevice> devices)
    {
        var online = devices.Where(d => d.State == "device").ToList();
        if (online.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(_settings.DeviceSerial))
        {
            var preferred = online.FirstOrDefault(d =>
                string.Equals(d.Serial, _settings.DeviceSerial, StringComparison.OrdinalIgnoreCase));
            if (preferred is not null) return preferred.Serial;
        }

        return online.FirstOrDefault(d => d.Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase))?.Serial
               ?? online.FirstOrDefault(d => d.Serial.StartsWith("127.0.0.1:", StringComparison.Ordinal))?.Serial
               ?? online[0].Serial;
    }

    private static int ChoosePort(int start, IReadOnlyList<AdbDevice> devices)
    {
        for (var offset = 0; offset <= 12; offset += 2)
        {
            var port = start + offset;
            if (devices.Any(d => d.Serial.Contains(port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)))
            {
                continue;
            }

            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return port;
            }
            catch (SocketException)
            {
                // Port is in use.
            }
        }

        return start;
    }

    private FeatherException BuildInstallException(ApkInfo apk, InstallOutcome outcome, DeviceInfo device)
    {
        var detail = Tail(outcome.Output, 8);
        var (message, hint) = outcome.FailureCode switch
        {
            "INSTALL_FAILED_NO_MATCHING_ABIS" => (
                $"Android rejected {apk.DisplayName} because its native code does not match this CPU.",
                $"APK ABIs: {Join(apk.NativeAbis)}. Runtime ABIs: {Join(device.Abis)}.\n\n{detail}"),
            "INSTALL_FAILED_OLDER_SDK" => (
                $"{apk.DisplayName} needs a newer Android version.",
                $"The runtime is Android {device.Release} (API {device.Sdk}).\n\n{detail}"),
            "INSTALL_FAILED_DEPRECATED_SDK_VERSION" => (
                $"This Android version refuses to install {apk.DisplayName} because the app targets a very old Android release.",
                "Only a newer build of the app can fix this.\n\n" + detail),
            "INSTALL_FAILED_UPDATE_INCOMPATIBLE" or "INSTALL_PARSE_FAILED_INCONSISTENT_CERTIFICATES" => (
                $"A different copy of {apk.Package} is already installed with another signature.",
                "Uninstall the existing copy (Settings → stop app) and try again.\n\n" + detail),
            "INSTALL_FAILED_INSUFFICIENT_STORAGE" => (
                "The Android runtime is out of storage.",
                "Free space in the AVD or increase its data partition.\n\n" + detail),
            "INSTALL_FAILED_VERIFICATION_FAILURE" => (
                "Android's package verifier blocked this APK.",
                "The runtime rejected the app signature or Play Protect flagged it.\n\n" + detail),
            "INSTALL_PARSE_FAILED_NO_CERTIFICATES" or "INSTALL_PARSE_FAILED_INCONSISTENT_CERTIFICATES" => (
                "This APK is not correctly signed.",
                "APKs must be signed to install.\n\n" + detail),
            "INSTALL_FAILED_INVALID_APK" => (
                "Android considers this APK corrupt or invalid.",
                detail),
            "INSTALL_FAILED_USER_RESTRICTED" => (
                "Android blocked installation.",
                "The device may be in a restricted profile.\n\n" + detail),
            null => (
                $"Android could not install {apk.DisplayName}.",
                detail),
            _ => (
                $"Android could not install {apk.DisplayName} ({outcome.FailureCode}).",
                detail)
        };

        return new FeatherException(message, hint);
    }

    private string SetupHint()
    {
        var lines = new List<string>
        {
            "Feather uses the Google Android Emulator (or any device visible to adb). It does not download Android automatically."
        };

        if (_environment.SdkPath is null)
        {
            lines.Add("No Android SDK was found. Install the SDK + emulator, then set the SDK folder in Settings.");
        }
        else
        {
            lines.Add($"SDK: {_environment.SdkPath}");
            if (_environment.EmulatorPath is null)
            {
                lines.Add("The emulator is missing from that SDK. Install it with: sdkmanager --install emulator");
            }

            if (_environment.AdbPath is null)
            {
                lines.Add("platform-tools (adb) is missing. Install it with: sdkmanager --install platform-tools");
            }
        }

        lines.Add("See README → Runtime setup for the exact commands.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string Join(IReadOnlyList<string> values) => values.Count == 0 ? "(none)" : string.Join(", ", values);

    private static string Tail(string text, int lines)
    {
        if (string.IsNullOrWhiteSpace(text)) return "(no adb output)";
        var all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(Environment.NewLine, all.TakeLast(lines));
    }

    private static string LogTail()
    {
        try
        {
            if (!File.Exists(FeatherPaths.LogFile)) return "(no log)";
            var lines = File.ReadLines(FeatherPaths.LogFile).TakeLast(15);
            return string.Join(Environment.NewLine, lines);
        }
        catch
        {
            return "(log unavailable)";
        }
    }

    private void ResetState()
    {
        _device = null;
        _ownedSerial = null;
    }
}
