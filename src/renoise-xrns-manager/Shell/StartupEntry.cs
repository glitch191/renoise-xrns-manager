using Microsoft.Win32;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Shell;

/// <summary>Start with Windows, for the current user only. There is one entry, which opens one data folder.</summary>
public sealed class StartupEntry(RegistryKey root, AppPaths paths, string executable, string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run")
{
    public static StartupEntry ForCurrentUser(AppPaths paths) => new(Registry.CurrentUser, paths, Environment.ProcessPath!);

    /// <summary>True when Windows opens this data folder, with this executable or with an earlier one.</summary>
    public bool IsEnabled => Command is { } command && command.EndsWith(Arguments, StringComparison.OrdinalIgnoreCase)
        && command.IndexOf('"', 1) == command.Length - Arguments.Length - 1;

    private string? Command
    {
        get
        {
            using var key = root.OpenSubKey(runPath);
            return key?.GetValue(AppPaths.AppName) as string;
        }
    }

    // A backslash before the last quote would escape it.
    private string Arguments => paths.IsDefault ? "" : $" --data-dir \"{paths.DataDir}{(paths.DataDir.EndsWith('\\') ? "\\" : "")}\"";

    public void Set(bool enabled)
    {
        using var key = root.CreateSubKey(runPath);
        if (enabled) key.SetValue(AppPaths.AppName, $"\"{executable}\"{Arguments}");
        else key.DeleteValue(AppPaths.AppName, throwOnMissingValue: false);
    }

    /// <summary>
    /// Follows an executable that was moved or updated, and turns the start with Windows on the first time. Other data
    /// folders, used for tests and demonstrations, are left to the user. Returns true when it was just turned on.
    /// </summary>
    public bool Prepare(Settings settings)
    {
        if (IsEnabled) Set(true);
        else if (settings.StartWithWindows is null && paths.IsDefault && Command is null)
        {
            Set(true);
            settings.StartWithWindows = true;
            return true;
        }
        return false;
    }
}
