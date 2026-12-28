namespace RenoiseXrnsManager.Library;

public sealed record DiskFile(string Path, long Size, DateTime ModifiedUtc, DateTime CreatedUtc);

public sealed record ScanResult(
    string Root,
    bool RootExists,
    IReadOnlyList<DiskFile> Songs,
    IReadOnlyDictionary<string, DiskFile> Wavs,
    IReadOnlyList<string> Folders,
    IReadOnlyList<string> UnreadableFolders);

/// <summary>The music folder and its exclusions.</summary>
public sealed class LibraryScope
{
    private readonly string[] _exclusions;

    public LibraryScope(string root, IEnumerable<string> exclusions)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _exclusions = exclusions.Select(e => e.Trim().Replace('/', '\\').Trim('\\')).Where(e => e.Length > 0).ToArray();
    }

    public string Root { get; }

    public static bool IsUnder(string path, string folder) =>
        path.Length > folder.Length
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && (folder.EndsWith('\\') || path[folder.Length] == '\\');

    /// <summary>True when the file is below the music folder and in no excluded folder.</summary>
    public bool Contains(string file)
    {
        if (!IsUnder(file, Root)) return false;
        for (var folder = Path.GetDirectoryName(file); folder is not null && folder.Length > Root.Length; folder = Path.GetDirectoryName(folder))
            if (IsExcluded(folder)) return false;
        return true;
    }

    /// <summary>An exclusion without a separator matches a folder name at any level, otherwise a path relative to the music folder.</summary>
    public bool IsExcluded(string folder)
    {
        var name = Path.GetFileName(folder);
        var relative = Path.GetRelativePath(Root, folder);
        return _exclusions.Any(e => string.Equals(e, e.Contains('\\') ? relative : name, StringComparison.OrdinalIgnoreCase));
    }
}

public static class FolderScanner
{
    public static ScanResult Scan(LibraryScope scope)
    {
        var songs = new List<DiskFile>();
        var wavs = new Dictionary<string, DiskFile>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<string>();
        var unreadable = new List<string>();
        var root = new DirectoryInfo(scope.Root);
        if (!root.Exists) return new ScanResult(scope.Root, false, songs, wavs, folders, unreadable);

        var pending = new Stack<DirectoryInfo>([root]);
        while (pending.TryPop(out var folder))
        {
            try
            {
                foreach (var entry in folder.EnumerateFileSystemInfos())
                {
                    if (entry is DirectoryInfo sub)
                    {
                        if (scope.IsExcluded(sub.FullName) || IsLinkOrSystem(sub)) continue;
                        folders.Add(sub.FullName);
                        pending.Push(sub);
                    }
                    else if (entry is FileInfo file)
                    {
                        // Compared here because a "*.xrns" search pattern can also match other extensions.
                        if (file.Extension.Equals(".xrns", StringComparison.OrdinalIgnoreCase)) songs.Add(ToDiskFile(file));
                        else if (file.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)) wavs[file.FullName] = ToDiskFile(file);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(folder.FullName);
            }
        }
        // The folder can disappear during the scan (for example an unplugged drive).
        return new ScanResult(scope.Root, Directory.Exists(scope.Root), songs, wavs, folders, unreadable);
    }

    private static DiskFile ToDiskFile(FileInfo file) => new(file.FullName, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);

    private static bool IsLinkOrSystem(DirectoryInfo folder) =>
        (folder.Attributes.HasFlag(FileAttributes.System) && folder.Attributes.HasFlag(FileAttributes.Hidden))
        || (folder.Attributes.HasFlag(FileAttributes.ReparsePoint) && folder.LinkTarget is not null);
}
