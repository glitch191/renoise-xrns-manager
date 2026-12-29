using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private Database Db => _library.Database;
    public void Dispose() => _library.Dispose();

    [Fact]
    public void Tag_names_ignore_case_and_extra_spaces()
    {
        var id = Db.GetOrCreateTag("  DnB ");
        Assert.Equal(id, Db.GetOrCreateTag("dnb"));
        Assert.Equal(Db.GetOrCreateTag("Été  chaud"), Db.GetOrCreateTag("ÉTÉ CHAUD"));
        Assert.Equal(["DnB", "Été chaud"], Db.GetTags().Select(t => t.Name));
        Assert.Throws<ArgumentException>(() => Db.GetOrCreateTag("  "));
    }

    [Fact]
    public void Tags_can_be_renamed_merged_recolored_and_deleted()
    {
        foreach (var name in new[] { "a", "b" }) _library.AddSong(name + ".xrns");
        _library.Sync();
        long x = Db.GetOrCreateTag("x"), y = Db.GetOrCreateTag("y");
        long a = _library.Song("a.xrns").Id, b = _library.Song("b.xrns").Id;
        Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [a] = [x, y], [b] = [x] });

        Assert.Equal(y, Db.RenameTag(x, " Y "));
        Assert.Null(Db.RenameTag(x, "X"));
        Db.SetTagColor(x, 4);
        Assert.Equal(new Tag(x, "X", 4), Db.GetTags().Single(t => t.Id == x));

        Db.MergeTags(x, y);
        Assert.Equal([y], _library.Song("a.xrns").TagIds);
        Assert.Equal([y], _library.Song("b.xrns").TagIds);

        Db.DeleteTag(y);
        Assert.Empty(_library.Song("a.xrns").TagIds);
        Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [a] = [y] }); // undo after the tag was deleted
        Assert.Empty(_library.Song("a.xrns").TagIds);
    }

    [Fact]
    public void Tags_disappear_with_their_last_song_and_undo_brings_them_back()
    {
        foreach (var name in new[] { "a", "b" }) _library.AddSong(name + ".xrns");
        _library.Sync();
        long a = _library.Song("a.xrns").Id, b = _library.Song("b.xrns").Id;
        long x = Db.GetOrCreateTag("x"), y = Db.GetOrCreateTag("y");
        Assert.Empty(Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [a] = [x, y], [b] = [x] }));
        Db.SetTagColor(y, 7);

        Assert.Empty(Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [b] = [] })); // still on the other song
        var removed = Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [a] = [x] });
        Assert.Equal([new Tag(y, "y", 7)], removed);
        Assert.Equal(["x"], Db.GetTags().Select(t => t.Name));

        var earlier = removed.ToDictionary(t => t.Id);
        Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [a] = [x, y] }, earlier);
        Assert.Equal(new Tag(y, "y", 7), Db.GetTags().Single(t => t.Name == "y"));

        // The same name was typed again before the undo, so the new tag is used.
        Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [a] = [x] });
        var again = Db.GetOrCreateTag("Y");
        Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [b] = [again] });
        Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [a] = [x, y] }, earlier);
        Assert.Equal([x, again], _library.Song("a.xrns").TagIds.Order());

        // A missing song keeps its tags until it is deleted from the library.
        Db.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [a] = [x] });
        File.Delete(_library.File("b.xrns"));
        _library.Sync();
        Assert.Equal(2, new Database(Db.FilePath).GetTags().Count);
        Db.DeleteMissingSongs([b]);
        Assert.Equal(["x"], Db.GetTags().Select(t => t.Name));
        Db.GetOrCreateTag("left over by an older version");
        Assert.Equal(["x"], new Database(Db.FilePath).GetTags().Select(t => t.Name));
    }

    [Fact]
    public void Statuses_can_be_added_renamed_recolored_moved_and_deleted()
    {
        foreach (var name in new[] { "a", "b" }) _library.AddSong(name + ".xrns");
        _library.Sync();
        long a = _library.Song("a.xrns").Id, b = _library.Song("b.xrns").Id;
        Assert.Equal(SongStatus.Defaults, Db.GetStatuses());

        var mixed = Db.AddStatus("  Mixed   down ", 0x123456)!.Value;
        Assert.Equal(new SongStatus(mixed, "Mixed down", 0x123456), Db.GetStatuses()[^1]);
        Assert.Null(Db.AddStatus("MIXED DOWN", 0));
        Assert.False(Db.RenameStatus(mixed, "draft"));
        Assert.True(Db.RenameStatus(mixed, "Mixed"));
        Assert.True(Db.RenameStatus(SongStatus.ToSort, "Inbox"));
        Db.SetStatusColor(SongStatus.Draft, 0xABCDEF);
        Db.MoveStatus(mixed, -1);
        Db.MoveStatus(SongStatus.ToSort, -1); // already the first
        Assert.Equal(["Inbox", "Draft", "Potential", "In progress", "Finalizing", "Mixed", "Release"], Db.GetStatuses().Select(s => s.Name));
        Assert.Equal(0xABCDEF, Db.GetStatuses()[1].Color);

        Db.SetStatus(new Dictionary<long, int> { [a] = mixed, [b] = SongStatus.Draft });
        Db.DeleteStatus(mixed, 999); // unknown target
        Db.DeleteStatus(SongStatus.ToSort, SongStatus.Draft); // new songs need it
        Assert.Equal(7, Db.GetStatuses().Count);
        Db.DeleteStatus(mixed, SongStatus.Release);
        Assert.Equal(SongStatus.Release, _library.Song("a.xrns").Status);
        Assert.Equal(SongStatus.Draft, _library.Song("b.xrns").Status);
        Db.SetStatus(new Dictionary<long, int> { [a] = mixed }); // undo after the status was deleted
        Assert.Equal(SongStatus.Release, _library.Song("a.xrns").Status);

        for (var i = 7; i <= Database.MaxStatuses; i++) Assert.True(Db.AddStatus("More " + i, 0) > mixed);
        Assert.Null(Db.AddStatus("Too many", 0));
        Assert.Equal(Db.GetStatuses(), new Database(Db.FilePath).GetStatuses());
    }

    [Fact]
    public void Older_library_gets_the_default_statuses_and_keeps_its_songs()
    {
        _library.AddSong("c.xrns");
        _library.AddSong("a.xrns");
        _library.Sync();
        _library.AddSong(@"Sub\b.xrns");
        _library.Sync();
        var id = _library.Mark("a.xrns");
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + Db.FilePath))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE statuses; ALTER TABLE songs DROP COLUMN position; ALTER TABLE songs DROP COLUMN pinned; PRAGMA user_version=2";
            command.ExecuteNonQuery();
        }
        Assert.Equal(SongStatus.Defaults, new Database(Db.FilePath).GetStatuses());
        Assert.Equal(["a", "b", "c"], Order(null)); // the manual order starts with the names
        _library.AssertMarked(id, "a.xrns", "a.xrns");
    }

    private string[] Order(int? status) =>
        [.. Db.GetSongs().Where(s => status is null || s.Status == status).OrderBy(s => s.Position).Select(s => Path.GetFileNameWithoutExtension(s.Path))];

    [Fact]
    public void Songs_can_be_arranged_and_every_change_undone()
    {
        const int first = SongStatus.ToSort, draft = SongStatus.Draft;
        foreach (var name in new[] { "c", "a", "d", "b" }) _library.AddSong(name + ".xrns");
        _library.Sync();
        long Id(string name) => _library.Song(name + ".xrns").Id;
        Assert.Equal(["a", "b", "c", "d"], Order(first));

        var steps = new Stack<(IReadOnlyList<SongPlace> Undo, List<Song> Before)>();
        void Do(Func<IReadOnlyList<SongPlace>> change) { var before = Db.GetSongs(); steps.Push((change(), before)); }

        Do(() => Db.PlaceSongs([Id("d"), Id("a")], first, Id("c"), false));
        Assert.Equal(["b", "d", "a", "c"], Order(first));
        Do(() => Db.PlaceSongs([Id("b")], first, Id("c"), true));
        Assert.Equal(["d", "a", "c", "b"], Order(first));

        // Without a chosen place songs arrive at the top and keep their order.
        Do(() => Db.SetStatus(new Dictionary<long, int> { [Id("c")] = draft }));
        Do(() => Db.SetStatus(new Dictionary<long, int> { [Id("a")] = draft, [Id("d")] = draft }));
        Assert.Equal(["d", "a", "c"], Order(draft));
        Do(() => Db.PlaceSongs([Id("b")], draft, Id("d"), true));
        Assert.Equal(["d", "b", "a", "c"], Order(draft));
        Do(() => Db.SetPinned([Id("a")], true));
        Assert.True(_library.Song("a.xrns").IsPinned);
        Assert.Empty(Db.SetPinned([Id("a")], true));
        Assert.Empty(Db.PlaceSongs([Id("a")], 999, null, false));

        while (steps.TryPop(out var step))
        {
            Db.RestorePlaces(step.Undo);
            Assert.Equal(step.Before.Select(s => (s.Id, s.Status, s.Position, s.IsPinned)), Db.GetSongs().Select(s => (s.Id, s.Status, s.Position, s.IsPinned)));
        }

        // A new file, and the songs of a deleted status.
        _library.AddSong("e.xrns");
        _library.Sync();
        Assert.Equal(["e", "a", "b", "c", "d"], Order(first));
        Db.PlaceSongs([Id("c"), Id("b")], draft, null, false);
        Db.DeleteStatus(draft, first);
        Assert.Equal(["c", "b", "e", "a", "d"], Order(first));

        // A changed or moved file keeps its place.
        Db.SetPinned([Id("e")], true);
        _library.AddSong("e.xrns", 99, "changed");
        File.Move(_library.File("b.xrns"), _library.File("z.xrns"));
        _library.Sync();
        Assert.Equal(["c", "z", "e", "a", "d"], Order(first));
        Assert.True(_library.Song("e.xrns").IsPinned);
    }

    [Fact]
    public void Only_missing_songs_can_be_deleted()
    {
        _library.AddSong("a.xrns");
        _library.Sync();
        var id = _library.Song("a.xrns").Id;
        Db.DeleteMissingSongs([id]);
        Assert.Single(Db.GetSongs());
        File.Delete(_library.File("a.xrns"));
        _library.Sync();
        Db.DeleteMissingSongs([id]);
        Assert.Empty(Db.GetSongs());
    }

    [Fact]
    public void Backup_is_daily_consistent_and_limited_to_ten()
    {
        _library.AddSong("a.xrns");
        _library.Sync();
        _library.Mark("a.xrns", "kept");
        for (var day = 1; day <= 12; day++) Db.BackupIfDue(_library.Paths.BackupDir, new DateTime(2024, 1, day));
        var first = File.GetLastWriteTimeUtc(Path.Combine(_library.Paths.BackupDir, "library-2024-01-12.db"));
        Db.BackupIfDue(_library.Paths.BackupDir, new DateTime(2024, 1, 12));
        var files = Directory.GetFiles(_library.Paths.BackupDir).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(10, files.Count);
        Assert.Equal("library-2024-01-03.db", files[0]);
        Assert.Equal(first, File.GetLastWriteTimeUtc(Path.Combine(_library.Paths.BackupDir, files[^1]!)));

        var restored = Path.Combine(_library.Paths.DataDir, "restored.db");
        File.Copy(Path.Combine(_library.Paths.BackupDir, files[^1]!), restored);
        Assert.Equal("kept", Assert.Single(new Database(restored).GetTags()).Name);
    }

    [Fact]
    public void Damaged_database_is_reported_and_left_untouched()
    {
        var file = Path.Combine(_library.Paths.DataDir, "damaged.db");
        File.WriteAllText(file, new string('x', 5000));
        Assert.Throws<DatabaseDamagedException>(() => new Database(file));
        Assert.Equal(new string('x', 5000), File.ReadAllText(file));
    }

    [Fact]
    public void Settings_are_stored_and_invalid_values_corrected()
    {
        var settings = Settings.Load(_library.Paths);
        Assert.Empty(settings.MusicFolders);
        Assert.Equal((1.25, 1), (settings.Zoom, settings.Volume));
        settings.Volume = 0.8;
        settings.MusicFolders = [_library.Music, @"D:\Other"];
        settings.Zoom = 9;
        settings.BoardOrder = SongOrder.Newest;
        settings.ColumnLayouts[SongStatus.Draft] = new ColumnLayout(SongOrder.Manual, true);
        settings.Save(_library.Paths);
        var loaded = Settings.Load(_library.Paths);
        Assert.Equal([_library.Music, @"D:\Other"], loaded.MusicFolders);
        Assert.Equal((2, 0.8), (loaded.Zoom, loaded.Volume)); // chosen by the user
        Assert.Equal((SongOrder.Newest, false), (loaded.BoardOrder, loaded.CompactCards));
        Assert.Equal(new ColumnLayout(SongOrder.Manual, true), Assert.Single(loaded.ColumnLayouts).Value);
        // The settings of versions before 1.2 have a single folder.
        File.WriteAllText(_library.Paths.SettingsFile, """{ "MusicFolder": "D:\\Songs", "Zoom": 1.5 }""");
        Assert.Equal([@"D:\Songs"], Settings.Load(_library.Paths).MusicFolders);
        // Their default volume was 80%.
        foreach (var (stored, expected) in new[] { ("0.8", 1), ("0.35", 0.35), ("0", 0) })
        {
            File.WriteAllText(_library.Paths.SettingsFile, $"{{ \"Volume\": {stored} }}");
            Assert.Equal(expected, Settings.Load(_library.Paths).Volume);
        }
        File.WriteAllText(_library.Paths.SettingsFile, "{ damaged");
        Assert.Equal(1.25, Settings.Load(_library.Paths).Zoom);
        Assert.True(File.Exists(_library.Paths.SettingsFile + ".unreadable"));
    }
}
