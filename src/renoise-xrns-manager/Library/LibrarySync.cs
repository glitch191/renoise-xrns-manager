using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Library;

/// <summary>One complete pass: scan the folder, compare with the database, store the differences.</summary>
public static class LibrarySync
{
    public static (ScanResult Scan, ReconcileResult Changes) Run(Database database, LibraryScope scope, Func<Song, bool> confirmMissing)
    {
        // The application and commands started from the Explorer menu must not interpret the same rename twice.
        using var mutex = new Mutex(false, @"Local\" + LockName(database.FilePath));
        try { mutex.WaitOne(); } catch (AbandonedMutexException) { }
        try
        {
            var scan = FolderScanner.Scan(scope);
            // An unavailable folder says nothing about its songs.
            if (!scan.RootExists) return (scan, new ReconcileResult());

            var ids = new Dictionary<string, string>();
            var hashes = new Dictionary<string, string?>();
            var reconciler = new Reconciler(
                path => ids.TryGetValue(path, out var id) ? id : ids[path] = SongFile.GetFileId(path),
                path => hashes.TryGetValue(path, out var hash) ? hash : hashes[path] = SongFile.TryHash(path),
                File.Exists, confirmMissing, DateTime.UtcNow);
            var changes = reconciler.Run(database.GetSongs(), scan.Songs, scope, scan.UnreadableFolders);
            database.ApplyScan(changes.Updated, changes.Added, changes.Candidates);
            return (scan, changes);
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static string LockName(string file) =>
        AppPaths.AppName + "-sync-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant())))[..16];
}
