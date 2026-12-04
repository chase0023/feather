using System.IO;
using System.IO.Pipes;

namespace Feather.App;

/// <summary>One Feather window per user session; a second launch forwards its APK path.</summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\FeatherAPK.SingleInstance";
    private const string PipeName = "FeatherAPK.Ipc";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _ownsMutex;

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsFirstInstance = createdNew;
        _ownsMutex = createdNew;

        if (createdNew) _ = ListenAsync(_cancellation.Token);
    }

    public bool IsFirstInstance { get; }

    public event Action<string>? ApkPathReceived;

    public bool TrySend(string path, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect((int)timeout.TotalMilliseconds);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                using var reader = new StreamReader(server);
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line)) ApkPathReceived?.Invoke(line);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(250, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        if (_ownsMutex)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _ownsMutex = false;
        }

        _mutex.Dispose();
        _cancellation.Dispose();
    }
}
