using System.Globalization;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Rendering;

public sealed record QueueSnapshot(IReadOnlyList<RenderJob> Jobs, bool IsRunning, string Activity, string? Notice)
{
    public int OpenCount => Jobs.Count(j => j.IsOpen);
}

/// <summary>
/// Renders songs one after the other through Renoise. The queue is stored, so closing the application or Renoise
/// loses nothing, but it only runs when the user starts it.
/// </summary>
public sealed class RenderQueue
{
    private const long MinimumFreeSpace = 1L << 30;
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromSeconds(5);

    private readonly Database _database;
    private readonly Settings _settings;
    private readonly IRenoiseHost _host;
    private readonly string _bridgeFolder;
    private readonly Action<string> _recycle;
    private readonly Lock _gate = new();
    private readonly HashSet<long> _cancelRequested = [];
    private List<RenderJob> _jobs;
    private Task _run = Task.CompletedTask;
    private bool _running, _quitting;
    private string _activity = "";
    private string? _notice;

    public RenderQueue(Database database, Settings settings, IRenoiseHost host, string bridgeFolder, Action<string>? recycle = null)
    {
        (_database, _settings, _host, _bridgeFolder) = (database, settings, host, bridgeFolder);
        _recycle = recycle ?? WavDelivery.MoveToRecycleBin;
        // Songs that were being rendered when the application ended wait again.
        _jobs = [.. database.GetRenderJobs().Select(j => j.IsActive ? j with { State = RenderState.Waiting } : j)];
    }

    /// <summary>Raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>A WAV was added or replaced.</summary>
    public event Action? WavReady;

    public QueueSnapshot Snapshot
    {
        get { lock (_gate) return new QueueSnapshot([.. _jobs], _running, _activity, _notice); }
    }

    // Changes made by the user

    /// <summary>Adds songs that are not waiting already. Older results of the same songs are removed.</summary>
    public void Add(IEnumerable<long> songIds, bool replace)
    {
        lock (_gate)
        {
            var open = _jobs.Where(j => j.IsOpen).Select(j => j.SongId).ToHashSet();
            var added = songIds.Distinct().Where(id => !open.Contains(id)).ToList();
            var old = _jobs.Where(j => added.Contains(j.SongId)).ToList();
            _database.DeleteRenderJobs(old.Select(j => j.Id));
            _database.AddRenderJobs(added, replace);
            var known = _jobs.Except(old).ToDictionary(j => j.Id);
            _jobs = [.. _database.GetRenderJobs().Select(j => known.GetValueOrDefault(j.Id, j))];
        }
        Changed?.Invoke();
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_running || _quitting || !_jobs.Any(j => j.State == RenderState.Waiting)) return;
            _running = true;
            _notice = null;
            _run = Task.Run(RunAsync);
        }
        Changed?.Invoke();
    }

    public void Cancel(long id) => CancelWhere(j => j.Id == id);
    public void CancelAll() => CancelWhere(_ => true);

    private void CancelWhere(Func<RenderJob, bool> selected)
    {
        lock (_gate)
        {
            foreach (var job in _jobs.Where(j => j.IsOpen && selected(j)).ToList())
                if (job.IsActive)
                {
                    _cancelRequested.Add(job.Id);
                    Replace(job with { Message = "Stopping. If Renoise cannot stop, the render ends first and its result is discarded." });
                }
                else Store(job with { State = RenderState.Canceled, Message = "" });
        }
        Changed?.Invoke();
    }

    public void Retry(IReadOnlyCollection<long> ids)
    {
        lock (_gate)
            foreach (var job in _jobs.Where(j => !j.IsOpen && ids.Contains(j.Id)).ToList())
            {
                _cancelRequested.Remove(job.Id);
                Store(job with { State = RenderState.Waiting, Message = "", Progress = null, StartedUtc = null });
            }
        Changed?.Invoke();
    }

    public void ClearFinished()
    {
        lock (_gate)
        {
            _database.DeleteRenderJobs(_jobs.Where(j => !j.IsOpen).Select(j => j.Id));
            _jobs = [.. _jobs.Where(j => j.IsOpen)];
        }
        Changed?.Invoke();
    }

    /// <summary>The application is closing. The current song goes back to the queue and the tool puts the first song back.</summary>
    public void Shutdown()
    {
        lock (_gate) _quitting = true;
        if (!_run.Wait(TimeSpan.FromSeconds(5))) Log.Write("The generation did not stop in time.");
    }

    // State

    private void Replace(RenderJob job)
    {
        var index = _jobs.FindIndex(j => j.Id == job.Id);
        if (index >= 0) _jobs[index] = job;
    }

    private void Store(RenderJob job)
    {
        Replace(job);
        _database.SaveRenderJobs([job]);
    }

    private void Update(long id, Func<RenderJob, RenderJob> change)
    {
        lock (_gate)
        {
            if (_jobs.Find(j => j.Id == id) is not { } job) return;
            var next = change(job);
            if (next == job) return;
            if (next.State != job.State) Store(next); else Replace(next);
        }
        Changed?.Invoke();
    }

    private void End(long id, RenderState state, string message = "") =>
        Update(id, j => j with { State = state, Message = message, Progress = null });

    private void SetActivity(string activity)
    {
        lock (_gate) { if (_activity == activity) return; _activity = activity; }
        Changed?.Invoke();
    }

    private void SetNotice(string? notice)
    {
        lock (_gate) { if (_notice == notice) return; _notice = notice; }
        Changed?.Invoke();
    }

    /// <summary>Returns false when the user canceled the song just before.</summary>
    private bool Begin(long id)
    {
        lock (_gate)
        {
            if (_jobs.Find(j => j.Id == id) is not { State: RenderState.Waiting } job) return false;
            Store(job with { State = RenderState.Loading, StartedUtc = DateTime.UtcNow });
        }
        Changed?.Invoke();
        return true;
    }

    private bool IsCancelRequested(long id) { lock (_gate) return _cancelRequested.Contains(id); }
    private bool IsQuitting { get { lock (_gate) return _quitting; } }

    private bool HasOpenJobs { get { lock (_gate) return _jobs.Any(j => j.IsOpen); } }

    // Generation

    /// <summary>Ends the run and leaves the waiting songs in the queue.</summary>
    private sealed class QueueStoppedException(string? notice) : Exception
    {
        /// <summary>Null when there is nothing to tell. Message always has a text.</summary>
        public string? Notice => notice;
    }

    private async Task RunAsync()
    {
        string? notice = null;
        try
        {
            using var bridge = OpenBridge();
            try
            {
                var link = new Link(bridge, this);
                await ConnectAsync(link);
                while (NextJob() is { } job) await RenderAsync(link, job);
                await FinishAsync(link);
            }
            finally
            {
                // The tool still has to read the last request when the application quits.
                if (!IsQuitting) bridge.RemoveFiles();
            }
        }
        catch (QueueStoppedException e) { notice = e.Notice; }
        catch (Exception e)
        {
            Log.Error("Generating WAV files", e);
            notice = "The generation stopped: " + e.Message;
        }
        lock (_gate)
        {
            foreach (var job in _jobs.Where(j => j.IsActive).ToList())
                Store(job with { State = _cancelRequested.Contains(job.Id) ? RenderState.Canceled : RenderState.Waiting, Message = "", Progress = null, StartedUtc = null });
            _cancelRequested.Clear();
            (_activity, _notice) = ("", notice);
            // Songs that were added while the tool put back the first song.
            _running = notice is null && !_quitting && _jobs.Any(j => j.State == RenderState.Waiting);
            if (_running) _run = Task.Run(RunAsync);
        }
        Changed?.Invoke();
    }

    private RenoiseBridge OpenBridge()
    {
        try { return new RenoiseBridge(_bridgeFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Opening the bridge folder", e);
            throw new QueueStoppedException("Another copy of the application is generating WAV files. Wait until it has finished.");
        }
    }

    private RenderJob? NextJob()
    {
        lock (_gate) return _quitting ? null : _jobs.Find(j => j.State == RenderState.Waiting);
    }

    /// <summary>Reads answers, keeps the request fresh and notices when Renoise is silent or gone.</summary>
    private sealed class Link(RenoiseBridge bridge, RenderQueue queue)
    {
        private long _beat = -1, _heard = Environment.TickCount64, _sent = Environment.TickCount64;

        public RenoiseBridge Bridge => bridge;
        public TimeSpan Silence => TimeSpan.FromMilliseconds(Environment.TickCount64 - _heard);

        public void Send(string command, long job = 0, params (string, string)[] fields)
        {
            bridge.Send(command, job, fields);
            _sent = _heard = Environment.TickCount64;
        }

        /// <summary>Returns only new answers.</summary>
        public async Task<ToolReply?> NextAsync()
        {
            await Task.Delay(Poll);
            if (Environment.TickCount64 - _sent > RepeatInterval.TotalMilliseconds)
            {
                bridge.Repeat();
                _sent = Environment.TickCount64;
            }
            if (bridge.Read() is not { } reply || reply.Beat == _beat) return null;
            _beat = reply.Beat;
            _heard = Environment.TickCount64;
            queue.SetNotice(null);
            return reply;
        }
    }

    private async Task ConnectAsync(Link link)
    {
        var started = !_host.IsRunning;
        if (started)
        {
            SetActivity("Starting Renoise");
            _host.Start();
        }
        else SetActivity("Connecting to Renoise");
        link.Send("hello");
        var patience = TimeSpan.FromSeconds(started ? Math.Max(60, _settings.ResponseTimeoutSeconds) : Math.Min(10, _settings.ResponseTimeoutSeconds));
        while (true)
        {
            if (await link.NextAsync() is { } reply)
            {
                if (reply.State == "incompatible" || reply.Protocol != RenoiseBridge.Protocol)
                    throw new QueueStoppedException($"The Renoise tool has version {reply.Version}, which does not work with this application. Install the tool again in Settings.");
                return;
            }
            if (IsQuitting || !HasOpenJobs) throw new QueueStoppedException(null);
            if (link.Silence <= patience) continue;
            if (!_host.IsRunning) throw new QueueStoppedException("Renoise is not running. Press Start to try again.");
            SetNotice("Renoise does not answer. Look at Renoise: a dialog may be open, or the tool is not installed or not enabled (Tools > Tool Browser). The generation continues as soon as it answers.");
        }
    }

    private async Task RenderAsync(Link link, RenderJob job)
    {
        var song = _database.GetSongs().Find(s => s.Id == job.SongId);
        if (song is null || song.IsMissing || !File.Exists(song.Path)) { End(job.Id, RenderState.Failed, "The .xrns file no longer exists."); return; }
        if (!job.Replace && File.Exists(WavPath(song))) { End(job.Id, RenderState.Failed, "A WAV already exists. It was left untouched."); return; }
        CheckFreeSpace(link.Bridge.OutputFile(job.Id));
        CheckFreeSpace(song.Path);

        try { link.Bridge.CopySong(song.Path, job.Id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Copying a song", e);
            End(job.Id, RenderState.Failed, "The .xrns file could not be read: " + e.Message);
            return;
        }

        if (!Begin(job.Id)) return;
        SetActivity("Generating");
        string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
        link.Send("render", job.Id, ("name", Path.GetFileNameWithoutExtension(song.Path)), ("sample_rate", Number(_settings.RenderSampleRate)), ("bit_depth", Number(_settings.RenderBitDepth)),
            ("interpolation", _settings.RenderInterpolation), ("plugin_delay", Number(_settings.PluginDelaySeconds)));

        var output = link.Bridge.OutputFile(job.Id);
        var cancelSent = false;
        while (true)
        {
            var reply = await link.NextAsync();
            if (IsQuitting)
            {
                link.Send("finish");
                throw new QueueStoppedException(null);
            }
            if (!cancelSent && IsCancelRequested(job.Id))
            {
                cancelSent = true;
                link.Send("cancel", job.Id);
            }
            if (reply is null)
            {
                if (link.Silence.TotalSeconds > 3 && !_host.IsRunning)
                {
                    if (IsCancelRequested(job.Id)) End(job.Id, RenderState.Canceled);
                    else End(job.Id, RenderState.Failed, "Renoise was closed before the end of this render.");
                    TryDelete(output);
                    throw new QueueStoppedException("Renoise was closed. Press Start to continue with the waiting songs.");
                }
                if (link.Silence.TotalSeconds > _settings.ResponseTimeoutSeconds)
                    SetNotice($"Renoise has not answered for {Time(link.Silence)}. Look at Renoise: it may be loading a large song or showing a dialog. The generation continues as soon as it answers.");
                continue;
            }
            if (reply.Job != job.Id) continue;
            switch (reply.State)
            {
                case "loading" or "waiting":
                    Update(job.Id, j => j with { State = RenderState.Loading });
                    break;
                case "rendering":
                    Update(job.Id, j => j with { State = RenderState.Rendering, Progress = reply.Progress });
                    break;
                case "done":
                    if (IsCancelRequested(job.Id)) End(job.Id, RenderState.Canceled);
                    else Deliver(job, output);
                    TryDelete(output);
                    return;
                case "canceled":
                    End(job.Id, RenderState.Canceled);
                    TryDelete(output);
                    return;
                case "failed":
                    End(job.Id, IsCancelRequested(job.Id) ? RenderState.Canceled : RenderState.Failed, reply.Message);
                    TryDelete(output);
                    return;
            }
        }
    }

    private void Deliver(RenderJob job, string output)
    {
        try
        {
            var (_, silent) = WavDelivery.Inspect(output);
            // The song may have been renamed or moved in the meantime.
            var song = _database.GetSongs().Find(s => s.Id == job.SongId);
            if (song is null || song.IsMissing || !File.Exists(song.Path)) { End(job.Id, RenderState.Failed, "The .xrns file no longer exists."); return; }
            WavDelivery.Place(output, WavPath(song), job.Replace ? _recycle : null);
            End(job.Id, RenderState.Done, silent ? "The WAV is completely silent. Check the song and its plugins in Renoise." : "");
            WavReady?.Invoke();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException)
        {
            Log.Error("Storing a rendered WAV", e);
            End(job.Id, RenderState.Failed, e.Message);
        }
    }

    private async Task FinishAsync(Link link)
    {
        SetActivity("Putting back the song that was open in Renoise");
        link.Send("finish");
        while (!IsQuitting && link.Silence.TotalSeconds < 60)
        {
            if (await link.NextAsync() is { State: "finished" }) return;
            if (!_host.IsRunning) return;
        }
    }

    private static string WavPath(Song song) => Path.ChangeExtension(song.Path, ".wav");

    private static void CheckFreeSpace(string path)
    {
        if (Path.GetPathRoot(Path.GetFullPath(path)) is not { Length: > 0 } root || root.StartsWith(@"\\", StringComparison.Ordinal)) return;
        if (new DriveInfo(root).AvailableFreeSpace < MinimumFreeSpace)
            throw new QueueStoppedException($"Less than 1 GB is free on {root} The waiting songs stay in the queue.");
    }

    private static string Time(TimeSpan time) => time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes} min {time.Seconds} s" : $"{(int)time.TotalSeconds} s";

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Removing a temporary WAV", e); }
    }
}
