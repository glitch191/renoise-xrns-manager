using System.Runtime.InteropServices;

namespace RenoiseXrnsManager.Shell;

/// <summary>Single instance lock, and the signal that shows the window of the running instance.</summary>
public sealed class AppInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private RegisteredWaitHandle? _wait;

    private AppInstance(Mutex mutex, string key)
    {
        _mutex = mutex;
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName(key));
    }

    /// <summary>Returns null when another instance is running.</summary>
    public static AppInstance? TryAcquire(string key)
    {
        var mutex = new Mutex(true, @"Local\" + key, out var created);
        if (created) return new AppInstance(mutex, key);
        mutex.Dispose();
        return null;
    }

    public void Listen(Action activate) =>
        _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => activate(), null, -1, false);

    public static void NotifyActivate(string key)
    {
        AllowSetForegroundWindow(-1); // this process was started by the user, the running one was not
        if (!EventWaitHandle.TryOpenExisting(SignalName(key), out var handle)) return;
        using (handle) handle.Set();
    }

    private static string SignalName(string key) => @$"Local\{key}-activate";

    public void Dispose()
    {
        _wait?.Unregister(null);
        _activate.Dispose();
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
