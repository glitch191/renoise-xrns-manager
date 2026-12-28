using System.Text.Json;

namespace RenoiseXrnsManager.Data;

public enum CloseBehavior { Quit, KeepInNotificationArea }

public sealed class Settings
{
    public const double DefaultZoom = 1.25, MinZoom = 1.0, MaxZoom = 2.0;

    /// <summary>Null until the user has chosen a folder.</summary>
    public string? MusicFolder { get; set; }
    /// <summary>Names or relative paths of sub folders that are not scanned.</summary>
    public List<string> ExcludedFolders { get; set; } = ["User Library"];
    public double Zoom { get; set; } = DefaultZoom;
    public double Volume { get; set; } = 0.8;
    public bool AutoPlay { get; set; }
    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.Quit;
    public bool ListView { get; set; }
    public bool GroupByTag { get; set; }
    public string SortColumn { get; set; } = "Name";
    public bool SortDescending { get; set; }
    /// <summary>Null means: decided by the window width.</summary>
    public bool? ShowFolders { get; set; }
    public bool? ShowDetails { get; set; }
    public List<int> CollapsedColumns { get; set; } = [];
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string DefaultMusicFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Renoise");

    public static Settings Load(AppPaths paths)
    {
        if (!File.Exists(paths.SettingsFile)) return new Settings();
        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(paths.SettingsFile), Options) ?? new Settings();
            settings.Zoom = ClampZoom(settings.Zoom);
            settings.Volume = Math.Clamp(settings.Volume, 0, 1);
            return settings;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            // Keep the unreadable file for inspection and continue with the defaults.
            Log.Error("Reading settings", e);
            try { File.Copy(paths.SettingsFile, paths.SettingsFile + ".unreadable", true); } catch (IOException) { }
            return new Settings();
        }
    }

    public void Save(AppPaths paths)
    {
        var temp = paths.SettingsFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, paths.SettingsFile, true);
    }

    public static double ClampZoom(double zoom) =>
        double.IsFinite(zoom) ? Math.Clamp(Math.Round(zoom, 2), MinZoom, MaxZoom) : DefaultZoom;
}
