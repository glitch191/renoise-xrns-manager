namespace RenoiseXrnsManager.Data;

/// <summary>Locations of everything the application stores. Nothing here is in the music folders.</summary>
public sealed class AppPaths
{
    public const string AppName = "renoise-xrns-manager";

    public AppPaths(string? dataDir = null)
    {
        DataDir = Path.GetFullPath(dataDir ?? DefaultDataDir);
        Directory.CreateDirectory(DataDir);
    }

    public static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    public string DataDir { get; }
    public bool IsDefault => string.Equals(DataDir.TrimEnd('\\'), DefaultDataDir, StringComparison.OrdinalIgnoreCase);
    public string DatabaseFile => Path.Combine(DataDir, "library.db");
    public string SettingsFile => Path.Combine(DataDir, "settings.json");
    public string BackupDir => Path.Combine(DataDir, "backups");
    public string LogFile => Path.Combine(DataDir, "app.log");

    /// <summary>Distinguishes the named system objects of instances that use different data folders.</summary>
    public string InstanceKey
    {
        get
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(DataDir.TrimEnd('\\').ToUpperInvariant());
            return AppName + "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..16];
        }
    }
}

/// <summary>Small text log, restarted when it grows beyond 1 MB.</summary>
public static class Log
{
    private static readonly Lock Gate = new();
    private static string? _file;

    public static void Initialize(AppPaths paths) => _file = paths.LogFile;

    public static void Error(string context, Exception exception) => Write($"ERROR {context}: {exception}");

    public static void Write(string message)
    {
        if (_file is null) return;
        try
        {
            lock (Gate)
            {
                var info = new FileInfo(_file);
                if (info.Exists && info.Length > 1_000_000) File.Move(_file, _file + ".old", true);
                File.AppendAllText(_file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
