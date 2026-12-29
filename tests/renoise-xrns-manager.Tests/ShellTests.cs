using Microsoft.Win32;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Shell;

namespace RenoiseXrnsManager.Tests;

public sealed class ShellTests : IDisposable
{
    private const string Shell = @"Classes\SystemFileAssociations\.xrns\shell";
    private readonly string _rootName = @"Software\renoise-xrns-manager-tests-" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _root;

    public ShellTests() => _root = Registry.CurrentUser.CreateSubKey(_rootName);

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_rootName, false);
    }

    private static List<string> AllKeys(RegistryKey key, string prefix = "") => key.GetSubKeyNames().SelectMany(name =>
    {
        using var sub = key.OpenSubKey(name)!;
        return AllKeys(sub, prefix + name + @"\").Prepend(prefix + name);
    }).ToList();

    /// <summary>The keys that version 0.2 wrote.</summary>
    private void AddFormerMenu(params string[] createdParents)
    {
        using var verb = _root.CreateSubKey(Shell + @"\RenoiseXrnsManager.Status");
        verb.SetValue("MUIVerb", "Renoise status");
        verb.SetValue("CreatedParentKeys", createdParents, RegistryValueKind.MultiString);
        using var command = verb.CreateSubKey(@"shell\1-draft\command");
        command.SetValue("", "x.exe");
    }

    [Fact]
    public void Former_explorer_menu_is_removed_completely()
    {
        AddFormerMenu("SystemFileAssociations", @"SystemFileAssociations\.xrns", @"SystemFileAssociations\.xrns\shell");
        Assert.True(FormerExplorerMenu.Remove(_root, "Classes"));
        Assert.Equal(["Classes"], AllKeys(_root));
        Assert.False(FormerExplorerMenu.Remove(_root, "Classes"));
    }

    [Fact]
    public void Removing_the_former_menu_keeps_keys_of_other_programs()
    {
        _root.CreateSubKey(Shell + @"\OtherProgram\command").Dispose();
        _root.CreateSubKey(@"Classes\Unrelated").Dispose();
        var before = AllKeys(_root);
        AddFormerMenu(@"SystemFileAssociations\.xrns\shell", "Unrelated");
        FormerExplorerMenu.Remove(_root, "Classes");
        Assert.Equal(before, AllKeys(_root));
    }

    [Fact]
    public void Another_version_takes_the_place_of_the_running_one()
    {
        var key = "renoise-xrns-manager-tests-" + Guid.NewGuid().ToString("N");
        var old = AppInstance.TryAcquire(key, "1.0.0")!;
        Assert.Null(AppInstance.TryAcquire(key, "1.0.0"));
        Assert.True(AppInstance.IsRunning(key, "1.0.0"));
        Assert.False(AppInstance.IsRunning(key, "2.0.0"));
        Assert.Null(AppInstance.Replace(key, "2.0.0", TimeSpan.FromMilliseconds(300))); // it does not answer

        old.Listen(() => { }, old.Dispose);
        using var next = AppInstance.Replace(key, "2.0.0", TimeSpan.FromSeconds(10));
        Assert.NotNull(next);
        Assert.True(AppInstance.IsRunning(key, "2.0.0"));
        Assert.False(AppInstance.IsRunning(key, "1.0.0"));
    }

    private string? Run => _root.OpenSubKey("Run")?.GetValue(AppPaths.AppName) as string;

    [Fact]
    public void Start_with_windows_is_turned_on_once_and_follows_the_executable()
    {
        var paths = new AppPaths();
        var settings = new Settings();
        Assert.True(new StartupEntry(_root, paths, @"C:\a b\v1.exe", "Run").Prepare(settings));
        Assert.Equal("\"C:\\a b\\v1.exe\" --tray", Run);

        // Version 1.1 wrote an entry that opens the window.
        using (var key = _root.CreateSubKey("Run")) key.SetValue(AppPaths.AppName, "\"C:\\a b\\v1.exe\"");

        var updated = new StartupEntry(_root, paths, @"C:\a b\v2.exe", "Run");
        Assert.True(updated.IsEnabled);
        Assert.False(updated.Prepare(settings));
        Assert.Equal("\"C:\\a b\\v2.exe\" --tray", Run);

        // The user turned it off, here or in another program.
        updated.Set(false);
        Assert.False(updated.IsEnabled);
        Assert.False(updated.Prepare(settings));
        Assert.Null(Run);
    }

    [Fact]
    public void Start_with_windows_opens_the_chosen_data_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "renoise-xrns-manager tests " + Guid.NewGuid().ToString("N"));
        try
        {
            var entry = new StartupEntry(_root, new AppPaths(folder), @"C:\v1.exe", "Run");
            Assert.False(entry.Prepare(new Settings())); // only the user turns it on for another folder
            Assert.Null(Run);
            entry.Set(true);
            Assert.Equal($"\"C:\\v1.exe\" --tray --data-dir \"{folder}\"", Run);
            Assert.True(entry.IsEnabled);

            // The normal data folder does not take the entry over.
            var normal = new StartupEntry(_root, new AppPaths(), @"C:\v1.exe", "Run");
            Assert.False(normal.IsEnabled);
            Assert.False(normal.Prepare(new Settings()));
            Assert.True(entry.IsEnabled);

            var ending = new StartupEntry(_root, new AppPaths(folder + "\\"), @"C:\v1.exe", "Run");
            ending.Set(true);
            Assert.EndsWith("\\\\\"", Run);
            Assert.True(ending.IsEnabled);
        }
        finally { Directory.Delete(folder); }
    }
}
