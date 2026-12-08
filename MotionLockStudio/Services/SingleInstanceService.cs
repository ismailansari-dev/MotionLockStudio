using System.IO;
using System.IO.Pipes;

namespace MotionLockStudio.Services;

/// <summary>
/// Enforces single-instance behavior for normal application mode using a per-user named Mutex
/// and NamedPipe activation channel. Screensaver modes (/s, /p) bypass this guard.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\MotionLockStudio_SingleInstance_Mutex";
    private const string PipeName = "MotionLockStudio_Activate_Pipe";

    private Mutex? _mutex;
    private CancellationTokenSource? _cts;
    private bool _ownsMutex;

    public bool TryAcquirePrimary(Action onActivateRequested, Action? onStopAndExitRequested = null)
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;

        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            return false;
        }

        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ListenForActivationAsync(onActivateRequested, onStopAndExitRequested, _cts.Token));
        return true;
    }

    public static bool SignalExistingInstance(string command = "ACTIVATE")
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeout: 1500);
            using var writer = new StreamWriter(client);
            writer.WriteLine(command);
            writer.Flush();
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SingleInstance", $"Could not signal existing instance ({command}): {ex.Message}");
            return false;
        }
    }

    private static async Task ListenForActivationAsync(
        Action onActivateRequested,
        Action? onStopAndExitRequested,
        CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(token);
                using var reader = new StreamReader(server);
                var cmd = await reader.ReadLineAsync(token);
                if (string.Equals(cmd, "ACTIVATE", StringComparison.Ordinal))
                {
                    onActivateRequested();
                }
                else if (string.Equals(cmd, "STOP_AND_EXIT", StringComparison.Ordinal))
                {
                    onStopAndExitRequested?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("SingleInstance", $"Activation pipe listener error: {ex.Message}");
                await Task.Delay(250, token);
            }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;

        if (_ownsMutex && _mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex?.Dispose();
        _mutex = null;
    }
}
