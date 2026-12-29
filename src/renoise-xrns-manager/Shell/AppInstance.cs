using System.Runtime.InteropServices;

namespace RenoiseXrnsManager.Shell;

/// <summary>
/// Single instance lock, and the signals to the running instance: show the window, or quit because another version of
/// the application was started.
/// </summary>
public sealed class AppInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate, _quit, _version;
    private readonly List<RegisteredWaitHandle> _waits = [];

    private AppInstance(Mutex mutex, string key, string version)
    {
        _mutex = mutex;
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName(key, "activate"));
        _quit = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName(key, "quit"));
        _version = new EventWaitHandle(false, EventResetMode.ManualReset, SignalName(key, version)); // only its name matters
    }

    /// <summary>Returns null when another instance is running.</summary>
    public static AppInstance? TryAcquire(string key, string version)
    {
        var mutex = new Mutex(true, @"Local\" + key, out var created);
        if (created) return new AppInstance(mutex, key, version);
        mutex.Dispose();
        return null;
    }

    public static bool IsRunning(string key, string version)
    {
        if (!EventWaitHandle.TryOpenExisting(SignalName(key, version), out var handle)) return false;
        handle.Dispose();
        return true;
    }

    /// <summary>
    /// Asks the running instance to quit and takes its place. Returns null when it did not quit in time, for example
    /// because the user chose to continue a generation.
    /// </summary>
    public static AppInstance? Replace(string key, string version, TimeSpan patience)
    {
        AllowSetForegroundWindow(-1); // it may have to ask the user something
        if (!Notify(key, "quit")) return TryAcquire(key, version);
        for (var end = DateTime.UtcNow + patience; DateTime.UtcNow < end; Thread.Sleep(100))
            if (TryAcquire(key, version) is { } instance) return instance;
        return null;
    }

    public void Listen(Action activate, Action quit)
    {
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => activate(), null, -1, false));
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(_quit, (_, _) => quit(), null, -1, false));
    }

    public static void NotifyActivate(string key)
    {
        AllowSetForegroundWindow(-1); // this process was started by the user, the running one was not
        Notify(key, "activate");
    }

    private static bool Notify(string key, string name)
    {
        if (!EventWaitHandle.TryOpenExisting(SignalName(key, name), out var handle)) return false;
        using (handle) return handle.Set();
    }

    private static string SignalName(string key, string name) => @$"Local\{key}-{name}";

    public void Dispose()
    {
        foreach (var wait in _waits) wait.Unregister(null);
        _activate.Dispose();
        _quit.Dispose();
        _version.Dispose();
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
