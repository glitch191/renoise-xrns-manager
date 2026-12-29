using System.Diagnostics;
using System.Threading.Channels;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Library;

public enum WavState { None, Outdated, Ready }

public sealed record SongEntry(Song Song, DiskFile? Wav)
{
    public static readonly TimeSpan OutdatedTolerance = TimeSpan.FromMinutes(2);

    public WavState WavState => Wav is null ? WavState.None
        : Song.ModifiedUtc - Wav.ModifiedUtc > OutdatedTolerance ? WavState.Outdated
        : WavState.Ready;
}

/// <summary>Everything the interface shows, read at one moment.</summary>
public sealed record LibrarySnapshot(
    long Version,
    IReadOnlyList<string> Roots,
    IReadOnlyList<string> UnavailableRoots,
    IReadOnlyList<SongEntry> Songs,
    IReadOnlyList<Tag> Tags,
    IReadOnlyList<SongStatus> Statuses,
    IReadOnlyList<string> Folders,
    IReadOnlyList<MatchCandidate> Candidates,
    int PendingReads)
{
    /// <summary>False only when no music folder can be read.</summary>
    public bool IsAvailable => Roots.Count == 0 || UnavailableRoots.Count < Roots.Count;
}

/// <summary>
/// Keeps the database in line with the music folders. All work runs on background threads. Every batch of file
/// system events leads to one complete scan, which is fast and makes lost events harmless.
/// </summary>
public sealed class LibraryService : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan MaxDebounce = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan MissingDelay = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan FolderPoll = TimeSpan.FromSeconds(5);

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _publishGate = new();
    private readonly Dictionary<long, long> _goneSince = [];
    private readonly Dictionary<long, (int Attempts, long NextTry)> _retries = [];
    private readonly Dictionary<string, FileSystemWatcher> _watchers = [];
    private volatile LibraryScope? _scope;
    private volatile ScanResult? _scan;
    private volatile bool _scopeChanged = true;
    private long _version;
    private int _pendingReads;
    private Task _loop = Task.CompletedTask;
    private readonly Lock _updateGate = new();
    private Task _lastUpdate = Task.CompletedTask;
    private bool _disposed;

    public LibraryService(Database database) => Database = database;

    public Database Database { get; }

    /// <summary>Raised on a background thread.</summary>
    public event Action<LibrarySnapshot>? Changed;

    public void Start() => _loop = Task.Run(LoopAsync);

    public void SetScope(IReadOnlyCollection<string> roots, IEnumerable<string> exclusions)
    {
        _scope = roots.Count == 0 ? null : new LibraryScope(roots, exclusions);
        _scan = null;
        _scopeChanged = true;
        RequestScan();
    }

    public void RequestScan() => _requests.Writer.TryWrite(true);

    /// <summary>Runs a database change in the background, after the earlier ones, then publishes the new state.</summary>
    public Task<T> UpdateAsync<T>(Func<Database, T> change)
    {
        lock (_updateGate)
        {
            var update = _lastUpdate.ContinueWith(_ =>
            {
                var result = change(Database);
                Publish();
                return result;
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _lastUpdate = update;
            return update;
        }
    }

    public Task UpdateAsync(Action<Database> change) => UpdateAsync(db => { change(db); return true; });

    private async Task LoopAsync()
    {
        var token = _stop.Token;
        TimeSpan? next = null;
        var onlyWaitingForFolder = false;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var requested = await WaitForWorkAsync(next, token);
                // The other folders are watched, so nothing has to be scanned until a missing one returns.
                if (!requested && onlyWaitingForFolder && _scan?.UnavailableRoots.Any(Directory.Exists) == false) continue;
                onlyWaitingForFolder = false;
                if (_scope is not { } scope) { Publish(); next = null; continue; }
                if (_scopeChanged) { _scopeChanged = false; _goneSince.Clear(); _retries.Clear(); }
                EnsureWatchers(scope);
                next = Synchronize(scope);
                if (ReadContents(token) is { } retry && (next is null || retry < next)) next = retry;
                if (next is null && _scan?.UnavailableRoots.Count > 0) (next, onlyWaitingForFolder) = (FolderPoll, true);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                Log.Error("Updating the library", e);
                next = TimeSpan.FromSeconds(5);
            }
        }
    }

    /// <summary>Returns false after a timed wait without a request.</summary>
    private async Task<bool> WaitForWorkAsync(TimeSpan? next, CancellationToken token)
    {
        if (!await WaitForRequestAsync(next ?? Timeout.InfiniteTimeSpan, token)) return false; // timed retry
        // Group events that arrive close together.
        var watch = Stopwatch.StartNew();
        while (_scan is not null && watch.Elapsed < MaxDebounce && await WaitForRequestAsync(Quiet, token)) { }
        return true;
    }

    private async Task<bool> WaitForRequestAsync(TimeSpan timeout, CancellationToken token)
    {
        if (_requests.Reader.TryRead(out _)) return true;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        try
        {
            await _requests.Reader.ReadAsync(limit.Token);
            return true;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }

    private TimeSpan? Synchronize(LibraryScope scope)
    {
        var firstScan = _scan is null;
        var now = Environment.TickCount64;
        var (scan, changes) = LibrarySync.Run(Database, scope, song =>
            firstScan || (_goneSince.TryGetValue(song.Id, out var since) && now - since >= MissingDelay.TotalMilliseconds));
        _scan = scan;

        var unconfirmed = changes.Unconfirmed.Select(s => s.Id).ToHashSet();
        foreach (var id in _goneSince.Keys.Where(id => !unconfirmed.Contains(id)).ToList()) _goneSince.Remove(id);
        foreach (var id in unconfirmed) _goneSince.TryAdd(id, now);
        Publish();

        return unconfirmed.Count > 0 ? MissingDelay + TimeSpan.FromMilliseconds(50) : null;
    }

    /// <summary>Reads BPM and content hash of new and changed songs. Returns when a locked file should be tried again.</summary>
    private TimeSpan? ReadContents(CancellationToken token)
    {
        var scope = _scope;
        var pending = Database.GetSongs().Where(s => s.Sha256 is null && !s.IsMissing && scope?.Contains(s.Path) == true).ToList();
        var known = pending.Select(s => s.Id).ToHashSet();
        foreach (var id in _retries.Keys.Where(id => !known.Contains(id)).ToList()) _retries.Remove(id);
        if (pending.Count == 0) { SetPendingReads(0); return null; }

        var lastPublish = Stopwatch.StartNew();
        var left = pending.Count;
        foreach (var song in pending)
        {
            token.ThrowIfCancellationRequested();
            if (_requests.Reader.TryPeek(out _)) return TimeSpan.Zero; // newer events first, then continue here
            _pendingReads = left--;
            if (_retries.TryGetValue(song.Id, out var retry) && Environment.TickCount64 < retry.NextTry) continue;
            try
            {
                var content = SongFile.Read(song.Path);
                Database.SetContentInfo(song, content.Sha256, content.Bpm, content.Error);
                _retries.Remove(song.Id);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { RequestScan(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                var attempts = retry.Attempts + 1;
                _retries[song.Id] = (attempts, Environment.TickCount64 + Math.Min(attempts, 10) * 1000);
                if (attempts == 3)
                    Database.SetContentInfo(song, null, song.Bpm, e is UnauthorizedAccessException
                        ? "Windows denies access to this file. Check its permissions."
                        : "The file is in use by another program. It is read as soon as it is released.");
            }
            if (lastPublish.ElapsedMilliseconds > 250) { Publish(); lastPublish.Restart(); }
        }
        SetPendingReads(0);
        if (_retries.Count == 0) return null;
        var wait = _retries.Values.Min(r => r.NextTry) - Environment.TickCount64;
        return TimeSpan.FromMilliseconds(Math.Max(wait, 50));
    }

    private void SetPendingReads(int count)
    {
        if (_pendingReads == count) return;
        _pendingReads = count;
        Publish();
    }

    private void Publish()
    {
        LibrarySnapshot snapshot;
        lock (_publishGate)
        {
            var scope = _scope;
            var scan = _scan;
            var songs = scope is null || scan is null ? [] : Database.GetSongs()
                .Where(s => scope.Contains(s.Path) && !scan.UnavailableRoots.Any(r => LibraryScope.IsUnder(s.Path, r)))
                .Select(s => new SongEntry(s, s.IsMissing ? null : scan.Wavs.GetValueOrDefault(Path.ChangeExtension(s.Path, ".wav"))))
                .ToList();
            snapshot = new LibrarySnapshot(++_version, scope?.Roots ?? [], scan?.UnavailableRoots ?? [], songs,
                Database.GetTags(), Database.GetStatuses(), scan?.Folders ?? [], Database.GetMatchCandidates(), _pendingReads);
        }
        Changed?.Invoke(snapshot);
    }

    private void EnsureWatchers(LibraryScope scope)
    {
        foreach (var (root, watcher) in _watchers.ToList())
        {
            if (scope.Roots.Contains(root) && watcher.EnableRaisingEvents && Directory.Exists(root)) continue;
            watcher.Dispose();
            _watchers.Remove(root);
        }
        foreach (var root in scope.Roots) if (!_watchers.ContainsKey(root) && Directory.Exists(root)) Watch(root);
    }

    private void Watch(string root)
    {
        try
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            watcher.Changed += (_, e) => { if (IsRelevant(e.FullPath)) RequestScan(); };
            // Other names can be folders that contain songs.
            watcher.Created += (_, _) => RequestScan();
            watcher.Deleted += (_, _) => RequestScan();
            watcher.Renamed += (_, _) => RequestScan();
            watcher.Error += (_, e) =>
            {
                Log.Write("File watching was interrupted, scanning again: " + e.GetException().Message);
                watcher.EnableRaisingEvents = false; // recreated by the next pass
                RequestScan();
            };
            watcher.EnableRaisingEvents = true;
            _watchers[root] = watcher;
        }
        catch (Exception e) when (e is IOException or ArgumentException) { Log.Error("Watching a music folder", e); }
    }

    private static bool IsRelevant(string path) =>
        path.EndsWith(".xrns", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Task last;
        lock (_updateGate) last = _lastUpdate;
        try { last.Wait(TimeSpan.FromSeconds(10)); } catch (AggregateException e) { Log.Error("Storing the last change", e); }
        _stop.Cancel();
        try { _loop.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        foreach (var watcher in _watchers.Values) watcher.Dispose();
        _stop.Dispose();
    }
}
