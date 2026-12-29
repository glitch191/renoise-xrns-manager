using Microsoft.Win32;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Shell;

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
