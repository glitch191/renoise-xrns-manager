using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

namespace RenoiseXrnsManager.Tests;

public sealed class LiveUpdateTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly LibraryService _service;
    private volatile LibrarySnapshot? _last;

    public LiveUpdateTests()
    {
        _library.AddSong("first.xrns", 100);
        _service = new LibraryService(_library.Database);
        _service.Changed += s => { if (_last is null || s.Version > _last.Version) _last = s; };
        _service.SetScope([_library.Music], ["User Library"]);
        _service.Start();
    }

    public void Dispose() { _service.Dispose(); _library.Dispose(); }

    private SongEntry? Find(string relative) => _last?.Songs.FirstOrDefault(s => !s.Song.IsMissing && s.Song.Path == _library.File(relative));

    [Fact]
    public async Task Every_kind_of_change_appears_within_three_seconds()
    {
        await TestLibrary.WaitUntil(() => Find("first.xrns")?.Song.Bpm == 100);
        var id = _library.Mark("first.xrns");

        _library.AddSong(@"New folder\second.xrns", 110);
        await TestLibrary.WaitUntil(() => Find(@"New folder\second.xrns")?.Song.Bpm == 110);
        Assert.Contains(_library.File("New folder"), _last!.Folders);

        TestLibrary.WriteSong(_library.File("first.xrns"), 133, "changed");
        await TestLibrary.WaitUntil(() => Find("first.xrns")?.Song.Bpm == 133);

        File.Move(_library.File("first.xrns"), _library.File("renamed.xrns"));
        await TestLibrary.WaitUntil(() => Find("renamed.xrns") is not null);
        File.Move(_library.File("renamed.xrns"), _library.File(@"New folder\moved.xrns"));
        await TestLibrary.WaitUntil(() => Find(@"New folder\moved.xrns") is not null);
        _library.AssertMarked(id, @"New folder\moved.xrns", "first.xrns");

        Directory.Move(_library.File("New folder"), _library.File("Renamed folder"));
        await TestLibrary.WaitUntil(() => Find(@"Renamed folder\moved.xrns") is not null && Find(@"Renamed folder\second.xrns") is not null);

        _library.AddWav(@"Renamed folder\moved.wav");
        await TestLibrary.WaitUntil(() => Find(@"Renamed folder\moved.xrns")?.WavState == WavState.Ready);
        File.Delete(_library.File(@"Renamed folder\moved.wav"));
        await TestLibrary.WaitUntil(() => Find(@"Renamed folder\moved.xrns")?.WavState == WavState.None);

        File.Delete(_library.File(@"Renamed folder\second.xrns"));
        await TestLibrary.WaitUntil(() => Find(@"Renamed folder\second.xrns") is null && _last!.Songs.Count(s => s.Song.IsMissing) == 1);
    }

    [Fact]
    public async Task Song_replaced_with_a_gap_is_never_shown_as_missing()
    {
        await TestLibrary.WaitUntil(() => Find("first.xrns")?.Song.Bpm == 100);
        var id = _library.Mark("first.xrns");
        var wasMissing = false;
        _service.Changed += s => wasMissing |= s.Songs.Any(e => e.Song.IsMissing);
        File.Delete(_library.File("first.xrns"));
        await Task.Delay(700, TestContext.Current.CancellationToken);
        _library.AddSong("first.xrns", 150);
        await TestLibrary.WaitUntil(() => Find("first.xrns")?.Song.Bpm == 150);
        Assert.False(wasMissing);
        _library.AssertMarked(id, "first.xrns", "first.xrns");
    }

    [Fact]
    public async Task Unavailable_music_folder_gives_an_empty_list_until_it_returns()
    {
        await TestLibrary.WaitUntil(() => Find("first.xrns")?.Song.Bpm == 100);
        var id = _library.Mark("first.xrns");
        var away = _library.Music + " away";
        Directory.Move(_library.Music, away);
        _service.RequestScan();
        await TestLibrary.WaitUntil(() => _last is { IsAvailable: false });
        Assert.Empty(_last!.Songs); // otherwise every song would be shown without its WAV
        Directory.Move(away, _library.Music);
        _service.RequestScan();
        await TestLibrary.WaitUntil(() => Find("first.xrns") is not null);
        _library.AssertMarked(id, "first.xrns", "first.xrns");
    }

    [Fact]
    public async Task Several_music_folders_are_followed_and_one_can_be_away()
    {
        await TestLibrary.WaitUntil(() => Find("first.xrns")?.Song.Bpm == 100);
        var id = _library.Mark("first.xrns");
        var other = _library.Music + " other";
        var second = Path.Combine(other, "Sub", "second.xrns");
        Directory.CreateDirectory(Path.GetDirectoryName(second)!);
        TestLibrary.WriteSong(second, 90, "second");
        _service.SetScope([_library.Music, other], ["User Library"]);
        SongEntry? Second() => _last?.Songs.FirstOrDefault(s => !s.Song.IsMissing && s.Song.Path == second);
        await TestLibrary.WaitUntil(() => Second()?.Song.Bpm == 90 && Find("first.xrns") is not null);

        // Both are watched.
        TestLibrary.WriteSong(second, 95, "second, changed");
        _library.AddSong("third.xrns", 70);
        await TestLibrary.WaitUntil(() => Second()?.Song.Bpm == 95 && Find("third.xrns")?.Song.Bpm == 70);

        // One is away: only its songs are hidden, and a copy elsewhere does not take their data.
        var copy = File.ReadAllBytes(_library.File("first.xrns"));
        Directory.Move(_library.Music, _library.Music + " away");
        File.WriteAllBytes(Path.Combine(other, "first.xrns"), copy);
        _service.RequestScan();
        await TestLibrary.WaitUntil(() => _last is { UnavailableRoots.Count: 1, IsAvailable: true, Songs.Count: 2 });
        Assert.All(_last!.Songs, s => Assert.StartsWith(other, s.Song.Path));
        TestLibrary.WriteSong(second, 99, "second, changed again");
        await TestLibrary.WaitUntil(() => Second()?.Song.Bpm == 99);

        // It is found again by itself.
        Directory.Move(_library.Music + " away", _library.Music);
        await TestLibrary.WaitUntil(() => _last is { UnavailableRoots.Count: 0 } && Find("first.xrns") is not null, 8);
        _library.AssertMarked(id, "first.xrns", "first.xrns");

        // A song that moves from one music folder to the other keeps its data.
        File.Move(_library.File("first.xrns"), Path.Combine(other, "moved.xrns"));
        await TestLibrary.WaitUntil(() => _last!.Songs.Any(s => s.Song.Id == id && s.Song.Path == Path.Combine(other, "moved.xrns")));

        // A removed folder hides its songs without marking them as missing.
        _service.SetScope([_library.Music], ["User Library"]);
        await TestLibrary.WaitUntil(() => _last is { Roots.Count: 1, Songs.Count: 1 });
        Assert.All(_library.Database.GetSongs(), s => Assert.False(s.IsMissing));
    }

    [Fact]
    public async Task Changes_are_stored_in_the_order_in_which_they_were_made()
    {
        await TestLibrary.WaitUntil(() => Find("first.xrns")?.Song.Bpm == 100);
        var id = Find("first.xrns")!.Song.Id;
        for (var round = 0; round < 10; round++)
        {
            await Task.WhenAll(Enumerable.Range(1, 20).Select(i => _service.UpdateAsync(db => db.SetNote(id, $"{round}, {i}"))));
            Assert.Equal($"{round}, 20", _library.Song("first.xrns").Note);
        }
        _ = _service.UpdateAsync(db => { Thread.Sleep(200); db.SetNote(id, "last"); });
        _service.Dispose(); // closing the application waits for the last change
        Assert.Equal("last", _library.Song("first.xrns").Note);
    }

    [Fact]
    public async Task Locked_file_is_listed_and_read_when_released()
    {
        await TestLibrary.WaitUntil(() => Find("first.xrns") is not null);
        var path = _library.AddSong("prepared.tmp", 77);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
        {
            File.Move(path, _library.File("locked.xrns"));
            await TestLibrary.WaitUntil(() => Find("locked.xrns") is not null);
            Assert.Null(Find("locked.xrns")!.Song.Bpm);
        }
        await TestLibrary.WaitUntil(() => Find("locked.xrns")?.Song.Bpm == 77);
    }
}
