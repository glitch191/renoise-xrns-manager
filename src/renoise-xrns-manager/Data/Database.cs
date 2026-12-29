using System.Globalization;
using Microsoft.Data.Sqlite;

namespace RenoiseXrnsManager.Data;

public sealed class DatabaseDamagedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// SQLite storage. Every call opens a pooled connection, so the class can be used from any thread,
/// and WAL mode plus the busy timeout let several processes write at the same time.
/// </summary>
public sealed class Database
{
    private const int SchemaVersion = 4;
    public const int PaletteSize = 10;
    /// <summary>One for each digit key.</summary>
    public const int MaxStatuses = 10;
    private readonly string _connectionString;

    public Database(string file)
    {
        FilePath = file;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = file,
            ForeignKeys = true,
            DefaultTimeout = 30,
        }.ToString();
        try
        {
            using var connection = Open();
            CheckIntegrity(connection);
            Execute(connection, "PRAGMA journal_mode=WAL");
            Migrate(connection);
            RemoveUnusedTags(connection);
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26) // SQLITE_CORRUPT, SQLITE_NOTADB
        {
            SqliteConnection.ClearAllPools();
            throw new DatabaseDamagedException("The library database is damaged.", e);
        }
        catch (DatabaseDamagedException)
        {
            SqliteConnection.ClearAllPools();
            throw;
        }
    }

    public string FilePath { get; }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA synchronous=NORMAL");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void CheckIntegrity(SqliteConnection connection)
    {
        using var command = Command(connection, "PRAGMA quick_check(1)");
        var result = command.ExecuteScalar() as string;
        if (result != "ok") throw new DatabaseDamagedException("The library database is damaged: " + result);
    }

    private static void Migrate(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        var version = Convert.ToInt32(Command(connection, "PRAGMA user_version").ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
            throw new InvalidOperationException("The library was created by a newer version of the application. Update the application to open it.");
        if (version < 1)
        {
            Execute(connection, """
                CREATE TABLE songs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    path TEXT NOT NULL,
                    path_key TEXT NOT NULL UNIQUE,
                    file_id TEXT NOT NULL DEFAULT '',
                    size INTEGER NOT NULL,
                    modified_utc INTEGER NOT NULL,
                    created_utc INTEGER NOT NULL,
                    sha256 TEXT,
                    bpm REAL,
                    read_error TEXT,
                    status INTEGER NOT NULL DEFAULT 0,
                    note TEXT NOT NULL DEFAULT '',
                    missing_since_utc INTEGER
                );
                CREATE TABLE tags (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    name_key TEXT NOT NULL UNIQUE,
                    color INTEGER NOT NULL
                );
                CREATE TABLE song_tags (
                    song_id INTEGER NOT NULL REFERENCES songs(id) ON DELETE CASCADE,
                    tag_id INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
                    PRIMARY KEY (song_id, tag_id)
                ) WITHOUT ROWID;
                CREATE INDEX song_tags_by_tag ON song_tags(tag_id);
                CREATE TABLE match_candidates (
                    song_id INTEGER NOT NULL REFERENCES songs(id) ON DELETE CASCADE,
                    missing_song_id INTEGER NOT NULL REFERENCES songs(id) ON DELETE CASCADE,
                    PRIMARY KEY (song_id, missing_song_id)
                ) WITHOUT ROWID;
                """);
        }
        if (version < 2)
            Execute(connection, """
                CREATE TABLE render_jobs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    song_id INTEGER NOT NULL REFERENCES songs(id) ON DELETE CASCADE,
                    replace_wav INTEGER NOT NULL,
                    state INTEGER NOT NULL,
                    message TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX render_jobs_by_song ON render_jobs(song_id);
                """);
        if (version < 3)
        {
            // Ids are never used twice, so an undo cannot give a song a newer status.
            Execute(connection, """
                CREATE TABLE statuses (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    name_key TEXT NOT NULL UNIQUE,
                    color INTEGER NOT NULL,
                    position INTEGER NOT NULL
                );
                """);
            foreach (var status in SongStatus.Defaults)
                Execute(connection, "INSERT INTO statuses (id, name, name_key, color, position) VALUES ($id, $name, $key, $color, $id)",
                    ("$id", status.Id), ("$name", status.Name), ("$key", TagKey(status.Name)), ("$color", status.Color));
        }
        if (version < 4)
        {
            Execute(connection, "ALTER TABLE songs ADD COLUMN position INTEGER NOT NULL DEFAULT 0; ALTER TABLE songs ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0");
            // The manual order starts in the order of the names.
            var songs = new List<(long Id, string Name)>();
            using (var reader = Command(connection, "SELECT id, path FROM songs").ExecuteReader())
                while (reader.Read()) songs.Add((reader.GetInt64(0), SongName(reader.GetString(1))));
            SetPositions(connection, songs.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => s.Id), 0);
        }
        if (version < SchemaVersion) Execute(connection, $"PRAGMA user_version={SchemaVersion}");
        transaction.Commit();
    }

    // Songs

    /// <summary>SQLite only folds ASCII case, so a key folded by .NET is stored next to the path.</summary>
    public static string PathKey(string path) => path.ToUpperInvariant();

    private static string SongName(string path) => Path.GetFileNameWithoutExtension(path);

    public List<Song> GetSongs()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var tags = new Dictionary<long, List<long>>();
        using (var reader = Command(connection, "SELECT song_id, tag_id FROM song_tags").ExecuteReader())
            while (reader.Read())
            {
                if (!tags.TryGetValue(reader.GetInt64(0), out var list)) tags[reader.GetInt64(0)] = list = [];
                list.Add(reader.GetInt64(1));
            }
        var songs = new List<Song>();
        using (var reader = Command(connection, """
            SELECT id, path, file_id, size, modified_utc, created_utc, sha256, bpm, read_error, status, note, missing_since_utc, position, pinned FROM songs
            """).ExecuteReader())
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                songs.Add(new Song
                {
                    Id = id,
                    Path = reader.GetString(1),
                    FileId = reader.GetString(2),
                    Size = reader.GetInt64(3),
                    ModifiedUtc = Utc(reader.GetInt64(4)),
                    CreatedUtc = Utc(reader.GetInt64(5)),
                    Sha256 = reader.IsDBNull(6) ? null : reader.GetString(6),
                    Bpm = reader.IsDBNull(7) ? null : reader.GetDouble(7),
                    ReadError = reader.IsDBNull(8) ? null : reader.GetString(8),
                    Status = reader.GetInt32(9),
                    Note = reader.GetString(10),
                    MissingSinceUtc = reader.IsDBNull(11) ? null : Utc(reader.GetInt64(11)),
                    Position = reader.GetInt64(12),
                    IsPinned = reader.GetBoolean(13),
                    TagIds = tags.TryGetValue(id, out var list) ? list : [],
                });
            }
        return songs;
    }

    /// <summary>Applies the result of a scan in one transaction. User data (status, place, tags, note) is never touched here.</summary>
    public void ApplyScan(IReadOnlyCollection<Song> updated, IReadOnlyCollection<Song> added, IReadOnlyDictionary<string, IReadOnlyList<long>> candidatesByPath)
    {
        if (updated.Count == 0 && added.Count == 0) return;
        InTransaction(connection =>
        {
            // Records may exchange paths, so the unique keys are released first.
            foreach (var song in updated)
                Execute(connection, "UPDATE songs SET path_key = '*' || id WHERE id = $id", ("$id", song.Id));
            foreach (var song in updated)
            {
                Execute(connection, """
                    UPDATE songs SET path=$path, path_key=$key, file_id=$file, size=$size, modified_utc=$modified,
                        created_utc=$created, sha256=$sha, bpm=$bpm, read_error=$error, missing_since_utc=$missing
                    WHERE id=$id
                    """, [("$id", song.Id), .. SongParameters(song)]);
                if (!song.IsMissing)
                    Execute(connection, "DELETE FROM match_candidates WHERE missing_song_id=$id", ("$id", song.Id));
            }
            // New songs are placed at the top, several of them in the order of their names.
            var positions = added.OrderBy(s => SongName(s.Path), StringComparer.CurrentCultureIgnoreCase).Zip(Top(connection, added.Count)).ToDictionary(p => p.First, p => p.Second);
            foreach (var song in added)
            {
                Execute(connection, """
                    INSERT INTO songs (path, path_key, file_id, size, modified_utc, created_utc, sha256, bpm, read_error, missing_since_utc, position)
                    VALUES ($path, $key, $file, $size, $modified, $created, $sha, $bpm, $error, $missing, $position)
                    ON CONFLICT (path_key) DO NOTHING
                    """, [.. SongParameters(song), ("$position", positions[song])]);
                if (!candidatesByPath.TryGetValue(song.Path, out var candidates)) continue;
                foreach (var missing in candidates)
                    Execute(connection, """
                        INSERT OR IGNORE INTO match_candidates (song_id, missing_song_id)
                        SELECT id, $missing FROM songs WHERE path_key=$key
                        """, ("$missing", missing), ("$key", PathKey(song.Path)));
            }
        });
    }

    private static (string, object?)[] SongParameters(Song song) =>
    [
        // A missing song keeps its last path for display, but another file may use that path now.
        ("$path", song.Path), ("$key", song.IsMissing ? "*" + song.Id : PathKey(song.Path)), ("$file", song.FileId), ("$size", song.Size),
        ("$modified", song.ModifiedUtc.Ticks), ("$created", song.CreatedUtc.Ticks), ("$sha", song.Sha256),
        ("$bpm", song.Bpm), ("$error", song.ReadError), ("$missing", song.MissingSinceUtc?.Ticks),
    ];

    /// <summary>Stores what was read from the file, unless the file changed again in the meantime.</summary>
    public void SetContentInfo(Song read, string? sha256, double? bpm, string? readError) => InTransaction(connection =>
        Execute(connection, """
            UPDATE songs SET sha256=$sha, bpm=$bpm, read_error=$error
            WHERE id=$id AND size=$size AND modified_utc=$modified
            """, ("$sha", sha256), ("$bpm", bpm), ("$error", readError), ("$id", read.Id), ("$size", read.Size), ("$modified", read.ModifiedUtc.Ticks)));

    // Status and place on the board. The changes return the earlier places, to undo them.

    /// <summary>Songs that get another status go to the top of its column. Statuses that no longer exist are skipped.</summary>
    public IReadOnlyList<SongPlace> SetStatus(IReadOnlyDictionary<long, int> statuses)
    {
        List<SongPlace> before = [];
        InTransaction(connection =>
        {
            before = GetPlaces(connection).Where(p => statuses.TryGetValue(p.Id, out var status) && status != p.Status).ToList();
            foreach (var (place, position) in before.Zip(Top(connection, before.Count)))
                Execute(connection, "UPDATE songs SET status=$status, position=$position WHERE id=$id AND EXISTS (SELECT 1 FROM statuses WHERE id=$status)",
                    ("$status", statuses[place.Id]), ("$position", position), ("$id", place.Id));
        });
        return before;
    }

    /// <summary>
    /// Gives songs a status and puts them, in the given order, before or after another song in the manual order of that
    /// column. Without that song they go to the top.
    /// </summary>
    public IReadOnlyList<SongPlace> PlaceSongs(IReadOnlyList<long> ids, int status, long? neighbor, bool after)
    {
        List<SongPlace> before = [];
        InTransaction(connection =>
        {
            if (Command(connection, "SELECT 1 FROM statuses WHERE id=$id", ("$id", status)).ExecuteScalar() is null) return;
            var moved = ids.ToHashSet();
            before = GetPlaces(connection).Where(p => p.Status == status || moved.Contains(p.Id)).ToList();
            var column = before.Where(p => !moved.Contains(p.Id)).Select(p => p.Id).ToList();
            var index = neighbor is { } id ? column.IndexOf(id) : -1;
            column.InsertRange(index < 0 ? 0 : after ? index + 1 : index, ids);
            foreach (var song in ids) Execute(connection, "UPDATE songs SET status=$status WHERE id=$id", ("$status", status), ("$id", song));
            SetPositions(connection, column, 0);
        });
        return before;
    }

    public IReadOnlyList<SongPlace> SetPinned(IReadOnlyCollection<long> ids, bool pinned)
    {
        List<SongPlace> before = [];
        InTransaction(connection =>
        {
            before = GetPlaces(connection).Where(p => ids.Contains(p.Id) && p.IsPinned != pinned).ToList();
            foreach (var place in before) Execute(connection, "UPDATE songs SET pinned=$pinned WHERE id=$id", ("$pinned", pinned), ("$id", place.Id));
        });
        return before;
    }

    /// <summary>Statuses that no longer exist are skipped.</summary>
    public void RestorePlaces(IReadOnlyList<SongPlace> places) => InTransaction(connection =>
    {
        foreach (var place in places)
            Execute(connection, "UPDATE songs SET status=$status, position=$position, pinned=$pinned WHERE id=$id AND EXISTS (SELECT 1 FROM statuses WHERE id=$status)",
                ("$status", place.Status), ("$position", place.Position), ("$pinned", place.IsPinned), ("$id", place.Id));
    });

    /// <summary>In the manual order.</summary>
    private static List<SongPlace> GetPlaces(SqliteConnection connection)
    {
        using var reader = Command(connection, "SELECT id, status, position, pinned FROM songs ORDER BY position, id").ExecuteReader();
        var result = new List<SongPlace>();
        while (reader.Read()) result.Add(new SongPlace(reader.GetInt64(0), reader.GetInt32(1), reader.GetInt64(2), reader.GetBoolean(3)));
        return result;
    }

    /// <summary>Positions above all songs.</summary>
    private static IEnumerable<long> Top(SqliteConnection connection, int count)
    {
        var first = (long)Command(connection, "SELECT COALESCE(MIN(position), 0) FROM songs").ExecuteScalar()!;
        return Enumerable.Range(0, count).Select(i => first - count + i);
    }

    private static void SetPositions(SqliteConnection connection, IEnumerable<long> ids, long position)
    {
        foreach (var id in ids) Execute(connection, "UPDATE songs SET position=$position WHERE id=$id", ("$position", position++), ("$id", id));
    }

    public void SetNote(long id, string note) => InTransaction(connection =>
        Execute(connection, "UPDATE songs SET note=$note WHERE id=$id", ("$note", note), ("$id", id)));

    public void DeleteMissingSongs(IEnumerable<long> ids) => InTransaction(connection =>
    {
        foreach (var id in ids)
            Execute(connection, "DELETE FROM songs WHERE id=$id AND missing_since_utc IS NOT NULL", ("$id", id));
        RemoveUnusedTags(connection);
    });

    // Matches

    public List<MatchCandidate> GetMatchCandidates()
    {
        using var connection = Open();
        using var reader = Command(connection, "SELECT song_id, missing_song_id FROM match_candidates").ExecuteReader();
        var result = new List<MatchCandidate>();
        while (reader.Read()) result.Add(new MatchCandidate(reader.GetInt64(0), reader.GetInt64(1)));
        return result;
    }

    /// <summary>
    /// The user decided what the song at a new path is. With a missing song: that record takes over the file and
    /// receives the tags already given to the new record. Without: the new record stays a new song.
    /// </summary>
    public void ResolveMatch(long songId, long? missingSongId) => InTransaction(connection =>
    {
        if (missingSongId is { } missing)
        {
            Execute(connection, "INSERT OR IGNORE INTO song_tags (song_id, tag_id) SELECT $missing, tag_id FROM song_tags WHERE song_id=$id",
                ("$missing", missing), ("$id", songId));
            Execute(connection, """
                UPDATE songs SET
                    path=n.path, file_id=n.file_id, size=n.size, modified_utc=n.modified_utc, created_utc=n.created_utc,
                    sha256=n.sha256, bpm=n.bpm, read_error=n.read_error, missing_since_utc=n.missing_since_utc, path_key='*' || songs.id,
                    status=CASE WHEN n.status<>0 THEN n.status ELSE songs.status END,
                    position=CASE WHEN n.status<>0 THEN n.position ELSE songs.position END, pinned=MAX(n.pinned, songs.pinned),
                    note=CASE WHEN n.note='' THEN songs.note WHEN songs.note='' THEN n.note ELSE songs.note || char(10) || n.note END
                FROM (SELECT * FROM songs WHERE id=$id) AS n
                WHERE songs.id=$missing
                """, ("$missing", missing), ("$id", songId));
            var path = (string)Command(connection, "SELECT path FROM songs WHERE id=$id", ("$id", songId)).ExecuteScalar()!;
            Execute(connection, "DELETE FROM songs WHERE id=$id", ("$id", songId));
            Execute(connection, "UPDATE songs SET path_key=$key WHERE id=$id", ("$key", PathKey(path)), ("$id", missing));
            Execute(connection, "DELETE FROM match_candidates WHERE missing_song_id=$id", ("$id", missing));
        }
        Execute(connection, "DELETE FROM match_candidates WHERE song_id=$id", ("$id", songId));
    });

    // Statuses

    /// <summary>In the order of the columns.</summary>
    public List<SongStatus> GetStatuses()
    {
        using var connection = Open();
        using var reader = Command(connection, "SELECT id, name, color FROM statuses ORDER BY position, id").ExecuteReader();
        var result = new List<SongStatus>();
        while (reader.Read()) result.Add(new SongStatus(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2)));
        return result;
    }

    /// <summary>Adds a status after the others. Returns null when the name is already used or there are too many.</summary>
    public int? AddStatus(string name, int color)
    {
        var clean = CleanTagName(name);
        if (clean.Length == 0) throw new ArgumentException("Enter a status name.", nameof(name));
        int? id = null;
        InTransaction(connection =>
        {
            id = (int?)(Command(connection, """
                INSERT INTO statuses (name, name_key, color, position)
                SELECT $name, $key, $color, MAX(position) + 1 FROM statuses HAVING COUNT(*) < $max
                ON CONFLICT (name_key) DO NOTHING
                RETURNING id
                """, ("$name", clean), ("$key", TagKey(clean)), ("$color", color), ("$max", MaxStatuses)).ExecuteScalar() as long?);
        });
        return id;
    }

    /// <summary>Returns false when another status has the name; nothing is changed then.</summary>
    public bool RenameStatus(int id, string name)
    {
        var clean = CleanTagName(name);
        if (clean.Length == 0) throw new ArgumentException("Enter a status name.", nameof(name));
        var free = false;
        InTransaction(connection =>
        {
            free = Command(connection, "SELECT 1 FROM statuses WHERE name_key=$key AND id<>$id", ("$key", TagKey(clean)), ("$id", id)).ExecuteScalar() is null;
            if (free) Execute(connection, "UPDATE statuses SET name=$name, name_key=$key WHERE id=$id", ("$name", clean), ("$key", TagKey(clean)), ("$id", id));
        });
        return free;
    }

    public void SetStatusColor(int id, int color) => InTransaction(connection =>
        Execute(connection, "UPDATE statuses SET color=$color WHERE id=$id", ("$color", color), ("$id", id)));

    /// <summary>Exchanges a status with the one before (-1) or after it (1).</summary>
    public void MoveStatus(int id, int direction) => InTransaction(connection =>
    {
        var order = new List<int>();
        using (var reader = Command(connection, "SELECT id FROM statuses ORDER BY position, id").ExecuteReader())
            while (reader.Read()) order.Add(reader.GetInt32(0));
        var from = order.IndexOf(id);
        var to = from + direction;
        if (from < 0 || to < 0 || to >= order.Count) return;
        (order[from], order[to]) = (order[to], order[from]);
        for (var i = 0; i < order.Count; i++) Execute(connection, "UPDATE statuses SET position=$position WHERE id=$id", ("$position", i), ("$id", order[i]));
    });

    /// <summary>Deletes a status and puts its songs at the top of another one. Nothing happens when that one does not exist.</summary>
    public void DeleteStatus(int id, int targetId) => InTransaction(connection =>
    {
        if (id == SongStatus.ToSort || id == targetId || Command(connection, "SELECT 1 FROM statuses WHERE id=$id", ("$id", targetId)).ExecuteScalar() is null) return;
        Execute(connection, """
            UPDATE songs SET status=$target, position=position - (SELECT MAX(position) FROM songs WHERE status=$id) + (SELECT MIN(position) FROM songs) - 1
            WHERE status=$id
            """, ("$target", targetId), ("$id", id));
        Execute(connection, "DELETE FROM statuses WHERE id=$id", ("$id", id));
    });

    // Tags

    /// <summary>Trims the name and collapses inner white space.</summary>
    public static string CleanTagName(string name) =>
        string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string TagKey(string name) => CleanTagName(name).ToUpperInvariant();

    public List<Tag> GetTags()
    {
        using var connection = Open();
        using var reader = Command(connection, "SELECT id, name, color FROM tags").ExecuteReader();
        var result = new List<Tag>();
        while (reader.Read()) result.Add(new Tag(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2)));
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    /// <summary>Returns the id of the tag, creating it if no tag has the same name apart from case and spaces.</summary>
    public long GetOrCreateTag(string name)
    {
        var clean = CleanTagName(name);
        if (clean.Length == 0) throw new ArgumentException("Enter a tag name.", nameof(name));
        long id = 0;
        InTransaction(connection =>
        {
            Execute(connection, """
                INSERT INTO tags (name, name_key, color) VALUES ($name, $key, (SELECT COUNT(*) FROM tags) % $palette)
                ON CONFLICT (name_key) DO NOTHING
                """, ("$name", clean), ("$key", TagKey(clean)), ("$palette", PaletteSize));
            id = (long)Command(connection, "SELECT id FROM tags WHERE name_key=$key", ("$key", TagKey(clean))).ExecuteScalar()!;
        });
        return id;
    }

    /// <summary>
    /// Replaces the tags of each song, then removes the tags that no song uses anymore and returns them. Tags that no
    /// longer exist are skipped, except those in <paramref name="removedEarlier"/>: they are created again.
    /// </summary>
    public IReadOnlyList<Tag> SetSongTags(IReadOnlyDictionary<long, IReadOnlyList<long>> tagsBySong, IReadOnlyDictionary<long, Tag>? removedEarlier = null)
    {
        IReadOnlyList<Tag> removed = [];
        InTransaction(connection =>
        {
            if (removedEarlier is not null) tagsBySong = RestoreTags(connection, tagsBySong, removedEarlier);
            ReplaceSongTags(connection, tagsBySong);
            removed = RemoveUnusedTags(connection);
        });
        return removed;
    }

    /// <summary>Adds one tag to songs or removes it. Returns the tags that no song uses anymore, which are deleted.</summary>
    public IReadOnlyList<Tag> ChangeSongTag(IEnumerable<long> songIds, long tagId, bool add)
    {
        IReadOnlyList<Tag> removed = [];
        InTransaction(connection =>
        {
            foreach (var id in songIds)
                Execute(connection, add
                    ? "INSERT OR IGNORE INTO song_tags (song_id, tag_id) SELECT songs.id, tags.id FROM songs, tags WHERE songs.id=$song AND tags.id=$tag"
                    : "DELETE FROM song_tags WHERE song_id=$song AND tag_id=$tag", ("$song", id), ("$tag", tagId));
            removed = RemoveUnusedTags(connection);
        });
        return removed;
    }

    /// <summary>Returns the same tags by song, with new ids where a tag of the same name was created in the meantime.</summary>
    private static Dictionary<long, IReadOnlyList<long>> RestoreTags(SqliteConnection connection, IReadOnlyDictionary<long, IReadOnlyList<long>> tagsBySong, IReadOnlyDictionary<long, Tag> removedEarlier)
    {
        var ids = new Dictionary<long, long>();
        foreach (var id in tagsBySong.Values.SelectMany(t => t).Distinct())
        {
            ids[id] = id;
            if (!removedEarlier.TryGetValue(id, out var tag) || Command(connection, "SELECT 1 FROM tags WHERE id=$id", ("$id", id)).ExecuteScalar() is not null) continue;
            Execute(connection, "INSERT INTO tags (id, name, name_key, color) VALUES ($id, $name, $key, $color) ON CONFLICT DO NOTHING",
                ("$id", id), ("$name", tag.Name), ("$key", TagKey(tag.Name)), ("$color", tag.Color));
            ids[id] = (long)Command(connection, "SELECT id FROM tags WHERE name_key=$key", ("$key", TagKey(tag.Name))).ExecuteScalar()!;
        }
        return tagsBySong.ToDictionary(p => p.Key, p => (IReadOnlyList<long>)[.. p.Value.Select(t => ids[t]).Distinct()]);
    }

    /// <summary>Missing songs and songs of another music folder still count, so their tags stay.</summary>
    private static List<Tag> RemoveUnusedTags(SqliteConnection connection)
    {
        using var reader = Command(connection, "DELETE FROM tags WHERE NOT EXISTS (SELECT 1 FROM song_tags WHERE tag_id=tags.id) RETURNING id, name, color").ExecuteReader();
        var removed = new List<Tag>();
        while (reader.Read()) removed.Add(new Tag(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2)));
        return removed;
    }

    private static void ReplaceSongTags(SqliteConnection connection, IReadOnlyDictionary<long, IReadOnlyList<long>> tagsBySong)
    {
        foreach (var (songId, tagIds) in tagsBySong)
        {
            Execute(connection, "DELETE FROM song_tags WHERE song_id=$id", ("$id", songId));
            foreach (var tagId in tagIds)
                Execute(connection, """
                    INSERT OR IGNORE INTO song_tags (song_id, tag_id)
                    SELECT songs.id, tags.id FROM songs, tags WHERE songs.id=$song AND tags.id=$tag
                    """, ("$song", songId), ("$tag", tagId));
        }
    }

    /// <summary>Renames a tag. Returns the id of the other tag when the name is already used; nothing is changed then.</summary>
    public long? RenameTag(long id, string name)
    {
        var clean = CleanTagName(name);
        if (clean.Length == 0) throw new ArgumentException("Enter a tag name.", nameof(name));
        long? conflict = null;
        InTransaction(connection =>
        {
            conflict = Command(connection, "SELECT id FROM tags WHERE name_key=$key AND id<>$id",
                ("$key", TagKey(clean)), ("$id", id)).ExecuteScalar() as long?;
            if (conflict is null)
                Execute(connection, "UPDATE tags SET name=$name, name_key=$key WHERE id=$id",
                    ("$name", clean), ("$key", TagKey(clean)), ("$id", id));
        });
        return conflict;
    }

    public void MergeTags(long sourceId, long targetId)
    {
        if (sourceId == targetId) return;
        InTransaction(connection =>
        {
            Execute(connection, "INSERT OR IGNORE INTO song_tags (song_id, tag_id) SELECT song_id, $target FROM song_tags WHERE tag_id=$source",
                ("$target", targetId), ("$source", sourceId));
            Execute(connection, "DELETE FROM tags WHERE id=$source", ("$source", sourceId));
        });
    }

    public void DeleteTag(long id) => InTransaction(connection => Execute(connection, "DELETE FROM tags WHERE id=$id", ("$id", id)));

    public void SetTagColor(long id, int color) => InTransaction(connection =>
        Execute(connection, "UPDATE tags SET color=$color WHERE id=$id", ("$color", color), ("$id", id)));

    // WAV generation

    public List<RenderJob> GetRenderJobs()
    {
        using var connection = Open();
        using var reader = Command(connection, "SELECT id, song_id, replace_wav, state, message FROM render_jobs ORDER BY id").ExecuteReader();
        var result = new List<RenderJob>();
        while (reader.Read())
            result.Add(new RenderJob(reader.GetInt64(0), reader.GetInt64(1), reader.GetBoolean(2)) { State = (RenderState)reader.GetInt32(3), Message = reader.GetString(4) });
        return result;
    }

    /// <summary>Adds waiting jobs. Songs that no longer exist are skipped.</summary>
    public void AddRenderJobs(IEnumerable<long> songIds, bool replace) => InTransaction(connection =>
    {
        foreach (var id in songIds)
            Execute(connection, "INSERT INTO render_jobs (song_id, replace_wav, state) SELECT id, $replace, $state FROM songs WHERE id=$id",
                ("$replace", replace), ("$state", (int)RenderState.Waiting), ("$id", id));
    });

    public void SaveRenderJobs(IEnumerable<RenderJob> jobs) => InTransaction(connection =>
    {
        foreach (var job in jobs)
            Execute(connection, "UPDATE render_jobs SET state=$state, message=$message WHERE id=$id",
                ("$state", (int)job.State), ("$message", job.Message), ("$id", job.Id));
    });

    public void DeleteRenderJobs(IEnumerable<long> ids) => InTransaction(connection =>
    {
        foreach (var id in ids) Execute(connection, "DELETE FROM render_jobs WHERE id=$id", ("$id", id));
    });

    // Backup

    /// <summary>Makes a consistent copy at most once per day and keeps the ten most recent copies.</summary>
    public void BackupIfDue(string folder, DateTime today, int keep = 10)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"library-{today:yyyy-MM-dd}.db");
        if (!File.Exists(target))
        {
            var temp = target + ".tmp";
            File.Delete(temp);
            using (var source = Open())
            using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
            {
                copy.Open();
                source.BackupDatabase(copy);
                Execute(copy, "PRAGMA journal_mode=DELETE");
            }
            File.Move(temp, target);
        }
        foreach (var old in Directory.GetFiles(folder, "library-????-??-??.db").OrderDescending(StringComparer.Ordinal).Skip(keep))
            File.Delete(old);
    }

    // Helpers

    private static DateTime Utc(long ticks) => new(ticks, DateTimeKind.Utc);

    private void InTransaction(Action<SqliteConnection> action)
    {
        using var connection = Open();
        // An immediate transaction takes the write lock up front, so concurrent writers wait instead of failing.
        using var transaction = connection.BeginTransaction(deferred: false);
        action(connection);
        transaction.Commit();
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static int Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }
}
