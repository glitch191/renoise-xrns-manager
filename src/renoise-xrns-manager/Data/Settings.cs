using System.Text.Json;

namespace RenoiseXrnsManager.Data;

public enum CloseBehavior { Quit, KeepInNotificationArea }

public enum SongOrder { Manual, NameUp, NameDown, Newest, Oldest, BpmUp, BpmDown, Largest, Smallest }

/// <summary>Order and cards of a column. Null means: the same as the board.</summary>
public sealed record ColumnLayout(SongOrder? Order = null, bool? Compact = null);

public sealed class Settings
{
    public const double DefaultZoom = 1.25, MinZoom = 1.0, MaxZoom = 2.0;

    /// <summary>0 in files written before version 1.3, whose default volume was 80%.</summary>
    public int Format { get; set; }
    /// <summary>Empty until the user has chosen a folder.</summary>
    public List<string> MusicFolders { get; set; } = [];
    /// <summary>The first one. Only written for versions before 1.2, which knew a single folder, and read from their settings.</summary>
    public string? MusicFolder { get; set; }
    /// <summary>Names or relative paths of sub folders that are not scanned.</summary>
    public List<string> ExcludedFolders { get; set; } = ["User Library"];
    public double Zoom { get; set; } = DefaultZoom;
    public double Volume { get; set; } = 1;
    /// <summary>Selecting a song plays its WAV.</summary>
    public bool AutoPlay { get; set; }
    public bool Loop { get; set; }
    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.Quit;
    /// <summary>The last choice. Null means: not decided yet, see StartupEntry.Prepare. Windows keeps the entry itself.</summary>
    public bool? StartWithWindows { get; set; }
    public bool ListView { get; set; }
    public bool GroupByTag { get; set; }
    public string SortColumn { get; set; } = "Name";
    public bool SortDescending { get; set; }
    /// <summary>Null means: decided by the window width.</summary>
    public bool? ShowFolders { get; set; }
    public bool? ShowDetails { get; set; }
    public List<int> CollapsedColumns { get; set; } = [];
    public SongOrder BoardOrder { get; set; } = SongOrder.NameUp;
    public bool CompactCards { get; set; }
    /// <summary>By status id. Only columns that differ from the board.</summary>
    public Dictionary<int, ColumnLayout> ColumnLayouts { get; set; } = [];
    /// <summary>Null means: the program associated with .xrns files.</summary>
    public string? RenoisePath { get; set; }
    public int RenderSampleRate { get; set; } = 44100;
    public int RenderBitDepth { get; set; } = 24;
    public string RenderInterpolation { get; set; } = "precise";
    /// <summary>Time given to plugins between loading and rendering.</summary>
    public int PluginDelaySeconds { get; set; } = 5;
    /// <summary>Silence of Renoise after which the user is told to look at it.</summary>
    public int ResponseTimeoutSeconds { get; set; } = 120;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    // The values Renoise accepts.
    public static readonly int[] SampleRates = [22050, 44100, 48000, 88200, 96000, 192000];
    public static readonly int[] BitDepths = [16, 24, 32];
    public static readonly string[] Interpolations = ["default", "precise"];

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
            settings.MusicFolders = [.. (settings.MusicFolders ?? []).Where(f => !string.IsNullOrWhiteSpace(f))];
            if (settings.MusicFolders.Count == 0 && !string.IsNullOrWhiteSpace(settings.MusicFolder)) settings.MusicFolders.Add(settings.MusicFolder);
            settings.ColumnLayouts = (settings.ColumnLayouts ?? []).Where(p => p.Value is not null).ToDictionary();
            settings.Zoom = ClampZoom(settings.Zoom);
            if (settings.Format < 1 && settings.Volume == 0.8) settings.Volume = 1; // the former default, not a choice
            settings.Volume = Math.Clamp(settings.Volume, 0, 1);
            if (!SampleRates.Contains(settings.RenderSampleRate)) settings.RenderSampleRate = 44100;
            if (!BitDepths.Contains(settings.RenderBitDepth)) settings.RenderBitDepth = 24;
            if (!Interpolations.Contains(settings.RenderInterpolation)) settings.RenderInterpolation = "precise";
            settings.PluginDelaySeconds = Math.Clamp(settings.PluginDelaySeconds, 0, 600);
            settings.ResponseTimeoutSeconds = Math.Clamp(settings.ResponseTimeoutSeconds, 10, 3600);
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
        MusicFolder = MusicFolders.FirstOrDefault();
        Format = 1;
        var temp = paths.SettingsFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, paths.SettingsFile, true);
    }

    public static double ClampZoom(double zoom) =>
        double.IsFinite(zoom) ? Math.Clamp(Math.Round(zoom, 2), MinZoom, MaxZoom) : DefaultZoom;
}
