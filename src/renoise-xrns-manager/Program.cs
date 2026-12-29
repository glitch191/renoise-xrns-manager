using System.Runtime.InteropServices;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Shell;

namespace RenoiseXrnsManager;

public static class Program
{
    private const string Usage = """
        Options:
          --data-dir <folder>            Store the library, settings and logs in another folder.
          --tray                         Start in the notification area, without a window.
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        string? dataDir = null;
        var inTray = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data-dir" when i + 1 < args.Length: dataDir = args[++i]; break;
                case StartupEntry.TrayOption: inTray = true; break;
                default:
                    ShowMessage($"Unknown or incomplete option: {args[i]}\n\n{Usage}");
                    return 2;
            }
        }

        try
        {
            var paths = new AppPaths(dataDir);
            Log.Initialize(paths);
            return RunWindow(paths, inTray);
        }
        catch (DatabaseDamagedException e)
        {
            Log.Error("Opening the library", e);
            var folder = new AppPaths(dataDir).DataDir;
            ShowMessage($"The library file is damaged and was left untouched:\n{Path.Combine(folder, "library.db")}\n\n"
                + $"To restore a backup: close the application, rename the damaged file, delete library.db-wal and library.db-shm if they exist, then copy the most recent file from\n{Path.Combine(folder, "backups")}\nto library.db.");
            return 3;
        }
        catch (Exception e)
        {
            Log.Error("Unexpected error", e);
            ShowMessage("The application could not continue: " + e.Message);
            return 4;
        }
    }

    private static int RunWindow(AppPaths paths, bool inTray)
    {
        var version = Views.SettingsView.AppVersion;
        var acquired = AppInstance.TryAcquire(paths.InstanceKey, version);
        if (acquired is null && !AppInstance.IsRunning(paths.InstanceKey, version))
        {
            // Another version is running, perhaps hidden in the notification area. The one just started replaces it.
            acquired = AppInstance.Replace(paths.InstanceKey, version, TimeSpan.FromSeconds(30));
            if (acquired is null)
                ShowMessage($"Another version of {AppPaths.AppName} is still running, so version {version} was not opened.\n\n"
                    + "Right-click its icon in the notification area next to the clock, choose Quit, then start this version again.");
        }
        if (acquired is null)
        {
            if (!inTray) AppInstance.NotifyActivate(paths.InstanceKey);
            return 0;
        }
        using var instance = acquired;
        // Opened before the interface exists, so a damaged file is reported without a half loaded window.
        var database = new Database(paths.DatabaseFile);
        return new App(paths, instance, database, inTray).Run();
    }

    private static void ShowMessage(string text) => MessageBoxW(0, text, AppPaths.AppName, 0x40);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
