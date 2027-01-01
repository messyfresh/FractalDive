using System.Runtime.InteropServices;

namespace FractalDive.Core;

/// <summary>
/// Keeps the machine awake while a movie renders (Astra review section 6:
/// wake-lock via SetThreadExecutionState, released on every exit path).
/// SetThreadExecutionState is per-thread state, and an async job hops
/// threads, so the state is held by a dedicated thread that sets it and
/// sleeps until disposed; disposal restores ES_CONTINUOUS on that same
/// thread before it exits. Create one per job; always Dispose (the job
/// runner does so in a finally).
/// </summary>
public sealed class WakeLock : IDisposable
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private readonly ManualResetEventSlim _release = new(false);
    private readonly Thread _thread;
    private bool _disposed;

    public WakeLock()
    {
        _thread = new Thread(() =>
        {
            SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);
            _release.Wait();
            SetThreadExecutionState(ES_CONTINUOUS);
        })
        {
            IsBackground = true,
            Name = "FractalDive.WakeLock",
        };
        _thread.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _release.Set();
        _thread.Join(TimeSpan.FromSeconds(5));
        _release.Dispose();
    }
}
