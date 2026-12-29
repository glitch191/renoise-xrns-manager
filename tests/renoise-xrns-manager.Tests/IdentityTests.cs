using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Tests;

/// <summary>Changes made while the application is closed.</summary>
public sealed class IdentityTests : IDisposable
{
    private readonly TestLibrary _library = new();
    public void Dispose() => _library.Dispose();

    private long Prepare(string name)
    {
        _library.AddSong(name);
        _library.Sync();
        return _library.Mark(name);
    }

    [Fact]
    public void Rename_and_move_keep_user_data()
    {
        var id = Prepare("a.xrns");
        Directory.CreateDirectory(_library.File("Sub"));
        File.Move(_library.File("a.xrns"), _library.File(@"Sub\Déjà vu.xrns"));
        _library.Sync();
        _library.AssertMarked(id, @"Sub\Déjà vu.xrns", "a.xrns");
        Assert.Single(_library.Database.GetSongs());
    }

    [Fact]
    public void Renamed_folder_keeps_user_data()
    {
        var id = Prepare(@"Old\a.xrns");
        Directory.Move(_library.File("Old"), _library.File("New"));
        _library.Sync();
        _library.AssertMarked(id, @"New\a.xrns", @"Old\a.xrns");
    }

    [Fact]
    public void Case_only_rename_keeps_user_data()
    {
        var id = Prepare("a.xrns");
        File.Move(_library.File("a.xrns"), _library.File("A.xrns"));
        _library.Sync();
        _library.AssertMarked(id, "A.xrns", "a.xrns");
    }

    [Fact]
    public void File_replaced_at_the_same_path_is_the_same_song()
    {
        var id = Prepare("a.xrns");
        // Save the way many programs do: write a new file, remove the old one, rename.
        TestLibrary.WriteSong(_library.File("a.tmp"), 99, "new content");
        File.Delete(_library.File("a.xrns"));
        File.Move(_library.File("a.tmp"), _library.File("a.xrns"));
        _library.Sync();
        _library.AssertMarked(id, "a.xrns", "a.xrns");
        Assert.Equal(99, _library.Song("a.xrns").Bpm);
    }

    [Fact]
    public void Edited_in_place_then_renamed_keeps_user_data()
    {
        var id = Prepare("a.xrns");
        File.WriteAllText(_library.File("a.xrns"), "edited in place");
        File.Move(_library.File("a.xrns"), _library.File("b.xrns"));
        _library.Sync();
        _library.AssertMarked(id, "b.xrns", "a.xrns");
    }

    [Fact]
    public void Move_through_another_volume_is_recognized_by_content()
    {
        var id = Prepare("a.xrns");
        // Copy and delete gives a new file id and creation time, like a move between volumes.
        File.Copy(_library.File("a.xrns"), _library.File("b.xrns"));
        File.SetCreationTimeUtc(_library.File("b.xrns"), DateTime.UtcNow.AddHours(1));
        File.SetLastWriteTimeUtc(_library.File("b.xrns"), DateTime.UtcNow.AddHours(1));
        File.Delete(_library.File("a.xrns"));
        _library.Sync();
        _library.AssertMarked(id, "b.xrns", "a.xrns");
    }

    [Fact]
    public void Copy_is_a_new_song()
    {
        var id = Prepare("a.xrns");
        File.Copy(_library.File("a.xrns"), _library.File("b.xrns"));
        _library.Sync();
        _library.AssertMarked(id, "a.xrns", "a.xrns");
        Assert.Equal(SongStatus.ToSort, _library.Song("b.xrns").Status);
        Assert.Empty(_library.Database.GetMatchCandidates());
    }

    [Theory]
    [InlineData(0)] // same size and same time: only the file id and the content tell the songs apart
    [InlineData(1)]
    public void Chain_of_renames_is_followed(int minutesApart)
    {
        var time = new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_library.AddSong("a.xrns"), time);
        File.SetLastWriteTimeUtc(_library.AddSong("b.xrns"), time.AddMinutes(minutesApart));
        Assert.Equal(new FileInfo(_library.File("a.xrns")).Length, new FileInfo(_library.File("b.xrns")).Length);
        _library.Sync();
        var a = _library.Mark("a.xrns");
        var b = _library.Mark("b.xrns");
        File.Move(_library.File("b.xrns"), _library.File("c.xrns"));
        File.Move(_library.File("a.xrns"), _library.File("b.xrns"));
        _library.Sync();
        _library.AssertMarked(a, "b.xrns", "a.xrns");
        _library.AssertMarked(b, "c.xrns", "b.xrns");
        Assert.Equal(2, _library.Database.GetSongs().Count);
    }

    [Fact]
    public void Path_wins_when_an_old_version_is_kept_under_another_name()
    {
        var id = Prepare("a.xrns");
        File.Move(_library.File("a.xrns"), _library.File("a old.xrns"));
        TestLibrary.WriteSong(_library.File("a.xrns"), 100, "new version");
        _library.Sync();
        _library.AssertMarked(id, "a.xrns", "a.xrns");
        Assert.Equal(SongStatus.ToSort, _library.Song("a old.xrns").Status);
    }

    [Fact]
    public void Another_song_renamed_to_the_path_of_a_missing_song_keeps_its_own_data()
    {
        var a = Prepare("a.xrns");
        var b = Prepare("b.xrns");
        File.Delete(_library.File("a.xrns"));
        _library.Sync();
        File.Move(_library.File("b.xrns"), _library.File("a.xrns"));
        _library.Sync();
        _library.AssertMarked(b, "a.xrns", "b.xrns");
        Assert.True(_library.Database.GetSongs().Single(s => s.Id == a).IsMissing);
    }

    [Fact]
    public void Deleted_song_is_kept_as_missing_and_returns_with_its_data()
    {
        var id = Prepare("a.xrns");
        File.Delete(_library.File("a.xrns"));
        _library.Sync();
        Assert.True(Assert.Single(_library.Database.GetSongs()).IsMissing);
        _library.AddSong("a.xrns");
        _library.Sync();
        _library.AssertMarked(id, "a.xrns", "a.xrns");
    }

    [Fact]
    public void Several_possible_matches_are_left_to_the_user()
    {
        _library.AddSong("a.xrns", content: "same");
        _library.AddSong("b.xrns", content: "same");
        _library.Sync();
        var a = _library.Mark("a.xrns", "Tag A");
        var b = _library.Mark("b.xrns", "Tag B");
        File.Copy(_library.File("a.xrns"), _library.File("c.tmp"));
        File.Delete(_library.File("a.xrns"));
        File.Delete(_library.File("b.xrns"));
        _library.Sync();
        File.Move(_library.File("c.tmp"), _library.File("c.xrns"));
        File.SetCreationTimeUtc(_library.File("c.xrns"), DateTime.UtcNow.AddHours(1));
        _library.Sync();

        var added = _library.Song("c.xrns");
        Assert.Equal(SongStatus.ToSort, added.Status);
        Assert.Equal([a, b], _library.Database.GetMatchCandidates().Select(c => c.MissingSongId).Order());

        _library.Database.ResolveMatch(added.Id, b);
        _library.AssertMarked(b, "c.xrns", "b.xrns");
        Assert.Empty(_library.Database.GetMatchCandidates());
        Assert.Equal(2, _library.Database.GetSongs().Count);
        Assert.Empty(_library.Sync().Changes.Updated);
    }

    [Fact]
    public void Same_name_in_another_folder_with_other_content_is_left_to_the_user()
    {
        var id = Prepare(@"One\a.xrns");
        File.Delete(_library.File(@"One\a.xrns"));
        _library.AddSong(@"Two\a.xrns", content: "changed");
        File.SetCreationTimeUtc(_library.File(@"Two\a.xrns"), DateTime.UtcNow.AddHours(1));
        _library.Sync();
        Assert.Equal(id, Assert.Single(_library.Database.GetMatchCandidates()).MissingSongId);
        _library.Database.ResolveMatch(_library.Song(@"Two\a.xrns").Id, null);
        Assert.Empty(_library.Database.GetMatchCandidates());
        Assert.Equal(SongStatus.ToSort, _library.Song(@"Two\a.xrns").Status);
    }
}
