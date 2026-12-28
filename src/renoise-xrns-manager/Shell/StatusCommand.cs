using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

namespace RenoiseXrnsManager.Shell;

/// <summary>Stores a status without opening the window. Used by the Explorer menu.</summary>
public static class StatusCommand
{
    /// <summary>Returns null on success, otherwise a message for the user.</summary>
    public static string? Run(AppPaths paths, string statusKey, IReadOnlyList<string> files)
    {
        if (SongStatusInfo.FromKey(statusKey) is not { } status)
            return $"Unknown status \"{statusKey}\". Use one of: {string.Join(", ", SongStatusInfo.All.Select(s => s.Key()))}.";
        if (files.Count == 0) return "No file was given.";

        var settings = Settings.Load(paths);
        if (settings.MusicFolder is null)
            return $"No music folder is set. Open {AppPaths.AppName} and choose your music folder first.";

        var scope = new LibraryScope(settings.MusicFolder, settings.ExcludedFolders);
        Database? database = null;
        var problems = new List<string>();
        foreach (var file in files)
        {
            var path = Path.GetFullPath(file);
            if (!path.EndsWith(".xrns", StringComparison.OrdinalIgnoreCase))
                problems.Add($"Not a Renoise song: {path}");
            else if (!scope.Contains(path))
                problems.Add($"This song is outside the followed folder ({scope.Root}), so no status was stored:\n{path}");
            else if (!File.Exists(path))
                problems.Add($"File not found: {path}");
            else
            {
                database ??= new Database(paths.DatabaseFile);
                // Bring the library up to date first when the file is new, renamed or changed.
                var known = database.FindByPath(path);
                if (known is null || known.IsMissing || known.Size != new FileInfo(path).Length || known.ModifiedUtc != File.GetLastWriteTimeUtc(path))
                    LibrarySync.Run(database, scope, _ => false);
                if (!database.SetStatusByPath(path, status)) problems.Add($"The status could not be stored for: {path}");
            }
        }
        if (database is not null) AppInstance.NotifyRefresh(paths.InstanceKey);
        return problems.Count == 0 ? null : string.Join("\n\n", problems);
    }
}
