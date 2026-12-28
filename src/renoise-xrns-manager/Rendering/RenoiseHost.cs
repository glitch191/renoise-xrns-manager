using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Rendering;

/// <summary>What the queue needs to know about the Renoise program.</summary>
public interface IRenoiseHost
{
    bool IsRunning { get; }
    void Start();
}

public enum ToolState { RenoiseNotFound, NotInstalled, OtherVersion, Installed }

/// <summary>Finds Renoise through the .xrns file association or the user's choice. Never closes it.</summary>
public sealed class RenoiseHost(Settings settings) : IRenoiseHost
{
    public const string ToolFileName = "com.glitch191.RenoiseXrnsManager.xrnx";
    private const string ToolResource = "renoise-tool.xrnx";

    /// <summary>Full path of Renoise.exe, or null.</summary>
    public string? Executable
    {
        get
        {
            if (settings.RenoisePath is { Length: > 0 } chosen) return File.Exists(chosen) ? chosen : null;
            var associated = AssociatedProgram(".xrns");
            return associated is not null && Path.GetFileName(associated).StartsWith("Renoise", StringComparison.OrdinalIgnoreCase) && File.Exists(associated) ? associated : null;
        }
    }

    public bool IsRunning
    {
        get
        {
            if (Executable is not { } executable) return false;
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            foreach (var process in processes) process.Dispose();
            return processes.Length > 0;
        }
    }

    public void Start() => Run([]);

    /// <summary>Lets Renoise install the tool, as if the file had been double-clicked.</summary>
    public void InstallTool(string folder)
    {
        var file = Path.Combine(folder, ToolFileName);
        using (var source = OpenTool())
        using (var target = File.Create(file)) source.CopyTo(target);
        Run([file]);
    }

    private void Run(string[] arguments)
    {
        var executable = Executable ?? throw new FileNotFoundException("Renoise was not found. Choose it in Settings.");
        using var process = Process.Start(new ProcessStartInfo(executable, arguments) { WorkingDirectory = Path.GetDirectoryName(executable)! });
    }

    /// <summary>Compares the tool in the folder of this Renoise version with the one inside the application.</summary>
    public (ToolState State, string? InstalledVersion) GetToolState()
    {
        if (Executable is not { } executable) return (ToolState.RenoiseNotFound, null);
        var version = FileVersionInfo.GetVersionInfo(executable).ProductVersion;
        var manifest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Renoise", "V" + version, "Scripts", "Tools", ToolFileName, "manifest.xml");
        try
        {
            if (!File.Exists(manifest)) return (ToolState.NotInstalled, null);
            var installed = ReadVersion(XDocument.Load(manifest));
            return (installed == ToolVersion ? ToolState.Installed : ToolState.OtherVersion, installed);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return (ToolState.OtherVersion, null); }
    }

    public static string ToolVersion { get; } = ReadEmbeddedVersion();

    public static Stream OpenTool() => typeof(RenoiseHost).Assembly.GetManifestResourceStream(ToolResource)!;

    private static string ReadEmbeddedVersion()
    {
        using var archive = new ZipArchive(OpenTool());
        using var manifest = archive.GetEntry("manifest.xml")!.Open();
        return ReadVersion(XDocument.Load(manifest))!;
    }

    private static string? ReadVersion(XDocument manifest) => manifest.Root?.Element("Version")?.Value.Trim();

    private static string? AssociatedProgram(string extension)
    {
        const int noTruncate = 0x20, executable = 2;
        uint length = 1024;
        var buffer = new StringBuilder((int)length);
        return AssocQueryString(noTruncate, executable, extension, null, buffer, ref length) == 0 ? buffer.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
    private static extern int AssocQueryString(int flags, int kind, string association, string? extra, StringBuilder result, ref uint length);
}
