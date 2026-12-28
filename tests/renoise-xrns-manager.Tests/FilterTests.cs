using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

namespace RenoiseXrnsManager.Tests;

public sealed class FilterTests
{
    private static SongEntry Entry(string path, SongStatus status = SongStatus.Draft, long[]? tags = null, string note = "", bool wav = false, bool missing = false) => new(
        new Song { Path = path, Status = status, TagIds = tags ?? [], Note = note, MissingSinceUtc = missing ? DateTime.UtcNow : null },
        wav ? new DiskFile("x.wav", 1, DateTime.UtcNow, DateTime.UtcNow) : null);

    [Fact]
    public void Filters_combine()
    {
        var song = Entry(@"C:\m\Sub\Déjà vu.xrns", tags: [1, 2], note: "needs a bridge");
        var filter = new SongFilter
        {
            Folder = @"C:\m\sub", Search = " deja ", Statuses = new HashSet<SongStatus> { SongStatus.Draft }, Tags = new HashSet<long> { 1, 2 }, Wav = WavState.None,
        };
        Assert.True(filter.Matches(song));
        Assert.True((filter with { Search = "BRIDGE" }).Matches(song));
        Assert.False((filter with { Folder = @"C:\m\Su" }).Matches(song));
        Assert.False((filter with { Tags = new HashSet<long> { 1, 3 } }).Matches(song));
        Assert.False((filter with { Wav = WavState.Ready }).Matches(song));
        Assert.False((filter with { Statuses = new HashSet<SongStatus> { SongStatus.Release } }).Matches(song));
        Assert.False(new SongFilter { Untagged = true }.Matches(song));
        Assert.True(new SongFilter { Untagged = true }.Matches(Entry(@"C:\m\a.xrns")));
    }

    [Fact]
    public void Missing_songs_are_only_shown_by_their_filter()
    {
        var missing = Entry(@"C:\m\a.xrns", missing: true);
        Assert.False(new SongFilter().Matches(missing));
        Assert.True(new SongFilter { Missing = true }.Matches(missing));
        Assert.False(new SongFilter { Missing = true }.Matches(Entry(@"C:\m\b.xrns")));
        Assert.False(new SongFilter().IsActive);
    }
}
