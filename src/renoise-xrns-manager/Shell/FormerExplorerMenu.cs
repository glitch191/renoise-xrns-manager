using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RenoiseXrnsManager.Shell;

/// <summary>
/// Version 0.2 could add a "Renoise status" menu to .xrns files in Windows Explorer. The menu no longer exists, so
/// its registry keys are removed at startup when they are still there.
/// </summary>
public static class FormerExplorerMenu
{
    private const string VerbPath = @"SystemFileAssociations\.xrns\shell\RenoiseXrnsManager.Status";

    /// <summary>Also removes the parent keys that were created for the menu, unless something else uses them.</summary>
    public static bool Remove(RegistryKey root, string classesPath = @"Software\Classes")
    {
        string[] created;
        using (var verb = root.OpenSubKey($@"{classesPath}\{VerbPath}"))
        {
            if (verb is null) return false;
            created = verb.GetValue("CreatedParentKeys") as string[] ?? [];
        }
        root.DeleteSubKeyTree($@"{classesPath}\{VerbPath}", throwOnMissingSubKey: false);
        foreach (var path in created.Where(p => VerbPath.StartsWith(p + @"\", StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.Length))
        {
            using (var key = root.OpenSubKey($@"{classesPath}\{path}"))
                if (key is null || key.SubKeyCount > 0 || key.ValueCount > 0) continue;
            root.DeleteSubKey($@"{classesPath}\{path}", throwOnMissingSubKey: false);
        }
        SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
        return true;
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
