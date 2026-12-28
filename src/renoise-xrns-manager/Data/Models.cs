namespace RenoiseXrnsManager.Data;

public enum SongStatus { ToSort = 0, Draft = 1, Potential = 2, InProgress = 3, Finalizing = 4, Release = 5 }

public static class SongStatusInfo
{
    public static readonly SongStatus[] All =
        [SongStatus.ToSort, SongStatus.Draft, SongStatus.Potential, SongStatus.InProgress, SongStatus.Finalizing, SongStatus.Release];

    public static string Label(this SongStatus status) => status switch
    {
        SongStatus.ToSort => "To sort",
        SongStatus.InProgress => "In progress",
        _ => status.ToString(),
    };

    /// <summary>Name used on the command line and in the Explorer menu keys.</summary>
    public static string Key(this SongStatus status) => status.Label().ToLowerInvariant().Replace(' ', '-');

    public static SongStatus? FromKey(string key)
    {
        foreach (var status in All)
            if (string.Equals(status.Key(), key, StringComparison.OrdinalIgnoreCase)) return status;
        return null;
    }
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
    public SongStatus Status { get; init; }
    public string Note { get; init; } = "";
    public DateTime? MissingSinceUtc { get; init; }
    public IReadOnlyList<long> TagIds { get; init; } = [];

    public bool IsMissing => MissingSinceUtc is not null;
}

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
