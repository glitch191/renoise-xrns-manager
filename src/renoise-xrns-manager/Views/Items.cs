using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

namespace RenoiseXrnsManager.Views;

/// <summary>One tag as shown in chips and lists. Replaced when the tag changes.</summary>
public sealed record TagItem(long Id, string Name, int Color)
{
    public Brush Brush => BrushFor(Color);
    public static Brush BrushFor(int color) =>
        (Brush)Application.Current.Resources["Tag" + (color % Database.PaletteSize).ToString(CultureInfo.InvariantCulture)];
}

/// <summary>One song in the views. The object stays the same while its content is updated.</summary>
public sealed class SongItem(SongEntry entry, IReadOnlyList<string> roots, IReadOnlyList<TagItem> tags, string statusLabel) : Observable
{
    private bool _isPlaying;

    public SongEntry Entry { get; private set; } = entry;
    public Song Song => Entry.Song;
    public long Id => Song.Id;
    public IReadOnlyList<TagItem> Tags { get; private set; } = tags;

    public string Name => Path.GetFileNameWithoutExtension(Song.Path);
    public string Folder { get; private set; } = FolderIn(roots, entry.Song.Path);
    /// <summary>Read by screen readers.</summary>
    public override string ToString() => $"{Name}, {StatusLabel}";
    public string FolderText => Folder.Length == 0 ? "(music folder)" : Folder;
    public bool HasFolder => Folder.Length > 0;
    public string Modified => Song.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string ModifiedLong => Song.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string Bpm => Song.Bpm is { } bpm ? bpm.ToString("0.##", CultureInfo.InvariantCulture) : "n/a";
    public string BpmAndDate => $"{Bpm} BPM, {Modified}";
    public string SizeAndFolder => HasFolder ? $"{Size}, {Folder}" : Size;
    public string? TagsText => HasTags ? string.Join(", ", Tags.Select(t => t.Name)) : null;
    public string Size => Song.Size switch
    {
        < 1024 * 1024 => (Song.Size / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB",
        _ => (Song.Size / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    };
    public int Status => Song.Status;
    public string StatusLabel { get; private set; } = statusLabel;
    public WavState WavState => Entry.WavState;
    public string WavLabel => Song.IsMissing ? "File missing" : WavStateLabel(WavState);
    public bool HasWarning => Song.ReadError is not null;
    public string? Warning => Song.ReadError;
    public bool HasTags => Tags.Count > 0;
    public bool IsPinned => Song.IsPinned;
    /// <summary>Second line of a compact card, and what it leaves out.</summary>
    public string CompactInfo => HasWarning ? "Cannot be read" : NeedsMatch ? "Possible match" : $"{Bpm} BPM, " + (Song.IsMissing ? "missing" : WavState switch { WavState.None => "No WAV", WavState.Outdated => "Outdated", _ => "WAV" });
    public string CompactDetails => $"{WavLabel}, {Modified}, {SizeAndFolder}" + (HasTags ? "\n" + TagsText : "");

    /// <summary>The user has to say whether this file continues a missing song.</summary>
    public bool NeedsMatch { get; private set; }

    public bool IsPlaying { get => _isPlaying; set => Set(ref _isPlaying, value); }

    public static string WavStateLabel(WavState state) => state switch
    {
        WavState.None => "No WAV",
        WavState.Outdated => "Outdated WAV",
        _ => "WAV ready",
    };

    public void Update(SongEntry entry, IReadOnlyList<string> roots, IReadOnlyList<TagItem> tags, string statusLabel, bool needsMatch)
    {
        // Lists inside records are compared by reference, so they are compared separately.
        var folder = FolderIn(roots, entry.Song.Path);
        var same = Folder == folder && Entry.Song with { TagIds = entry.Song.TagIds, Position = entry.Song.Position } == entry.Song && Equals(Entry.Wav, entry.Wav)
            && Tags.SequenceEqual(tags) && StatusLabel == statusLabel && NeedsMatch == needsMatch;
        Entry = entry;
        if (same) return;
        Tags = tags;
        StatusLabel = statusLabel;
        NeedsMatch = needsMatch;
        Folder = folder;
        Raise(""); // every property
    }

    /// <summary>Relative to the music folder. It starts with the name of the music folder when there are several.</summary>
    private static string FolderIn(IReadOnlyList<string> roots, string path)
    {
        var root = roots.FirstOrDefault(r => LibraryScope.IsUnder(path, r)) ?? Path.GetDirectoryName(path)!;
        var relative = Path.GetRelativePath(root, Path.GetDirectoryName(path)!);
        if (relative == ".") relative = "";
        return roots.Count > 1 ? Path.Join(LibraryScope.NameOf(root, roots), relative) : relative;
    }
}

/// <summary>A line of the list view: a group title or a song. A song appears once per group.</summary>
public sealed record ListRow(long Group, string Title, int Count, SongItem? Song)
{
    public bool IsHeader => Song is null;
    public override string ToString() => Song?.ToString() ?? $"{Title}, {Count}";
}

/// <summary>A column of the board. It stays the same while the user changes the name or the color of its status.</summary>
public sealed class StatusColumn(SongStatus status) : Observable
{
    private int _count;
    private bool _userCollapsed, _autoCollapsed, _isCompact;
    private SongOrder _order;
    public int Status => Info.Id;
    public SongStatus Info { get; private set; } = status;
    public string Title => Info.Name;
    public Brush Brush { get; private set; } = BrushFor(status.Color);

    public static Brush BrushFor(int color)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
        brush.Freeze();
        return brush;
    }

    public void Update(SongStatus status)
    {
        if (status == Info) return;
        Info = status;
        Brush = BrushFor(status.Color);
        Raise(nameof(Title));
        Raise(nameof(Brush));
    }

    public BulkList<SongItem> Items { get; } = [];
    public int Count { get => _count; set => Set(ref _count, value); }
    public SongOrder Order { get => _order; set { if (Set(ref _order, value)) Raise(nameof(LayoutLabel)); } }
    public bool IsCompact { get => _isCompact; set => Set(ref _isCompact, value); }
    public string LayoutLabel => "Order and cards of this column. Order: " + OrderLabel(Order);

    public static string OrderLabel(SongOrder order) => order switch
    {
        SongOrder.Manual => "Manual, drag to arrange",
        SongOrder.NameDown => "Name, Z to A",
        SongOrder.Newest => "Newest first",
        SongOrder.Oldest => "Oldest first",
        SongOrder.BpmUp => "BPM, low to high",
        SongOrder.BpmDown => "BPM, high to low",
        SongOrder.Largest => "Largest first",
        SongOrder.Smallest => "Smallest first",
        _ => "Name, A to Z",
    };

    /// <summary>Collapsed by the user. Remembered.</summary>
    public bool UserCollapsed { get => _userCollapsed; set { if (Set(ref _userCollapsed, value)) Raise(nameof(IsCollapsed)); } }
    /// <summary>Collapsed because the window is too narrow for all columns.</summary>
    public bool AutoCollapsed { get => _autoCollapsed; set { if (Set(ref _autoCollapsed, value)) Raise(nameof(IsCollapsed)); } }
    public bool IsCollapsed => _userCollapsed || _autoCollapsed;
    /// <summary>Higher values were expanded more recently and keep their place longer.</summary>
    public int LastExpanded { get; set; }
}

public sealed class FolderNode(string path, string name) : Observable
{
    private int _count;
    private bool _isExpanded, _isSelected;
    public string Path => path;
    public string Name => name;
    public ObservableCollection<FolderNode> Children { get; } = [];
    public int Count { get => _count; set => Set(ref _count, value); }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}
