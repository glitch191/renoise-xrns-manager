namespace RenoiseXrnsManager.Data;

/// <summary>One column of the board. The user can change the name, the color (0xRRGGBB) and the order.</summary>
public sealed record SongStatus(int Id, string Name, int Color)
{
    /// <summary>The status of new songs. It can be renamed, but not deleted.</summary>
    public const int ToSort = 0;
    public const int Draft = 1, Potential = 2, InProgress = 3, Finalizing = 4, Release = 5;

    /// <summary>The statuses of a new library, from red to green.</summary>
    public static readonly SongStatus[] Defaults =
    [
        new(ToSort, "To sort", 0xC9605A), new(Draft, "Draft", 0xCF8050), new(Potential, "Potential", 0xCFA24E),
        new(InProgress, "In progress", 0xC4B955), new(Finalizing, "Finalizing", 0x98B65A), new(Release, "Release", 0x62B06E),
    ];
}

/// <summary>One row of the songs table.</summary>
public sealed record Song
{
    public long Id { get; init; }
    public required string Path { get; init; }
    /// <summary>Volume serial number and NTFS file id, or empty when the volume does not provide one.</summary>
    public string FileId { get; init; } = "";
    public long Size { get; init; }
    public DateTime ModifiedUtc { get; init; }
    public DateTime CreatedUtc { get; init; }
    /// <summary>SHA-256 of the file. Null until the content has been read.</summary>
    public string? Sha256 { get; init; }
    public double? Bpm { get; init; }
    public string? ReadError { get; init; }
    /// <summary>Id of the status.</summary>
    public int Status { get; init; }
    public string Note { get; init; } = "";
    /// <summary>Place in the manual order of its column. Lower values are higher up.</summary>
    public long Position { get; init; }
    /// <summary>Stays above the other songs of its column.</summary>
    public bool IsPinned { get; init; }
    public DateTime? MissingSinceUtc { get; init; }
    public IReadOnlyList<long> TagIds { get; init; } = [];

    public bool IsMissing => MissingSinceUtc is not null;
}

/// <summary>Where a song was on the board, to undo a change.</summary>
public sealed record SongPlace(long Id, int Status, long Position, bool IsPinned);

public enum RenderState { Waiting = 0, Loading = 1, Rendering = 2, Done = 3, Failed = 4, Canceled = 5 }

/// <summary>One song in the WAV generation queue.</summary>
public sealed record RenderJob(long Id, long SongId, bool Replace)
{
    public RenderState State { get; init; }
    /// <summary>Reason of a failure, or a remark about a finished render.</summary>
    public string Message { get; init; } = "";
    /// <summary>From 0 to 1, only while Renoise reports it.</summary>
    public double? Progress { get; init; }
    public DateTime? StartedUtc { get; init; }

    public bool IsActive => State is RenderState.Loading or RenderState.Rendering;
    public bool IsOpen => State is RenderState.Waiting || IsActive;
}

public sealed record Tag(long Id, string Name, int Color);

/// <summary>The song at a new path may be the continuation of a missing song.</summary>
public sealed record MatchCandidate(long SongId, long MissingSongId);
