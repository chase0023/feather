using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Feather.Core.Android;

/// <summary>
/// Runs scrcpy (Apache-2.0) against the selected device. scrcpy provides the display,
/// input forwarding and low-latency H.264 decoding; Feather only hosts its window.
/// </summary>
public sealed class ScrcpySession : IDisposable
{
    private readonly Process _process;
    private readonly StringBuilder _diagnostics = new();
    private readonly object _gate = new();
    private bool _disposed;

    private ScrcpySession(Process process, string title)
    {
        _process = process;
        Title = title;
    }

    public string Title { get; }
    public IntPtr WindowHandle { get; private set; }
    public bool HasExited => _process.HasExited;
    public string Diagnostics { get { lock (_gate) return _diagnostics.ToString(); } }

    public event EventHandler? Exited;

    public static async Task<ScrcpySession> StartAsync(
        string scrcpyPath,
        string serial,
        int maxDisplaySize,
        CancellationToken cancellationToken)
    {
        var title = "FeatherAPK " + Guid.NewGuid().ToString("N")[..10];

        var arguments = new List<string>
        {
            "--serial", serial,
            "--no-audio",
            "--no-clipboard-autosync",
            "--stay-awake",
            "--window-title", title
        };

        if (maxDisplaySize >= 320 && maxDisplaySize <= 4096)
        {
            arguments.Add("--max-size");
            arguments.Add(maxDisplaySize.ToString());
        }

        var startInfo = new ProcessStartInfo(scrcpyPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(scrcpyPath) ?? AppContext.BaseDirectory
        };

        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var session = new ScrcpySession(process, title);

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            process.Dispose();
            throw new FeatherException("Could not start the display component (scrcpy).", ex.Message, ex);
        }

        Log.Info($"scrcpy started (pid {process.Id}) for {serial}.");
        process.OutputDataReceived += (_, e) => session.Append(e.Data);
        process.ErrorDataReceived += (_, e) => session.Append(e.Data);
        process.Exited += (_, _) => session.OnProcessExited();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        cancellationToken.ThrowIfCancellationRequested();
        await Task.CompletedTask;
        return session;
    }

    /// <summary>Waits until scrcpy finished initializing its renderer.</summary>
    public async Task WaitForRendererAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !_process.HasExited)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_diagnostics.ToString().Contains("Renderer:", StringComparison.OrdinalIgnoreCase)) return;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IntPtr> WaitForWindowAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_process.HasExited)
            {
                throw new FeatherException(
                    "The display component exited before its window appeared.",
                    Diagnostics.Length > 0 ? Tail(Diagnostics, 12) : "scrcpy produced no diagnostics.");
            }

            var handle = FindWindow(null, Title);
            if (handle != IntPtr.Zero)
            {
                WindowHandle = handle;
                return handle;
            }

            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        throw new FeatherException(
            "The Android display window did not appear.",
            "scrcpy started but never created its window. Diagnostics:\n" +
            (Diagnostics.Length > 0 ? Tail(Diagnostics, 12) : "(none)"));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch
        {
            // The process already exited.
        }
        finally
        {
            _process.Dispose();
        }
    }

    private void OnProcessExited()
    {
        if (_disposed) return;

        try
        {
            var code = _process.ExitCode;
            Log.Info($"scrcpy exited with code {code}.");
        }
        catch
        {
            Log.Info("scrcpy exited.");
        }

        try { Exited?.Invoke(this, EventArgs.Empty); } catch { }
    }

    private void Append(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_gate)
        {
            if (_diagnostics.Length > 16_000) _diagnostics.Remove(0, _diagnostics.Length - 8_000);
            _diagnostics.AppendLine(line.Trim());
        }

        Log.Info("[scrcpy] " + line.Trim());
    }

    private static string Tail(string value, int lines)
    {
        var all = value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(Environment.NewLine, all.TakeLast(lines));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);
}
