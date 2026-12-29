using Microsoft.Win32;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Shell;

public enum ExplorerMenuState { NotInstalled, Installed, NeedsRepair }

/// <summary>
/// The "Renoise status" sub menu for .xrns files, registered for the current user only.
/// The registry root can be replaced so tests never touch the real menu.
/// </summary>
public sealed class ExplorerMenu(RegistryKey root, string classesPath = @"Software\Classes")
{
    private const string AssociationPath = @"SystemFileAssociations\.xrns\shell";
    private const string VerbName = "RenoiseXrnsManager.Status";
    private const string CreatedKeysValue = "CreatedParentKeys";

    private static readonly SongStatus[] MenuStatuses =
        [SongStatus.Draft, SongStatus.Potential, SongStatus.InProgress, SongStatus.Finalizing, SongStatus.Release];

    private string ShellPath => $@"{classesPath}\{AssociationPath}";
    private string VerbPath => $@"{ShellPath}\{VerbName}";

    public static ExplorerMenu ForCurrentUser() => new(Registry.CurrentUser);

    public static string Command(string executable, SongStatus status) => $"\"{executable}\" --set-status {status.Key()} \"%1\"";

    public void Install(string executable)
    {
        var created = MissingParents();
        using (var old = root.OpenSubKey(VerbPath))
            if (old?.GetValue(CreatedKeysValue) is string[] previous) created = previous;
        root.DeleteSubKeyTree(VerbPath, throwOnMissingSubKey: false);

        using var verb = root.CreateSubKey(VerbPath);
        verb.SetValue("MUIVerb", "Renoise status");
        verb.SetValue("SubCommands", "");
        verb.SetValue("MultiSelectModel", "Player");
        verb.SetValue(CreatedKeysValue, created, RegistryValueKind.MultiString);
        foreach (var status in MenuStatuses)
        {
            // Explorer sorts the entries by key name.
            using var item = verb.CreateSubKey($@"shell\{(int)status}-{status.Key()}");
            item.SetValue("MUIVerb", status.Label());
            item.SetValue("MultiSelectModel", "Player");
            using var command = item.CreateSubKey("command");
            command.SetValue("", Command(executable, status));
        }
        NotifyExplorer();
    }

    /// <summary>Removes the menu and the parent keys that Install had to create, if nothing else uses them.</summary>
    public void Uninstall()
    {
        string[] created;
        using (var verb = root.OpenSubKey(VerbPath))
        {
            if (verb is null) return;
            created = verb.GetValue(CreatedKeysValue) as string[] ?? [];
        }
        root.DeleteSubKeyTree(VerbPath, throwOnMissingSubKey: false);
        foreach (var path in created.OrderByDescending(p => p.Length))
        {
            using (var key = root.OpenSubKey($@"{classesPath}\{path}"))
                if (key is null || key.SubKeyCount > 0 || key.ValueCount > 0) continue;
            root.DeleteSubKey($@"{classesPath}\{path}", throwOnMissingSubKey: false);
        }
        NotifyExplorer();
    }

    public ExplorerMenuState GetState(string executable)
    {
        using var verb = root.OpenSubKey(VerbPath);
        if (verb is null) return ExplorerMenuState.NotInstalled;
        foreach (var status in MenuStatuses)
        {
            using var command = verb.OpenSubKey($@"shell\{(int)status}-{status.Key()}\command");
            if (!string.Equals(command?.GetValue("") as string, Command(executable, status), StringComparison.OrdinalIgnoreCase))
                return ExplorerMenuState.NeedsRepair;
        }
        return ExplorerMenuState.Installed;
    }

    private string[] MissingParents()
    {
        var missing = new List<string>();
        var path = "";
        foreach (var part in AssociationPath.Split('\\'))
        {
            path = path.Length == 0 ? part : path + "\\" + part;
            using var key = root.OpenSubKey($@"{classesPath}\{path}");
            if (key is null) missing.Add(path);
        }
        return [.. missing];
    }

    private static void NotifyExplorer() => SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}

/// <summary>Optional start with Windows, for the current user only.</summary>
public sealed class StartupEntry(RegistryKey root, string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run")
{
    public static StartupEntry ForCurrentUser() => new(Registry.CurrentUser);

    public bool IsEnabled
    {
        get
        {
            using var key = root.OpenSubKey(runPath);
            return key?.GetValue(AppPaths.AppName) is string;
        }
    }

    public void Set(bool enabled, string executable)
    {
        using var key = root.CreateSubKey(runPath);
        if (enabled) key.SetValue(AppPaths.AppName, $"\"{executable}\"");
        else key.DeleteValue(AppPaths.AppName, throwOnMissingValue: false);
    }
}
