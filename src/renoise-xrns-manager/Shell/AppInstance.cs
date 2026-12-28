using System.Runtime.InteropServices;

namespace RenoiseXrnsManager.Shell;

/// <summary>Single instance lock and signals between processes that use the same data folder.</summary>
public sealed class AppInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate, _refresh;
    private readonly List<RegisteredWaitHandle> _waits = [];

    private AppInstance(Mutex mutex, string key)
    {
        _mutex = mutex;
        _activate = Signal(key, "activate");
        _refresh = Signal(key, "refresh");
    }

    /// <summary>Returns null when another instance is running.</summary>
    public static AppInstance? TryAcquire(string key)
    {
        var mutex = new Mutex(true, @"Local\" + key, out var created);
        if (created) return new AppInstance(mutex, key);
        mutex.Dispose();
        return null;
    }

    public void Listen(Action activate, Action refresh)
    {
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => activate(), null, -1, false));
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(_refresh, (_, _) => refresh(), null, -1, false));
    }

    public static void NotifyActivate(string key)
    {
        AllowSetForegroundWindow(-1); // this process was started by the user, the running one was not
        Notify(key, "activate");
    }

    public static void NotifyRefresh(string key) => Notify(key, "refresh");

    private static void Notify(string key, string name)
    {
        if (!EventWaitHandle.TryOpenExisting(@$"Local\{key}-{name}", out var handle)) return;
        using (handle) handle.Set();
    }

    private static EventWaitHandle Signal(string key, string name) => new(false, EventResetMode.AutoReset, @$"Local\{key}-{name}");

    public void Dispose()
    {
        foreach (var wait in _waits) wait.Unregister(null);
        _activate.Dispose();
        _refresh.Dispose();
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
