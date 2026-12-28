using System.Diagnostics;
using System.IO.Compression;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

namespace RenoiseXrnsManager.Tests;

/// <summary>A temporary music folder with generated songs, and a separate data folder.</summary>
public sealed class TestLibrary : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "xrns-manager-tests", Guid.NewGuid().ToString("N"));

    public TestLibrary()
    {
        Music = Directory.CreateDirectory(Path.Combine(_base, "Music")).FullName;
        Paths = new AppPaths(Path.Combine(_base, "Data"));
        Database = new Database(Paths.DatabaseFile);
        Scope = new LibraryScope(Music, ["User Library"]);
    }

    public string Music { get; }
    public AppPaths Paths { get; }
    public Database Database { get; }
    public LibraryScope Scope { get; }

    public string File(string relative) => Path.Combine(Music, relative);

    public string AddSong(string relative, double bpm = 120, string content = "")
    {
        var path = File(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteSong(path, bpm, content.Length == 0 ? relative : content);
        return path;
    }

    public static void WriteSong(string path, double bpm, string content)
    {
        using var stream = new FileStream(path, FileMode.Create);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("Song.xml");
        entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(FormattableString.Invariant($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <RenoiseSong doc_version="67"><GlobalSongData><BeatsPerMin>{bpm}</BeatsPerMin><SongName>{content}</SongName></GlobalSongData></RenoiseSong>
            """));
    }

    public string AddWav(string relative, DateTime? modifiedUtc = null)
    {
        var path = File(relative);
        System.IO.File.WriteAllBytes(path, new byte[64]);
        if (modifiedUtc is { } time) System.IO.File.SetLastWriteTimeUtc(path, time);
        return path;
    }

    /// <summary>One scan as done at launch, including reading the content.</summary>
    public (ScanResult Scan, ReconcileResult Changes) Sync()
    {
        var result = LibrarySync.Run(Database, Scope, _ => true);
        foreach (var song in Database.GetSongs().Where(s => s.Sha256 is null && !s.IsMissing))
        {
            var content = SongFile.Read(song.Path);
            Database.SetContentInfo(song, content.Sha256, content.Bpm, content.Error);
        }
        return result;
    }

    public Song Song(string relative) => Database.GetSongs().Single(s => !s.IsMissing && s.Path == File(relative));

    /// <summary>Gives a song a status, a tag and a note, to check later that they followed the file.</summary>
    public long Mark(string relative, string tag = "Test")
    {
        var song = Song(relative);
        Database.SetStatus(new Dictionary<long, SongStatus> { [song.Id] = SongStatus.Potential });
        Database.SetSongTags(new Dictionary<long, IReadOnlyList<long>> { [song.Id] = [Database.GetOrCreateTag(tag)] });
        Database.SetNote(song.Id, "Note of " + relative);
        return song.Id;
    }

    public void AssertMarked(long id, string relative, string original)
    {
        var song = Song(relative);
        Assert.Equal(id, song.Id);
        Assert.Equal(SongStatus.Potential, song.Status);
        Assert.Single(song.TagIds);
        Assert.Equal("Note of " + original, song.Note);
    }

    public static async Task<TimeSpan> WaitUntil(Func<bool> condition, double seconds = 3)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed.TotalSeconds < seconds, $"The change did not appear within {seconds} seconds.");
            await Task.Delay(20);
        }
        return watch.Elapsed;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_base, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
