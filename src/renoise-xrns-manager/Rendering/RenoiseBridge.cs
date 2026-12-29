using System.Globalization;
using System.Text;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Rendering;

/// <summary>Last answer of the Renoise tool. Beat changes with every answer.</summary>
public sealed record ToolReply(int Protocol, string Version, string Session, long Beat, string State, long Job, double? Progress, string Message);

/// <summary>
/// Exchanges two small text files with the Renoise tool, see renoise-tool/main.lua. The folder is the same for every
/// data folder because the tool only knows this one, so a lock file keeps a second application out.
/// </summary>
public sealed class RenoiseBridge : IDisposable
{
    public const int Protocol = 2;
    private readonly string _request, _reply, _output;
    private readonly FileStream _lock;
    private (string Command, long Job, IReadOnlyList<(string, string)> Fields) _last = ("hello", 0, []);

    /// <exception cref="IOException">Another application uses the folder.</exception>
    public RenoiseBridge(string folder)
    {
        _request = Path.Combine(folder, "request.txt");
        _reply = Path.Combine(folder, "reply.txt");
        _output = Path.Combine(folder, "output");
        Directory.CreateDirectory(_output);
        _lock = new FileStream(Path.Combine(folder, "app.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        ClearOutput(); // files left behind, for example after a crash
        TryDelete(_reply);
    }

    /// <summary>Built from the same environment variable as in the tool, so both always look in the same place.</summary>
    public static string DefaultFolder => Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", AppPaths.AppName, "bridge");

    public string Session { get; } = Guid.NewGuid().ToString("N");

    public string OutputFile(long job) => Path.Combine(_output, string.Create(CultureInfo.InvariantCulture, $"{Session}-{job}.wav"));

    /// <summary>
    /// Copies the song for the tool, which only opens copies. The original can then neither be changed nor make
    /// Renoise ask whether to save it.
    /// </summary>
    public void CopySong(string song, long job)
    {
        var copy = Path.ChangeExtension(OutputFile(job), ".xrns");
        File.Copy(song, copy, true);
        File.SetAttributes(copy, FileAttributes.Normal); // a read only song would give a copy that cannot be saved
    }

    public void Send(string command, long job = 0, params (string Key, string Value)[] fields)
    {
        _last = (command, job, fields);
        Repeat();
    }

    /// <summary>Writes the last request with the current time. The tool stops when the time gets old.</summary>
    public void Repeat()
    {
        var text = new StringBuilder();
        void Line(string key, string value) => text.Append(key).Append('=').Append(value).Append('\n');
        Line("protocol", Protocol.ToString(CultureInfo.InvariantCulture));
        Line("session", Session);
        Line("time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        Line("command", _last.Command);
        Line("job", _last.Job.ToString(CultureInfo.InvariantCulture));
        foreach (var (key, value) in _last.Fields) Line(key, value);
        Line("end", "1");
        var temp = _request + ".tmp";
        File.WriteAllText(temp, text.ToString(), new UTF8Encoding(false));
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(temp, _request, true); return; }
            catch (Exception e) when (attempt < 50 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(10); } // the tool is reading it
        }
    }

    /// <summary>Returns null when there is no complete answer to this session.</summary>
    public ToolReply? Read()
    {
        try
        {
            using var stream = new FileStream(_reply, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var values = new Dictionary<string, string>();
            while (reader.ReadLine() is { } line)
                if (line.IndexOf('=') is > 0 and var i) values[line[..i]] = line[(i + 1)..];
            string Get(string key) => values.GetValueOrDefault(key, "");
            if (Get("end") != "1" || Get("session") != Session) return null;
            _ = int.TryParse(Get("protocol"), CultureInfo.InvariantCulture, out var protocol);
            _ = long.TryParse(Get("beat"), CultureInfo.InvariantCulture, out var beat);
            _ = long.TryParse(Get("job"), CultureInfo.InvariantCulture, out var job);
            double? progress = double.TryParse(Get("progress"), CultureInfo.InvariantCulture, out var p) ? Math.Clamp(p, 0, 1) : null;
            return new ToolReply(protocol, Get("version"), Session, beat, Get("state"), job, progress, Get("message"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void RemoveFiles()
    {
        TryDelete(_request);
        TryDelete(_reply);
        ClearOutput();
    }

    private void ClearOutput()
    {
        foreach (var file in Directory.GetFiles(_output)) TryDelete(file);
    }

    private static void TryDelete(string file)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.Delete(file); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20) { Log.Error("Removing " + Path.GetFileName(file), e); return; }
                Thread.Sleep(10); // the tool is reading it
            }
        }
    }

    public void Dispose() => _lock.Dispose();
}
