using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace BRPLAYER.Helpers;

/// <summary>
/// Ensures clicking the BRPLAYER icon always opens or focuses the app immediately:
/// - If a healthy instance is already running, activates it and passes CLI paths over NamedPipe.
/// - If an old ghost/hung instance is stuck in memory, clears it automatically so startup never stalls.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = "Local\\BRPLAYER_SingleInstance_v1";
    private const string PipeName = "BRPLAYER_ActivatePipe_v1";

    private Mutex? _mutex;
    private CancellationTokenSource? _pipeCts;
    private bool _ownsMutex;

    public bool TryAcquireOrActivateExisting(string[] args)
    {
        _mutex = new Mutex(initiallyOwned: true, name: MutexName, out bool createdNew);
        if (createdNew)
        {
            _ownsMutex = true;
            return true;
        }

        // Another instance owns the mutex -> try activating it cleanly via NamedPipe
        if (TrySignalRunningInstance(args, timeoutMs: 700))
        {
            Dispose();
            return false;
        }

        // Pipe did not respond -> check if an old hung/zombie BRPLAYER process is stuck without a healthy window
        CrashLogger.LogWarning("SingleInstance", "Existing instance did not answer activation pipe; checking for stuck process.");
        ClearStuckZombieInstances();

        try
        {
            _ownsMutex = _mutex.WaitOne(TimeSpan.FromMilliseconds(800));
            return true;
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
            return true;
        }
    }

    public void StartActivationListener(Action<string[]> onActivated)
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;

        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string payload = await reader.ReadToEndAsync(ct);

                    string[] paths = payload
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(s => s != "__ACTIVATE__")
                        .ToArray();

                    onActivated(paths);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(250, ct); } catch { break; }
                }
            }
        }, ct);
    }

    public void Dispose()
    {
        try { _pipeCts?.Cancel(); } catch { }
        try { _pipeCts?.Dispose(); } catch { }
        _pipeCts = null;

        if (_mutex is not null)
        {
            if (_ownsMutex)
            {
                try { _mutex.ReleaseMutex(); } catch { }
                _ownsMutex = false;
            }
            try { _mutex.Dispose(); } catch { }
            _mutex = null;
        }
    }

    private static bool TrySignalRunningInstance(string[] args, int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeoutMs);

            string payload = args.Length > 0
                ? string.Join('\n', args)
                : "__ACTIVATE__";
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ClearStuckZombieInstances()
    {
        int myPid = Environment.ProcessId;
        foreach (var proc in Process.GetProcessesByName("BRPLAYER"))
        {
            try
            {
                if (proc.Id == myPid) continue;
                // Only kill if it has no window or isn't responding
                if (proc.MainWindowHandle == IntPtr.Zero || !proc.Responding)
                {
                    CrashLogger.LogWarning("SingleInstance", $"Terminating stuck BRPLAYER PID={proc.Id}");
                    proc.Kill(entireProcessTree: false);
                    proc.WaitForExit(1000);
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
    }
}
