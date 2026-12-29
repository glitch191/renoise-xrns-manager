using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Library;

public sealed class ReconcileResult
{
    public List<Song> Updated { get; } = [];
    public List<Song> Added { get; } = [];
    /// <summary>New path to the missing songs it may continue. The user has to choose.</summary>
    public Dictionary<string, IReadOnlyList<long>> Candidates { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Songs whose file is gone but not yet confirmed as missing.</summary>
    public List<Song> Unconfirmed { get; } = [];
}

/// <summary>
/// Decides which stored song each file on disk belongs to:
/// 1. Same path: same song, even if Renoise replaced the file. The exception is a file whose NTFS id and
///    content both belong to another song that has left its own path (chain of renames).
/// 2. New path with the NTFS id of a song that has left its path, confirmed by a second sign: same song.
/// 3. New path with the content of exactly one such song: same song. Several: the user chooses.
/// 4. Same file name in another folder with other content: the user chooses.
/// 5. Otherwise it is a new song. A copy is always new because the original is still at its path.
/// </summary>
public sealed class Reconciler(
    Func<string, string> getFileId,
    Func<string, string?> getHash,
    Func<string, bool> fileExists,
    Func<Song, bool> confirmMissing,
    DateTime nowUtc)
{
    public ReconcileResult Run(IReadOnlyList<Song> songs, IReadOnlyList<DiskFile> disk, LibraryScope scope, IReadOnlyList<string> unreadableFolders)
    {
        var result = new ReconcileResult();
        var byPath = new Dictionary<string, Song>();
        foreach (var song in songs.OrderByDescending(s => s.IsMissing).ThenBy(s => s.MissingSinceUtc))
            byPath[Database.PathKey(song.Path)] = song; // present songs, then the most recently lost ones, win

        var matched = new HashSet<long>();
        var changed = new List<(DiskFile File, Song Song)>();
        var unchanged = new List<(DiskFile File, Song Song)>();
        var fresh = new List<DiskFile>();
        foreach (var file in disk)
        {
            if (!byPath.TryGetValue(Database.PathKey(file.Path), out var song)) { fresh.Add(file); continue; }
            matched.Add(song.Id);
            if (song.IsMissing || !SameStamp(song, file)) { changed.Add((file, song)); continue; }
            unchanged.Add((file, song));
            if (song.Path != file.Path) result.Updated.Add(song with { Path = file.Path }); // only the case changed
        }

        if (changed.Count == 0 && fresh.Count == 0 && songs.All(s => matched.Contains(s.Id) || s.IsMissing)) return result;

        // A folder that cannot be read says nothing about its songs. A copy found elsewhere must not take their data.
        bool IsHidden(Song song) => unreadableFolders.Any(f => LibraryScope.IsUnder(song.Path, f));
        var gone = songs.Where(s => !matched.Contains(s.Id) && (s.IsMissing || (!IsHidden(s) && !fileExists(s.Path)))).ToList();
        // A file that looks unchanged can be another song with the same size and time, renamed to this path.
        foreach (var (file, song) in unchanged)
            if (gone.Any(g => g.Sha256 is not null && SameStamp(g, file)) && getFileId(file.Path) != song.FileId)
            {
                result.Updated.RemoveAll(u => u.Id == song.Id);
                changed.Add((file, song));
            }
        FollowRenameChains(changed, gone, result);
        foreach (var (file, song) in changed) result.Updated.Add(Moved(song, file, getFileId(file.Path)));
        MatchNewFiles(fresh, gone, result);

        foreach (var song in gone)
        {
            if (song.IsMissing || result.Updated.Any(u => u.Id == song.Id) || !scope.Contains(song.Path)) continue;
            if (confirmMissing(song)) result.Updated.Add(song with { MissingSinceUtc = nowUtc });
            else result.Unconfirmed.Add(song);
        }
        return result;
    }

    private void FollowRenameChains(List<(DiskFile File, Song Song)> changed, List<Song> gone, ReconcileResult result)
    {
        for (var progress = true; progress && gone.Count > 0;)
        {
            progress = false;
            for (var i = changed.Count - 1; i >= 0; i--)
            {
                var (file, song) = changed[i];
                var id = getFileId(file.Path);
                if (id.Length == 0 || id == song.FileId) continue;
                var owner = gone.FirstOrDefault(g => g.FileId == id && g.Sha256 is not null && g.Size == file.Size);
                if (owner is null || getHash(file.Path) != owner.Sha256) continue;
                result.Updated.Add(Moved(owner, file, id));
                gone.Remove(owner);
                changed.RemoveAt(i);
                // The song that was at this path has to leave it now. It may be found again elsewhere below.
                gone.Add(song.IsMissing ? song : song with { MissingSinceUtc = nowUtc });
                if (!song.IsMissing) result.Updated.Add(song with { MissingSinceUtc = nowUtc });
                progress = true;
            }
        }
    }

    private void MatchNewFiles(List<DiskFile> fresh, List<Song> gone, ReconcileResult result)
    {
        var remaining = new List<(DiskFile File, string Id)>();
        foreach (var file in fresh)
        {
            var id = getFileId(file.Path);
            var owner = id.Length == 0 ? null : gone.FirstOrDefault(g => g.FileId == id
                && (g.CreatedUtc == file.CreatedUtc || SameStamp(g, file) || (g.Sha256 is not null && getHash(file.Path) == g.Sha256)));
            if (owner is null) remaining.Add((file, id));
            else Follow(owner, file, id);
        }

        var hashes = remaining
            .Where(r => gone.Any(g => g.Size == r.File.Size && g.Sha256 is not null))
            .ToDictionary(r => r.File.Path, r => getHash(r.File.Path));
        foreach (var (file, id) in remaining)
        {
            var hash = hashes.GetValueOrDefault(file.Path);
            var sameContent = hash is null ? [] : gone.Where(g => g.Sha256 == hash).ToList();
            var twins = hash is null ? 0 : hashes.Values.Count(h => h == hash);
            if (sameContent.Count > 0 && ((sameContent.Count == 1 && twins == 1) || !sameContent.Any(HasUserData)))
            {
                Follow(sameContent[0], file, id);
                continue;
            }
            var candidates = sameContent.Count > 0
                ? sameContent
                : gone.Where(g => HasUserData(g) && SameName(g.Path, file.Path)).ToList();
            if (candidates.Count > 0) result.Candidates[file.Path] = candidates.Select(c => c.Id).ToList();
            result.Added.Add(new Song
            {
                Path = file.Path, FileId = id, Size = file.Size, ModifiedUtc = file.ModifiedUtc, CreatedUtc = file.CreatedUtc,
            });
        }

        void Follow(Song owner, DiskFile file, string id)
        {
            gone.Remove(owner);
            result.Updated.RemoveAll(u => u.Id == owner.Id);
            result.Updated.Add(Moved(owner, file, id));
        }
    }

    private static Song Moved(Song song, DiskFile file, string fileId) => song with
    {
        Path = file.Path,
        FileId = fileId,
        Size = file.Size,
        ModifiedUtc = file.ModifiedUtc,
        CreatedUtc = file.CreatedUtc,
        MissingSinceUtc = null,
        // The BPM stays visible until the new content has been read.
        Sha256 = SameStamp(song, file) ? song.Sha256 : null,
    };

    private static bool SameStamp(Song song, DiskFile file) => song.Size == file.Size && song.ModifiedUtc == file.ModifiedUtc;

    private static bool SameName(string a, string b) =>
        string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);

    private static bool HasUserData(Song song) => song.Status != SongStatus.ToSort || song.Note.Length > 0 || song.TagIds.Count > 0;
}
