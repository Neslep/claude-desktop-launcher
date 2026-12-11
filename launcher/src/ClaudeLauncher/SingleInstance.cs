using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using ClaudeLauncher.Core.Logging;

namespace ClaudeLauncher;

/// <summary>One launcher per user session: mutex <c>Local\ClaudeLauncher</c>; a second start signals the
/// first over the named pipe <c>ClaudeLauncher-activate</c> (current user only) and exits.</summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\ClaudeLauncher";
    private const string PipeName = "ClaudeLauncher-activate";
    private const int ASFW_ANY = -1;

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    private SingleInstance(Mutex m) { _mutex = m; }

    /// <summary>Returns the owner instance, or null when another launcher already runs.</summary>
    public static SingleInstance? TryAcquire()
    {
        var m = new Mutex(true, MutexName, out var createdNew);
        if (createdNew) return new SingleInstance(m);
        m.Dispose();
        return null;
    }

    /// <summary>Asks the running launcher to show its window. Best effort, waits at most ~2 s.</summary>
    public static void SignalExisting()
    {
        try
        {
            AllowSetForegroundWindow(ASFW_ANY); // let the first instance take the foreground
            using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            c.Connect(2000);
            c.WriteByte(1);
            c.Flush();
        }
        catch (Exception ex) { Log.Write($"single-instance signal failed: {ex.GetType().Name}"); }
    }

    /// <summary>Calls <paramref name="onActivate"/> (on a pool thread) for each signal.</summary>
    public void Listen(Action onActivate)
    {
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await s.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    var buf = new byte[1];
                    _ = await s.ReadAsync(buf, _cts.Token).ConfigureAwait(false);
                    onActivate();
                }
                catch (OperationCanceledException) { break; }
                catch (IOException ex)
                {
                    Log.Write($"single-instance pipe: {ex.GetType().Name}");
                    await Task.Delay(500).ConfigureAwait(false);
                }
            }
        });
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _mutex.ReleaseMutex(); } catch { }
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int pid);
}
