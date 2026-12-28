using System.Globalization;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Library;

/// <summary>All filters of the main view. A song has to pass every active one.</summary>
public sealed record SongFilter
{
    public string? Folder { get; init; }
    public string Search { get; init; } = "";
    public IReadOnlySet<SongStatus> Statuses { get; init; } = new HashSet<SongStatus>();
    /// <summary>The song must have all of these tags.</summary>
    public IReadOnlySet<long> Tags { get; init; } = new HashSet<long>();
    public bool Untagged { get; init; }
    public WavState? Wav { get; init; }
    /// <summary>Shows songs whose file is gone instead of the present ones.</summary>
    public bool Missing { get; init; }

    public bool IsActive => Folder is not null || Search.Trim().Length > 0 || Statuses.Count > 0 || Tags.Count > 0 || Untagged || Wav is not null || Missing;

    public bool Matches(SongEntry entry)
    {
        var song = entry.Song;
        return song.IsMissing == Missing
            && (Folder is null || LibraryScope.IsUnder(song.Path, Folder))
            && (Statuses.Count == 0 || Statuses.Contains(song.Status))
            && (!Untagged || song.TagIds.Count == 0)
            && Tags.All(song.TagIds.Contains)
            && (Wav is null || entry.WavState == Wav)
            && MatchesSearch(song);
    }

    private bool MatchesSearch(Song song)
    {
        var text = Search.Trim();
        return text.Length == 0 || Contains(Path.GetFileNameWithoutExtension(song.Path), text) || Contains(song.Note, text);
    }

    private static bool Contains(string source, string text) =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(source, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}
