using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

namespace RenoiseXrnsManager.Tests;

public sealed class InventoryTests : IDisposable
{
    private readonly TestLibrary _library = new();
    public void Dispose() => _library.Dispose();

    [Fact]
    public void Finds_songs_in_sub_folders_and_skips_exclusions_and_other_types()
    {
        _library.AddSong("one.xrns", 128.5);
        _library.AddSong(@"Sub\Deep\Été d'or.XRNS", 90);
        _library.AddSong(@"User Library\ignored.xrns");
        _library.AddSong(@"Sub\user library\ignored.xrns");
        File.WriteAllText(_library.File("instrument.xrni"), "");
        File.WriteAllText(_library.File("backup.xrns.bak"), "");

        var scan = _library.Sync().Scan;

        Assert.Equal(2, scan.Songs.Count);
        Assert.Equal(128.5, _library.Song("one.xrns").Bpm);
        Assert.Equal(90, _library.Song(@"Sub\Deep\Été d'or.XRNS").Bpm);
        Assert.Equal([_library.File("Sub"), _library.File(@"Sub\Deep")], scan.Folders.Order());
    }

    [Fact]
    public void Folder_of_a_song_follows_a_change_of_the_music_folder()
    {
        _library.AddSong(@"Sub\Deep\one.xrns");
        _library.Sync();
        var entry = new SongEntry(_library.Song(@"Sub\Deep\one.xrns"), null);
        var item = new Views.SongItem(entry, [_library.Music], [], "To sort");
        Assert.Equal(@"Sub\Deep", item.Folder);
        item.Update(entry, [_library.File("Sub")], [], "To sort", false);
        Assert.Equal("Deep", item.Folder);
        // With several music folders the name tells which one. Two folders of the same name are shown with their path.
        item.Update(entry, [_library.Music, @"D:\Other"], [], "To sort", false);
        Assert.Equal(@"Music\Sub\Deep", item.Folder);
        item.Update(entry, [_library.Music, @"D:\Music"], [], "To sort", false);
        Assert.Equal(_library.File(@"Sub\Deep"), item.Folder);
    }

    [Fact]
    public void Exclusion_with_a_separator_is_relative_to_the_music_folder()
    {
        var scope = new LibraryScope([_library.Music], ["Sub/Old", " "]);
        Assert.False(scope.Contains(_library.File(@"Sub\Old\a.xrns")));
        Assert.True(scope.Contains(_library.File(@"Old\a.xrns")));
        Assert.True(scope.Contains(_library.File(@"Sub\Older\a.xrns")));
        Assert.False(scope.Contains(_library.Music + @"2\a.xrns"));
    }

    [Fact]
    public void Music_folders_never_overlap()
    {
        var scope = new LibraryScope([_library.File("Sub"), _library.Music + "\\", @"D:\Other", _library.Music.ToUpperInvariant()], ["Old"]);
        Assert.Equal([_library.Music, @"D:\Other"], scope.Roots);
        Assert.True(scope.Contains(@"D:\Other\a.xrns"));
        Assert.False(scope.Contains(@"D:\Other\Old\a.xrns"));
        Assert.False(scope.Contains(@"D:\a.xrns"));

        Assert.Null(LibraryScope.Add([_library.Music], _library.File("Sub"), out var parent));
        Assert.Equal(_library.Music, parent);
        Assert.Null(LibraryScope.Add([_library.Music], _library.Music + "\\", out _));
        Assert.Equal([_library.Music, @"D:\Other"], LibraryScope.Add([_library.Music], @"D:\Other", out _));
        // A folder that contains earlier ones takes their place.
        Assert.Equal([@"D:\Other", _library.Music], LibraryScope.Add([_library.File("Sub"), @"D:\Other", _library.File("Old")], _library.Music, out _));
    }

    [Fact]
    public void Unreadable_song_stays_listed_with_a_warning()
    {
        File.WriteAllText(_library.File("broken.xrns"), "not a zip archive");
        _library.AddSong("good.xrns", 140);
        _library.Sync();
        Assert.NotNull(_library.Song("broken.xrns").ReadError);
        Assert.Null(_library.Song("good.xrns").ReadError);
        Assert.Equal(140, _library.Song("good.xrns").Bpm);
    }

    [Fact]
    public void Unavailable_music_folder_does_not_mark_songs_as_missing()
    {
        _library.AddSong("one.xrns");
        _library.Sync();
        Directory.Move(_library.Music, _library.Music + "-away");
        Assert.Equal([_library.Music], _library.Sync().Scan.UnavailableRoots);
        Assert.False(Assert.Single(_library.Database.GetSongs()).IsMissing);
    }

    [Fact]
    public void Wav_state_uses_the_same_name_without_case_and_a_two_minute_tolerance()
    {
        var song = new Song { Path = @"C:\x\Song.xrns", ModifiedUtc = new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc) };
        DiskFile Wav(double minutesOlder) => new(@"C:\x\Song.wav", 1, song.ModifiedUtc.AddMinutes(-minutesOlder), default);
        Assert.Equal(WavState.None, new SongEntry(song, null).WavState);
        Assert.Equal(WavState.Ready, new SongEntry(song, Wav(2)).WavState);
        Assert.Equal(WavState.Outdated, new SongEntry(song, Wav(2.1)).WavState);
        Assert.Equal(WavState.Ready, new SongEntry(song, Wav(-60)).WavState);

        _library.AddSong("Song.xrns");
        _library.AddWav("SONG.WAV");
        Assert.True(_library.Sync().Scan.Wavs.ContainsKey(_library.File("Song.wav")));
    }
}
