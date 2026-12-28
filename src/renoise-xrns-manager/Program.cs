using System.Runtime.InteropServices;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Shell;

namespace RenoiseXrnsManager;

public static class Program
{
    private const string Usage = """
        Options:
          --data-dir <folder>            Store the library, settings and logs in another folder.
          --set-status <status> <files>  Store a status without opening the window.
                                         Statuses: to-sort, draft, potential, in-progress, finalizing, release
          --install-shell-menu           Add the "Renoise status" Explorer menu for the current user.
          --uninstall-shell-menu         Remove that menu.
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        string? dataDir = null, status = null, action = null;
        var files = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data-dir" when i + 1 < args.Length: dataDir = args[++i]; break;
                case "--set-status" when i + 1 < args.Length: status = args[++i]; break;
                case "--install-shell-menu" or "--uninstall-shell-menu": action = args[i]; break;
                default:
                    if (status is not null && !args[i].StartsWith("--", StringComparison.Ordinal)) { files.Add(args[i]); break; }
                    ShowMessage($"Unknown or incomplete option: {args[i]}\n\n{Usage}");
                    return 2;
            }
        }

        try
        {
            if (action is not null) return ChangeMenu(action);
            var paths = new AppPaths(dataDir);
            Log.Initialize(paths);
            if (status is not null)
            {
                var problem = StatusCommand.Run(paths, status, files);
                if (problem is null) return 0;
                Log.Write("Status command: " + problem);
                ShowMessageOnce(paths, problem);
                return 1;
            }
            return RunWindow(paths);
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

    private static int RunWindow(AppPaths paths)
    {
        using var instance = AppInstance.TryAcquire(paths.InstanceKey);
        if (instance is null)
        {
            AppInstance.NotifyActivate(paths.InstanceKey);
            return 0;
        }
        // Opened before the interface exists, so a damaged file is reported without a half loaded window.
        var database = new Database(paths.DatabaseFile);
        return new App(paths, instance, database).Run();
    }

    private static int ChangeMenu(string action)
    {
        var menu = ExplorerMenu.ForCurrentUser();
        if (action == "--install-shell-menu") menu.Install(Environment.ProcessPath!);
        else menu.Uninstall();
        return 0;
    }

    /// <summary>Explorer starts one process per selected file. Only one of them shows its message.</summary>
    private static void ShowMessageOnce(AppPaths paths, string text)
    {
        using var mutex = new Mutex(true, @$"Local\{paths.InstanceKey}-message", out var first);
        if (first) ShowMessage(text);
    }

    private static void ShowMessage(string text) => MessageBoxW(0, text, AppPaths.AppName, 0x40);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
