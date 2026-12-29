namespace RenoiseXrnsManager.Library;

public sealed record DiskFile(string Path, long Size, DateTime ModifiedUtc, DateTime CreatedUtc);

public sealed record ScanResult(
    IReadOnlyList<DiskFile> Songs,
    IReadOnlyDictionary<string, DiskFile> Wavs,
    IReadOnlyList<string> Folders,
    IReadOnlyList<string> UnreadableFolders,
    IReadOnlyList<string> UnavailableRoots);

/// <summary>The music folders and their exclusions.</summary>
public sealed class LibraryScope
{
    private readonly string[] _exclusions;

    public LibraryScope(IEnumerable<string> roots, IEnumerable<string> exclusions)
    {
        var all = roots.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Roots = [.. all.Where(r => !all.Any(other => IsUnder(r, other)))]; // otherwise its songs would be found twice
        _exclusions = exclusions.Select(e => e.Trim().Replace('/', '\\').Trim('\\')).Where(e => e.Length > 0).ToArray();
    }

    /// <summary>None of them is inside another one.</summary>
    public IReadOnlyList<string> Roots { get; }

    public static string Normalize(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    /// <summary>
    /// Returns the folders with a new one, which takes the place of those inside it. Returns null when it is one of them
    /// or inside <paramref name="parent"/>.
    /// </summary>
    public static List<string>? Add(IReadOnlyList<string> folders, string folder, out string? parent)
    {
        var added = Normalize(folder);
        parent = folders.FirstOrDefault(f => Normalize(f).Equals(added, StringComparison.OrdinalIgnoreCase) || IsUnder(added, Normalize(f)));
        return parent is null ? [.. folders.Where(f => !IsUnder(Normalize(f), added)), added] : null;
    }

    /// <summary>The name of a music folder, or its path when another one has the same name.</summary>
    public static string NameOf(string root, IReadOnlyList<string> roots) =>
        Path.GetFileName(root) is { Length: > 0 } name && roots.Count(r => Path.GetFileName(r).Equals(name, StringComparison.OrdinalIgnoreCase)) == 1 ? name : root;

    private string? RootOf(string path) => Roots.FirstOrDefault(r => IsUnder(path, r));

    public static bool IsUnder(string path, string folder) =>
        path.Length > folder.Length
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && (folder.EndsWith('\\') || path[folder.Length] == '\\');

    /// <summary>True when the file is below a music folder and in no excluded folder.</summary>
    public bool Contains(string file)
    {
        if (RootOf(file) is not { } root) return false;
        for (var folder = Path.GetDirectoryName(file); folder is not null && folder.Length > root.Length; folder = Path.GetDirectoryName(folder))
            if (IsExcluded(folder)) return false;
        return true;
    }

    /// <summary>An exclusion without a separator matches a folder name at any level, otherwise a path relative to its music folder.</summary>
    public bool IsExcluded(string folder)
    {
        var name = Path.GetFileName(folder);
        var relative = RootOf(folder) is { } root ? Path.GetRelativePath(root, folder) : name;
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
        var pending = new Stack<DirectoryInfo>(scope.Roots.Select(r => new DirectoryInfo(r)).Where(r => r.Exists));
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
        // Checked at the end because a folder can disappear during the scan (for example an unplugged drive).
        var unavailable = scope.Roots.Where(r => !Directory.Exists(r)).ToList();
        if (unavailable.Count > 0) songs.RemoveAll(s => unavailable.Any(r => LibraryScope.IsUnder(s.Path, r)));
        return new ScanResult(songs, wavs, folders, unreadable, unavailable);
    }

    private static DiskFile ToDiskFile(FileInfo file) => new(file.FullName, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);

    private static bool IsLinkOrSystem(DirectoryInfo folder) =>
        (folder.Attributes.HasFlag(FileAttributes.System) && folder.Attributes.HasFlag(FileAttributes.Hidden))
        || (folder.Attributes.HasFlag(FileAttributes.ReparsePoint) && folder.LinkTarget is not null);
}
