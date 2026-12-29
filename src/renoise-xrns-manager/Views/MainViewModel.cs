using System.Collections.ObjectModel;
using System.Windows;
using RenoiseXrnsManager.Audio;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;
using RenoiseXrnsManager.Rendering;

namespace RenoiseXrnsManager.Views;

/// <summary>State of the main window. All members are used on the interface thread only.</summary>
public sealed class MainViewModel : Observable
{
    private sealed record UndoStep(string Description, IReadOnlyList<long> Songs, IReadOnlyDictionary<long, IReadOnlyList<long>>? Tags = null)
    {
        /// <summary>Known once the change is stored, which is before an undo can run.</summary>
        public IReadOnlyList<SongPlace> Places { get; set; } = [];
    }

    private readonly AppPaths _paths;
    private readonly Stack<UndoStep> _undo = new();
    /// <summary>Tags that disappeared with their last song. Undo brings them back.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, Tag> _unusedTags = new();
    private readonly Dictionary<long, SongItem> _songs = [];
    private LibrarySnapshot? _snapshot;
    private SongFilter _filter = new();
    private string? _message;
    private SongItem? _playing;

    public MainViewModel(AppPaths paths, Settings settings, LibraryService library, AudioPlayer player, RenderQueue queue, RenoiseHost renoise)
    {
        _paths = paths;
        Settings = settings;
        Library = library;
        Player = player;
        (Queue, Renoise, QueueState) = (queue, renoise, queue.Snapshot);
        queue.Changed += OnQueueChanged;
        Statuses = library.Database.GetStatuses();
        UpdateColumns();
        library.Changed += snapshot => Application.Current?.Dispatcher.BeginInvoke(() => Apply(snapshot));
        player.StateChanged += () => Application.Current?.Dispatcher.BeginInvoke(OnPlayerStateChanged);
        player.Failed += message => Application.Current?.Dispatcher.BeginInvoke(() => Message = message);
    }

    /// <summary>Raised around list changes so the view can keep selection and focus.</summary>
    public event Action? BeforeRefresh;
    public event Action? AfterRefresh;
    public event Action? SelectionUpdated;

    public Settings Settings { get; }
    public LibraryService Library { get; }
    public AudioPlayer Player { get; }
    public RenderQueue Queue { get; }
    public RenoiseHost Renoise { get; }
    /// <summary>In the order of the columns.</summary>
    public IReadOnlyList<SongStatus> Statuses { get; private set; }
    public BulkList<StatusColumn> Columns { get; } = [];
    public BulkList<ListRow> Rows { get; } = [];
    public ObservableCollection<FolderNode> Folders { get; } = [];
    public IReadOnlyList<TagItem> Tags { get; private set; } = [];
    public IReadOnlyList<MatchCandidate> Candidates => _snapshot?.Candidates ?? [];
    public IReadOnlyCollection<SongItem> AllSongs => _songs.Values;

    // Selection

    public IReadOnlyList<SongItem> Selected { get; private set; } = [];
    /// <summary>The song shown in the details panel, when exactly one is selected.</summary>
    public SongItem? Current => Selected.Count == 1 ? Selected[0] : null;

    public void SetSelection(IReadOnlyList<SongItem> songs)
    {
        if (Selected.SequenceEqual(songs)) return;
        Selected = songs;
        Raise(nameof(Selected));
        Raise(nameof(Current));
        SelectionUpdated?.Invoke();
        if (Current is not { } song || song.Id == _playing?.Id) return;
        if (Settings.AutoPlay && song.WavState != WavState.None) Play(song);
        else if (_playing is not null) _ = Player.StopAsync(); // choosing another song ends the current one
    }

    public SongItem? Find(long id) => _songs.GetValueOrDefault(id);

    // Views and filters

    public bool IsListView
    {
        get => Settings.ListView;
        set { if (Settings.ListView == value) return; Settings.ListView = value; Raise(); SaveSettings(); Refresh(); }
    }

    public bool GroupByTag
    {
        get => Settings.GroupByTag;
        set { if (Settings.GroupByTag == value) return; Settings.GroupByTag = value; Raise(); SaveSettings(); Refresh(); }
    }

    public string SortColumn => Settings.SortColumn;
    public bool SortDescending => Settings.SortDescending;

    public void SortBy(string column)
    {
        Settings.SortDescending = Settings.SortColumn == column && !Settings.SortDescending;
        Settings.SortColumn = column;
        Raise(nameof(SortColumn));
        SaveSettings();
        Refresh();
    }

    // Order and cards of the board

    public ColumnLayout LayoutOf(int status) => Settings.ColumnLayouts.GetValueOrDefault(status) ?? new ColumnLayout();

    public void SetBoardLayout(SongOrder order, bool compact)
    {
        (Settings.BoardOrder, Settings.CompactCards) = (order, compact);
        SaveSettings();
        Refresh();
    }

    public void SetColumnLayout(int status, ColumnLayout layout)
    {
        if (layout == new ColumnLayout()) Settings.ColumnLayouts.Remove(status); else Settings.ColumnLayouts[status] = layout;
        SaveSettings();
        Refresh();
    }

    public SongFilter Filter
    {
        get => _filter;
        set
        {
            _filter = value;
            Raise();
            Raise(nameof(StatusFilterLabel));
            Raise(nameof(TagFilterLabel));
            Raise(nameof(WavFilterLabel));
            Raise(nameof(IsNoWavFilter));
            Refresh();
        }
    }

    public string SearchText
    {
        get => _filter.Search;
        set { if (_filter.Search != value) { Filter = _filter with { Search = value }; Raise(); } }
    }

    public string StatusFilterLabel => _filter.Statuses.Count switch
    {
        0 => "Status: any",
        1 => "Status: " + (Statuses.FirstOrDefault(s => _filter.Statuses.Contains(s.Id))?.Name ?? "n/a"),
        var n => $"Status: {n} selected",
    };

    public string TagFilterLabel => _filter.Untagged ? "Tags: untagged" : _filter.Tags.Count switch
    {
        0 => "Tags: any",
        1 => "Tag: " + (Tags.FirstOrDefault(t => _filter.Tags.Contains(t.Id))?.Name ?? "n/a"),
        var n => $"Tags: {n} selected",
    };

    public string WavFilterLabel => _filter.Wav is { } state ? "WAV: " + SongItem.WavStateLabel(state) : "WAV: any";

    public bool MissingFilter { get => _filter.Missing; set => Filter = _filter with { Missing = value }; }
    public bool IsNoWavFilter
    {
        get => _filter.Wav == WavState.None;
        set { if (value != IsNoWavFilter) Filter = _filter with { Wav = value ? WavState.None : null }; }
    }
    public int NoWavCount { get; private set; }
    public int OutdatedCount { get; private set; }
    public string NoWavLabel => $"{NoWavCount} without WAV";
    public int MissingCount { get; private set; }
    public string MissingLabel => $"Missing ({MissingCount})";

    public void ClearFilters()
    {
        Filter = new SongFilter();
        Raise(nameof(SearchText));
        Raise(nameof(MissingFilter));
        SelectFolderNode(null);
    }

    // Texts

    public string? Message { get => _message; set { _message = value; Raise(); Raise(nameof(HasMessage)); } }
    public bool HasMessage => !string.IsNullOrEmpty(_message);
    public string? FolderProblem { get; private set; }
    public string Summary { get; private set; } = "";
    public string? EmptyText { get; private set; }
    public bool IsEmpty => EmptyText is not null;

    // Updates

    private void Apply(LibrarySnapshot snapshot)
    {
        if (_snapshot is not null && snapshot.Version <= _snapshot.Version) return;
        _snapshot = snapshot;
        var roots = snapshot.Roots;
        var tags = snapshot.Tags.Select(t => new TagItem(t.Id, t.Name, t.Color)).ToList();
        if (!tags.SequenceEqual(Tags)) { Tags = tags; Raise(nameof(Tags)); }
        var tagById = Tags.ToDictionary(t => t.Id);
        if (!snapshot.Statuses.SequenceEqual(Statuses)) Statuses = snapshot.Statuses; // an open list of statuses stays open
        var statusNames = Statuses.ToDictionary(s => s.Id, s => s.Name);
        var open = snapshot.Candidates.Select(c => c.SongId).ToHashSet();

        var seen = new HashSet<long>();
        foreach (var entry in snapshot.Songs)
        {
            seen.Add(entry.Song.Id);
            var songTags = entry.Song.TagIds.Select(id => tagById.GetValueOrDefault(id)).OfType<TagItem>()
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var status = statusNames.GetValueOrDefault(entry.Song.Status, "n/a");
            if (!_songs.TryGetValue(entry.Song.Id, out var item)) _songs[entry.Song.Id] = item = new SongItem(entry, roots, songTags, status);
            item.Update(entry, roots, songTags, status, open.Contains(entry.Song.Id));
        }
        foreach (var id in _songs.Keys.Where(id => !seen.Contains(id)).ToList()) _songs.Remove(id);

        FolderProblem = snapshot.UnavailableRoots.Count switch
        {
            0 => null,
            1 => $"This music folder is not available: {snapshot.UnavailableRoots[0]}. Reconnect the drive or change the folders in Settings. Its songs are hidden until then, nothing was deleted.",
            _ => $"These music folders are not available: {string.Join(", ", snapshot.UnavailableRoots)}. Reconnect the drives or change the folders in Settings. Their songs are hidden until then, nothing was deleted.",
        };
        Raise(nameof(FolderProblem));
        if (_filter.Tags.Any(id => !tagById.ContainsKey(id)))
            _filter = _filter with { Tags = _filter.Tags.Where(tagById.ContainsKey).ToHashSet() };
        if (_filter.Statuses.Any(id => !statusNames.ContainsKey(id)))
            _filter = _filter with { Statuses = _filter.Statuses.Where(statusNames.ContainsKey).ToHashSet() };
        Raise(nameof(TagFilterLabel));
        Raise(nameof(StatusFilterLabel));
        UpdateFolders(snapshot);
        Refresh();
    }

    private void Refresh()
    {
        if (_snapshot is null) return;
        BeforeRefresh?.Invoke();
        UpdateColumns();

        var visible = _songs.Values.Where(s => _filter.Matches(s.Entry)).ToList();
        var byStatus = visible.ToLookup(s => s.Status);
        foreach (var column in Columns)
        {
            column.Items.Sync(IsListView ? [] : [.. Sort(byStatus[column.Status], column.Order)]);
            column.Count = byStatus[column.Status].Count();
        }
        Rows.Sync(IsListView ? BuildRows([.. Sort(visible)]) : []);

        var present = _songs.Values.Count(s => !s.Song.IsMissing);
        NoWavCount = _songs.Values.Count(s => !s.Song.IsMissing && s.WavState == WavState.None);
        OutdatedCount = _songs.Values.Count(s => !s.Song.IsMissing && s.WavState == WavState.Outdated);
        MissingCount = _songs.Count - present;
        Raise(nameof(NoWavLabel));
        Raise(nameof(MissingLabel));
        Summary = (_filter.IsActive ? $"{visible.Count} of {present} songs" : $"{present} songs")
            + (_snapshot.PendingReads > 0 ? $", reading {_snapshot.PendingReads}" : "");
        Raise(nameof(Summary));
        EmptyText = visible.Count > 0 || _snapshot.Roots.Count == 0 || !_snapshot.IsAvailable ? null
            : _filter.Missing ? "No song is missing."
            : _filter.IsActive ? "No song matches the filters. Use Clear filters to see all songs."
            : "There is no .xrns file in your music folders yet. Save a song there from Renoise, or add another folder in Settings.";
        Raise(nameof(EmptyText));
        Raise(nameof(IsEmpty));

        UpdateQueueItems();
        AfterRefresh?.Invoke();
        SelectionUpdated?.Invoke();
    }

    private void UpdateColumns()
    {
        var existing = Columns.ToDictionary(c => c.Status);
        var columns = new List<StatusColumn>();
        foreach (var status in Statuses)
        {
            if (!existing.TryGetValue(status.Id, out var column))
                column = new StatusColumn(status) { UserCollapsed = Settings.CollapsedColumns.Contains(status.Id) };
            column.Update(status);
            var layout = LayoutOf(status.Id);
            (column.Order, column.IsCompact) = (layout.Order ?? Settings.BoardOrder, layout.Compact ?? Settings.CompactCards);
            if (column.LastExpanded <= 0) column.LastExpanded = -columns.Count; // the first columns keep their place
            columns.Add(column);
        }
        Columns.Sync(columns);
    }

    /// <summary>For a column of the board. Pinned songs come first.</summary>
    private static IEnumerable<SongItem> Sort(IEnumerable<SongItem> songs, SongOrder order)
    {
        var byName = StringComparer.CurrentCultureIgnoreCase;
        var pinned = songs.OrderByDescending(s => s.IsPinned);
        return (order switch
        {
            SongOrder.Manual => pinned.ThenBy(s => s.Song.Position).ThenBy(s => s.Id),
            SongOrder.NameDown => pinned.ThenByDescending(s => s.Name, byName),
            SongOrder.Newest => pinned.ThenByDescending(s => s.Song.ModifiedUtc),
            SongOrder.Oldest => pinned.ThenBy(s => s.Song.ModifiedUtc),
            SongOrder.BpmUp => pinned.ThenBy(s => s.Song.Bpm ?? double.MaxValue),
            SongOrder.BpmDown => pinned.ThenByDescending(s => s.Song.Bpm ?? -1),
            SongOrder.Largest => pinned.ThenByDescending(s => s.Song.Size),
            SongOrder.Smallest => pinned.ThenBy(s => s.Song.Size),
            _ => pinned,
        }).ThenBy(s => s.Name, byName).ThenBy(s => s.Id);
    }

    private IEnumerable<SongItem> Sort(IEnumerable<SongItem> songs)
    {
        var byName = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<SongItem> By<T>(Func<SongItem, T> key) => SortDescending ? songs.OrderByDescending(key) : songs.OrderBy(key);
        var position = Statuses.Select((s, i) => (s.Id, i)).ToDictionary(p => p.Id, p => p.i);
        var sorted = SortColumn switch
        {
            "Date" => By(s => s.Song.ModifiedUtc),
            "BPM" => By(s => s.Song.Bpm ?? -1),
            "Status" => By(s => position.GetValueOrDefault(s.Status)),
            _ => SortDescending ? songs.OrderByDescending(s => s.Name, byName) : songs.OrderBy(s => s.Name, byName),
        };
        return sorted.ThenBy(s => s.Name, byName).ThenBy(s => s.Id);
    }

    private List<ListRow> BuildRows(List<SongItem> songs)
    {
        if (!GroupByTag) return songs.Select(s => new ListRow(0, "", 0, s)).ToList();
        var rows = new List<ListRow>();
        foreach (var tag in Tags) AddGroup(tag.Id, tag.Name, songs.Where(s => s.Song.TagIds.Contains(tag.Id)).ToList());
        AddGroup(-1, "Untagged", songs.Where(s => s.Song.TagIds.Count == 0).ToList());
        return rows;

        void AddGroup(long id, string title, List<SongItem> members)
        {
            if (members.Count == 0) return;
            rows.Add(new ListRow(id, title, members.Count, null));
            rows.AddRange(members.Select(s => new ListRow(id, "", 0, s)));
        }
    }

    // Folder tree

    private IReadOnlyList<string> _treeRoots = [];

    private void UpdateFolders(LibrarySnapshot snapshot)
    {
        var roots = snapshot.Roots;
        if (!roots.SequenceEqual(_treeRoots))
        {
            // With several music folders, a line above them shows the songs of all.
            _treeRoots = roots;
            Folders.Clear();
            var nodes = roots.Select(r => new FolderNode(r, LibraryScope.NameOf(r, roots)) { IsExpanded = true }).ToList();
            if (nodes.Count > 1)
            {
                var all = new FolderNode("All music folders", "All folders") { IsExpanded = true };
                foreach (var node in nodes) all.Children.Add(node);
                nodes = [all];
            }
            foreach (var node in nodes) Folders.Add(node);
        }
        if (roots.Count == 0) return;
        var children = snapshot.Folders.ToLookup(f => Path.GetDirectoryName(f)!, StringComparer.OrdinalIgnoreCase);
        var songFolders = snapshot.Songs.Where(s => !s.Song.IsMissing).GroupBy(s => Path.GetDirectoryName(s.Song.Path)!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        if (roots.Count > 1) Folders[0].Count = Folders[0].Children.Sum(UpdateNode); else UpdateNode(Folders[0]);
        if (_filter.Folder is { } folder && !(roots.Count > 1 && roots.Contains(folder)) && !snapshot.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            _filter = _filter with { Folder = null }; // the filtered folder was removed or renamed

        int UpdateNode(FolderNode node)
        {
            var wanted = children[node.Path].OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToList();
            for (var i = node.Children.Count - 1; i >= 0; i--)
                if (!wanted.Contains(node.Children[i].Path)) node.Children.RemoveAt(i);
            for (var i = 0; i < wanted.Count; i++)
                if (i >= node.Children.Count || node.Children[i].Path != wanted[i])
                    node.Children.Insert(i, new FolderNode(wanted[i], Path.GetFileName(wanted[i])));
            return node.Count = songFolders.GetValueOrDefault(node.Path) + node.Children.Sum(UpdateNode);
        }
    }

    /// <summary>Shows only one folder and its sub folders. The first line shows everything.</summary>
    public void FilterFolder(FolderNode node)
    {
        var folder = node == Folders.FirstOrDefault() ? null : node.Path;
        if (_filter.Folder != folder) Filter = _filter with { Folder = folder };
    }

    private void SelectFolderNode(string? path)
    {
        if (path is null && Folders.Count > 0) Folders[0].IsSelected = true;
    }

    // Changes made by the user

    public async Task SetStatusAsync(IReadOnlyList<SongItem> songs, int status)
    {
        var changed = songs.Where(s => s.Status != status).ToList();
        if (changed.Count == 0) return;
        var update = changed.ToDictionary(s => s.Id, _ => status);
        await ChangePlacesAsync("status", changed, db => db.SetStatus(update));
    }

    /// <summary>Puts songs at a place of a column that has the manual order. The index counts the songs shown there now.</summary>
    public async Task PlaceAsync(IReadOnlyList<SongItem> songs, StatusColumn column, int index)
    {
        if (songs.Count == 0) return;
        // They keep the order in which they are shown.
        var moved = songs.OrderBy(s => IndexOf(Columns, c => c.Status == s.Status)).ThenBy(s => Columns.FirstOrDefault(c => c.Status == s.Status)?.Items.IndexOf(s) ?? 0).ToList();
        var others = column.Items.Where(s => !moved.Contains(s)).ToList();
        var above = column.Items.Take(index).Count(s => !moved.Contains(s));
        if (moved.All(s => s.Status == column.Status) && column.Items.SequenceEqual([.. others.Take(above), .. moved, .. others.Skip(above)])) return;
        // Songs hidden by a filter keep their place, so the new place is described by a song that is shown.
        var after = above == others.Count;
        long? neighbor = others.Count == 0 ? null : others[after ? above - 1 : above].Id;
        var ids = moved.Select(s => s.Id).ToList();
        await ChangePlacesAsync(moved.All(s => s.Status == column.Status) ? "order" : "status", moved, db => db.PlaceSongs(ids, column.Status, neighbor, after));
    }

    private static int IndexOf(IEnumerable<StatusColumn> columns, Func<StatusColumn, bool> match) => columns.TakeWhile(c => !match(c)).Count();

    public Task PinAsync(IReadOnlyList<SongItem> songs, bool pinned)
    {
        var ids = songs.Select(s => s.Id).ToList();
        return ids.Count == 0 ? Task.CompletedTask : ChangePlacesAsync(pinned ? "pinning" : "unpinning", songs, db => db.SetPinned(ids, pinned));
    }

    private async Task ChangePlacesAsync(string what, IReadOnlyList<SongItem> songs, Func<Database, IReadOnlyList<SongPlace>> change)
    {
        var step = new UndoStep($"{what} of {Describe(songs)}", [.. songs.Select(s => s.Id)]);
        _undo.Push(step);
        await Library.UpdateAsync(db => { step.Places = change(db); });
    }

    public Task AddTagAsync(IReadOnlyList<SongItem> songs, string name) => ChangeTagsAsync(songs, db => db.GetOrCreateTag(name), true);
    public Task AddTagAsync(IReadOnlyList<SongItem> songs, long tagId) => ChangeTagsAsync(songs, _ => tagId, true);
    public Task RemoveTagAsync(IReadOnlyList<SongItem> songs, long tagId) => ChangeTagsAsync(songs, _ => tagId, false);

    private async Task ChangeTagsAsync(IReadOnlyList<SongItem> songs, Func<Database, long> getTag, bool add)
    {
        var before = songs.ToDictionary(s => s.Id, s => s.Song.TagIds);
        if (before.Count == 0) return;
        _undo.Push(new UndoStep($"tags of {Describe(songs)}", [.. before.Keys], before));
        await Library.UpdateAsync(db => KeepForUndo(db.ChangeSongTag(before.Keys, getTag(db), add)));
    }

    private void KeepForUndo(IReadOnlyList<Tag> removed)
    {
        foreach (var tag in removed) _unusedTags[tag.Id] = tag;
    }

    /// <summary>Returns the songs that were restored.</summary>
    public async Task<IReadOnlyList<long>> UndoAsync()
    {
        if (!_undo.TryPop(out var step)) { Message = "Nothing to undo."; return []; }
        await Library.UpdateAsync(db =>
        {
            db.RestorePlaces(step.Places);
            if (step.Tags is not null) KeepForUndo(db.SetSongTags(step.Tags, _unusedTags));
        });
        Message = "Undone: " + step.Description + ".";
        return step.Songs;
    }

    private static string Describe(IReadOnlyList<SongItem> songs) => songs.Count == 1 ? $"\"{songs[0].Name}\"" : $"{songs.Count} songs";

    public void SaveSettings()
    {
        try { Settings.Save(_paths); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Saving settings", e); }
    }

    // WAV generation

    public event Action? QueueUpdated;
    public QueueSnapshot QueueState { get; private set; }
    public ObservableCollection<RenderItem> RenderItems { get; } = [];
    public string QueueLabel => QueueState.OpenCount > 0 ? $"Queue ({QueueState.OpenCount})" : "Queue";

    /// <summary>Songs without a WAV that are not in the queue yet.</summary>
    public IReadOnlyList<SongItem> SongsToGenerate { get; private set; } = [];
    /// <summary>Songs with an outdated WAV that are not in the queue yet.</summary>
    public IReadOnlyList<SongItem> SongsToReplace { get; private set; } = [];

    private int _queueUpdatePending;
    private readonly HashSet<long> _runJobs = [];

    private void OnQueueChanged()
    {
        // Progress arrives on a background thread. Updates that come before the previous one is shown are merged.
        if (Interlocked.Exchange(ref _queueUpdatePending, 1) == 0) Application.Current?.Dispatcher.BeginInvoke(ApplyQueue);
    }

    private void ApplyQueue()
    {
        _queueUpdatePending = 0;
        var wasRunning = QueueState.IsRunning;
        QueueState = Queue.Snapshot;
        if (QueueState.IsRunning && !wasRunning) Message = null; // the result of the previous run
        if (QueueState.IsRunning) _runJobs.UnionWith(QueueState.Jobs.Where(j => j.IsOpen).Select(j => j.Id));
        else if (wasRunning)
        {
            var finished = QueueState.Jobs.Where(j => _runJobs.Contains(j.Id)).ToList();
            _runJobs.Clear();
            var parts = finished.Where(j => !j.IsOpen).GroupBy(j => j.State).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}").ToList();
            if (QueueState.Notice is not null || parts.Count > 0) Message = QueueState.Notice ?? "WAV generation finished: " + string.Join(", ", parts) + ".";
        }
        UpdateQueueItems();
        Raise(nameof(QueueLabel));
        QueueUpdated?.Invoke();
    }

    private void UpdateQueueItems()
    {
        static int Rank(RenderState state) => state switch { RenderState.Loading or RenderState.Rendering => 0, RenderState.Waiting => 1, RenderState.Failed => 2, _ => 3 };
        var jobs = QueueState.Jobs.OrderBy(j => Rank(j.State)).ThenBy(j => j.Id).ToList();
        var wanted = jobs.Select(j => j.Id).ToHashSet();
        for (var i = RenderItems.Count - 1; i >= 0; i--) if (!wanted.Contains(RenderItems[i].Job.Id)) RenderItems.RemoveAt(i);
        for (var i = 0; i < jobs.Count; i++)
        {
            var name = Find(jobs[i].SongId)?.Name ?? "n/a";
            var at = i;
            while (at < RenderItems.Count && RenderItems[at].Job.Id != jobs[i].Id) at++;
            if (at == RenderItems.Count) { RenderItems.Insert(i, new RenderItem(jobs[i], name)); continue; }
            if (at != i) RenderItems.Move(at, i);
            RenderItems[i].Update(jobs[i], name);
        }
        var open = QueueState.Jobs.Where(j => j.IsOpen).Select(j => j.SongId).ToHashSet();
        List<SongItem> NotQueued(WavState state) =>
            [.. _songs.Values.Where(s => !s.Song.IsMissing && s.WavState == state && !open.Contains(s.Id)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
        SongsToGenerate = NotQueued(WavState.None);
        SongsToReplace = NotQueued(WavState.Outdated);
    }

    public bool IsInQueue(SongItem song) => QueueState.Jobs.Any(j => j.IsOpen && j.SongId == song.Id);

    // Playback

    public SongItem? Playing => _playing;
    public PlayerState PlayerState => Player.State;

    /// <param name="start">Where to start, from 0 (beginning) to 1 (end).</param>
    public void Play(SongItem song, double start = 0)
    {
        if (song.Entry.Wav is not { } wav)
        {
            Message = $"\"{song.Name}\" has no WAV to play.";
            return;
        }
        SetPlaying(song);
        _ = Player.PlayAsync(wav.Path, start);
    }

    /// <summary>Space: plays the selected song, or pauses and resumes it when it is already the loaded one.</summary>
    public void PlayOrPause()
    {
        if (_playing is not null && (Current is null || Current == _playing) && Player.State != PlayerState.Stopped) _ = Player.TogglePauseAsync();
        else if (Current is { } song) Play(song);
        else Message = Selected.Count > 1 ? "Select a single song to play it." : "Select a song to play it.";
    }

    private void SetPlaying(SongItem? song)
    {
        if (_playing is not null) _playing.IsPlaying = false;
        _playing = song;
        if (song is not null) song.IsPlaying = true;
        Raise(nameof(Playing));
    }

    private void OnPlayerStateChanged()
    {
        // Songs can be skipped faster than the device follows, so the loaded file decides.
        var file = Player.File;
        var song = file is null ? null : _songs.Values.FirstOrDefault(s => string.Equals(s.Entry.Wav?.Path, file, StringComparison.OrdinalIgnoreCase));
        if (song != _playing) SetPlaying(song);
        Raise(nameof(PlayerState));
    }
}
