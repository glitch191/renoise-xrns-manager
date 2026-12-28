using System.Diagnostics;
using Microsoft.Win32;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Shell;

namespace RenoiseXrnsManager.Tests;

public sealed class ShellTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly string _rootName = @"Software\renoise-xrns-manager-tests-" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _root;

    public ShellTests() => _root = Registry.CurrentUser.CreateSubKey(_rootName);

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_rootName, false);
        _library.Dispose();
    }

    private void SetMusicFolder() => new Settings { MusicFolder = _library.Music }.Save(_library.Paths);

    private static List<string> AllKeys(RegistryKey key, string prefix = "") => key.GetSubKeyNames().SelectMany(name =>
    {
        using var sub = key.OpenSubKey(name)!;
        return AllKeys(sub, prefix + name + @"\").Prepend(prefix + name);
    }).ToList();

    [Fact]
    public void Menu_targets_only_xrns_and_is_removed_completely()
    {
        var menu = new ExplorerMenu(_root, "Classes");
        const string exe = @"C:\Some folder\renoise-xrns-manager.exe";
        Assert.Equal(ExplorerMenuState.NotInstalled, menu.GetState(exe));
        menu.Install(exe);
        menu.Install(exe); // repairing must not lose track of the created keys
        Assert.Equal(ExplorerMenuState.Installed, menu.GetState(exe));
        Assert.Equal(ExplorerMenuState.NeedsRepair, menu.GetState(@"C:\Moved\renoise-xrns-manager.exe"));

        const string shell = @"Classes\SystemFileAssociations\.xrns\shell\";
        var keys = AllKeys(_root);
        Assert.All(keys, k => Assert.True(k.StartsWith(shell, StringComparison.Ordinal) || shell.StartsWith(k + @"\", StringComparison.Ordinal), k));
        using var verb = _root.OpenSubKey(shell + "RenoiseXrnsManager.Status")!;
        Assert.Equal("Renoise status", verb.GetValue("MUIVerb"));
        Assert.Equal("Player", verb.GetValue("MultiSelectModel"));
        using var items = verb.OpenSubKey("shell")!;
        var labels = items.GetSubKeyNames().Order(StringComparer.Ordinal).Select(n => { using var k = items.OpenSubKey(n)!; return (string)k.GetValue("MUIVerb")!; });
        Assert.Equal(["Draft", "Potential", "In progress", "Finalizing", "Release"], labels);
        using var command = items.OpenSubKey(@"3-in-progress\command")!;
        Assert.Equal($"\"{exe}\" --set-status in-progress \"%1\"", command.GetValue(""));

        menu.Uninstall();
        Assert.Equal(["Classes"], AllKeys(_root));
    }

    [Fact]
    public void Uninstall_keeps_keys_of_other_programs()
    {
        _root.CreateSubKey(@"Classes\SystemFileAssociations\.xrns\shell\OtherProgram\command").Dispose();
        var before = AllKeys(_root);
        var menu = new ExplorerMenu(_root, "Classes");
        menu.Install("x.exe");
        menu.Uninstall();
        Assert.Equal(before, AllKeys(_root));
    }

    [Fact]
    public void Startup_entry_is_off_until_enabled()
    {
        var entry = new StartupEntry(_root, "Run");
        Assert.False(entry.IsEnabled);
        entry.Set(true, "x.exe");
        Assert.True(entry.IsEnabled);
        entry.Set(false, "x.exe");
        Assert.False(entry.IsEnabled);
    }

    [Fact]
    public void Status_command_refuses_files_outside_the_followed_folder()
    {
        SetMusicFolder();
        var outside = Path.Combine(_library.Paths.DataDir, "outside.xrns");
        TestLibrary.WriteSong(outside, 120, "x");
        Assert.Contains("outside the followed folder", StatusCommand.Run(_library.Paths, "draft", [outside]));
        var excluded = _library.AddSong(@"User Library\x.xrns");
        Assert.NotNull(StatusCommand.Run(_library.Paths, "draft", [excluded]));
        Assert.NotNull(StatusCommand.Run(_library.Paths, "unknown", [_library.AddSong("a.xrns")]));
        Assert.Empty(_library.Database.GetSongs());
    }

    [Fact]
    public void Status_command_recognizes_a_song_renamed_while_the_application_was_closed()
    {
        SetMusicFolder();
        _library.AddSong("a.xrns");
        _library.Sync();
        var id = _library.Mark("a.xrns");
        File.Move(_library.File("a.xrns"), _library.File("b.xrns"));
        Assert.Null(StatusCommand.Run(_library.Paths, "release", [_library.File("b.xrns")]));
        var song = _library.Song("b.xrns");
        Assert.Equal((id, SongStatus.Release), (song.Id, song.Status));
        Assert.Single(song.TagIds);
    }

    [Fact]
    public async Task Twenty_simultaneous_status_commands_are_all_stored()
    {
        SetMusicFolder();
        var files = Enumerable.Range(1, 20).Select(i => _library.AddSong($"L'été n° {i}.xrns")).ToList();
        var exe = Path.Combine(AppContext.BaseDirectory, "renoise-xrns-manager.exe");
        var processes = files.Select((file, i) =>
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            string[] arguments = ["--data-dir", _library.Paths.DataDir, "--set-status", SongStatusInfo.All[1 + i % 5].Key(), file];
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            return Process.Start(start)!;
        }).ToList();
        foreach (var process in processes)
        {
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, process.ExitCode);
        }
        var songs = _library.Database.GetSongs();
        Assert.Equal(20, songs.Count);
        for (var i = 0; i < 20; i++)
            Assert.Equal(SongStatusInfo.All[1 + i % 5], songs.Single(s => s.Path == files[i]).Status);
    }
}
