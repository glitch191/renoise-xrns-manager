using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NAudio.Wave;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Rendering;

namespace RenoiseXrnsManager.Tests;

/// <summary>The queue with a stand-in for Renoise and its tool. It follows the protocol of renoise-tool/main.lua.</summary>
public sealed class RenderTests : IDisposable
{
    private readonly TestLibrary _library = new();
    private readonly Settings _settings = new() { ResponseTimeoutSeconds = 1, PluginDelaySeconds = 0 };
    private readonly FakeRenoise _renoise;
    private readonly RenderQueue _queue;
    private string Bridge => Path.Combine(_library.Paths.DataDir, "bridge");

    public RenderTests()
    {
        _renoise = new FakeRenoise(Bridge) { IsRunning = true };
        _queue = NewQueue();
    }

    public void Dispose()
    {
        _queue.Shutdown();
        _renoise.Dispose();
        _library.Dispose();
    }

    private RenderQueue NewQueue() => new(_library.Database, _settings, _renoise, Bridge, Recycle);

    private string RecycledFile => Path.Combine(_library.Paths.DataDir, "recycled.wav");
    private void Recycle(string file) => File.Move(file, RecycledFile);

    private long[] AddSongs(params string[] names)
    {
        foreach (var name in names) _library.AddSong(name);
        _library.Sync();
        return [.. names.Select(n => _library.Song(n).Id)];
    }

    private RenderJob Job(long songId) => _queue.Snapshot.Jobs.Single(j => j.SongId == songId);
    private Task UntilStopped(double seconds = 15) => TestLibrary.WaitUntil(() => !_queue.Snapshot.IsRunning, seconds);
    private string[] MusicFiles() => [.. Directory.GetFiles(_library.Music, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_library.Music, f)).Order(StringComparer.Ordinal)];
    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    [Fact]
    public async Task Batch_continues_after_a_failure_and_leaves_songs_unchanged()
    {
        var ids = AddSongs("L'été à venir.xrns", "Broken.xrns", @"Sub\Plain.xrns", "Silent.xrns");
        var before = Directory.GetFiles(_library.Music, "*.xrns", SearchOption.AllDirectories).ToDictionary(f => f, Hash);
        _renoise.IsRunning = false; // the queue starts Renoise
        File.SetAttributes(_library.File("Silent.xrns"), FileAttributes.ReadOnly);
        _queue.Add(ids, false);
        _queue.Start();
        await UntilStopped();

        Assert.Equal(1, _renoise.Starts);
        Assert.Equal(RenderState.Done, Job(ids[0]).State);
        Assert.Equal((RenderState.Failed, "Test failure"), (Job(ids[1]).State, Job(ids[1]).Message));
        Assert.Equal(RenderState.Done, Job(ids[2]).State);
        Assert.Equal(RenderState.Done, Job(ids[3]).State);
        Assert.Contains("silent", Job(ids[3]).Message);
        Assert.Equal(before, Directory.GetFiles(_library.Music, "*.xrns", SearchOption.AllDirectories).ToDictionary(f => f, Hash));
        Assert.Equal(new[] { "Broken.xrns", "L'été à venir.wav", "L'été à venir.xrns", "Silent.wav", "Silent.xrns", @"Sub\Plain.wav", @"Sub\Plain.xrns" }.Order(StringComparer.Ordinal), MusicFiles());
        Assert.True(_renoise.Finished);
        File.SetAttributes(_library.File("Silent.xrns"), FileAttributes.Normal);
        Assert.Empty(Directory.GetFiles(Bridge, "*", SearchOption.AllDirectories));

        _renoise.FailOn = "";
        _queue.Retry([Job(ids[1]).Id]);
        _queue.Start();
        await UntilStopped();
        Assert.Equal(RenderState.Done, Job(ids[1]).State);
    }

    [Fact]
    public async Task Exchange_files_are_removed_while_the_tool_reads_them()
    {
        var folder = Path.Combine(_library.Paths.DataDir, "other bridge");
        using var bridge = new RenoiseBridge(folder);
        bridge.Send("finish");
        var request = Path.Combine(folder, "request.txt");
        var reading = new FileStream(request, FileMode.Open, FileAccess.Read, FileShare.Read);
        var removal = Task.Run(bridge.RemoveFiles, TestContext.Current.CancellationToken);
        await Task.Delay(60, TestContext.Current.CancellationToken);
        reading.Dispose();
        await removal;
        Assert.False(File.Exists(request));
    }

    [Fact]
    public async Task Existing_wav_is_only_replaced_when_asked()
    {
        var ids = AddSongs("One.xrns", "Two.xrns", "Three.xrns");
        var old = _library.AddWav("One.wav");
        _library.AddWav("Two.wav");
        var content = Hash(old);
        _renoise.BeforeDone = song => { if (song.Contains("Three")) File.WriteAllText(_library.File("Three.wav"), "from elsewhere"); };
        _queue.Add([ids[0], ids[2]], false);
        _queue.Add([ids[1]], true);
        _queue.Start();
        await UntilStopped();

        Assert.Equal(RenderState.Failed, Job(ids[0]).State);
        Assert.Equal(content, Hash(old));
        Assert.Equal(RenderState.Done, Job(ids[1]).State);
        Assert.NotEqual(content, Hash(_library.File("Two.wav")));
        Assert.Equal(content, Hash(RecycledFile));
        Assert.Equal(RenderState.Failed, Job(ids[2]).State); // appeared during the render
        Assert.Equal("from elsewhere", File.ReadAllText(_library.File("Three.wav")));
    }

    [Fact]
    public async Task Broken_output_never_reaches_the_music_folder()
    {
        var ids = AddSongs("One.xrns", "Two.xrns");
        var old = _library.AddWav("Two.wav");
        _renoise.Corrupt = true;
        _queue.Add([ids[0]], false);
        _queue.Add([ids[1]], true);
        _queue.Start();
        await UntilStopped();
        Assert.All(_queue.Snapshot.Jobs, j => Assert.Equal(RenderState.Failed, j.State));
        Assert.All(_queue.Snapshot.Jobs, j => Assert.NotEmpty(j.Message));
        Assert.Equal(["One.xrns", "Two.wav", "Two.xrns"], MusicFiles());
        Assert.Equal(64, new FileInfo(old).Length);
    }

    [Fact]
    public async Task Cancel_stops_the_current_song_and_removes_the_waiting_ones()
    {
        var ids = AddSongs("One.xrns", "Two.xrns", "Three.xrns");
        _renoise.HoldRender = true;
        _queue.Add(ids, false);
        _queue.Start();
        await TestLibrary.WaitUntil(() => Job(ids[0]) is { State: RenderState.Rendering, Progress: > 0 }, 10);
        _queue.Cancel(Job(ids[1]).Id);
        Assert.Equal(RenderState.Canceled, Job(ids[1]).State);
        _queue.CancelAll();
        await UntilStopped();
        Assert.All(_queue.Snapshot.Jobs, j => Assert.Equal(RenderState.Canceled, j.State));
        Assert.Empty(Directory.GetFiles(_library.Music, "*.wav"));
    }

    [Fact]
    public async Task Canceled_song_can_be_retried_during_the_same_run()
    {
        var ids = AddSongs("One.xrns", "Two.xrns");
        _renoise.HoldRender = true;
        _queue.Add(ids, false);
        _queue.Start();
        await TestLibrary.WaitUntil(() => Job(ids[0]).State == RenderState.Rendering, 10);
        _queue.Cancel(Job(ids[0]).Id);
        await TestLibrary.WaitUntil(() => Job(ids[1]).State == RenderState.Rendering, 10);
        Assert.Equal(RenderState.Canceled, Job(ids[0]).State);
        _queue.Retry([Job(ids[0]).Id]);
        _renoise.HoldRender = false;
        await UntilStopped();
        Assert.All(_queue.Snapshot.Jobs, j => Assert.Equal(RenderState.Done, j.State));
    }

    [Fact]
    public async Task Cancel_before_renoise_answers_ends_the_run_without_a_notice()
    {
        var ids = AddSongs("One.xrns");
        _renoise.Frozen = true;
        _queue.Add(ids, false);
        _queue.Start();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        _queue.CancelAll();
        await UntilStopped();
        Assert.Equal(RenderState.Canceled, Job(ids[0]).State);
        Assert.Null(_queue.Snapshot.Notice);
    }

    [Fact]
    public async Task Queue_takes_songs_that_are_added_while_a_run_ends()
    {
        var ids = AddSongs("One.xrns", "Two.xrns");
        var added = false;
        _renoise.BeforeFinish = () =>
        {
            if (added) return;
            added = true;
            _queue.Add([ids[1]], false);
            _queue.Start(); // as the button does. The run has not ended yet
        };
        _queue.Add([ids[0]], false);
        _queue.Start();
        await UntilStopped();
        Assert.True(added);
        Assert.All(_queue.Snapshot.Jobs, j => Assert.Equal(RenderState.Done, j.State));
        Assert.Null(_queue.Snapshot.Notice);
    }

    [Fact]
    public async Task Canceled_song_does_not_wait_again_when_the_run_is_interrupted()
    {
        var ids = AddSongs("One.xrns", "Two.xrns");
        _renoise.HoldRender = _renoise.IgnoreCancel = true;
        _queue.Add(ids, false);
        _queue.Start();
        await TestLibrary.WaitUntil(() => Job(ids[0]).State == RenderState.Rendering, 10);
        _queue.Cancel(Job(ids[0]).Id);
        _queue.Shutdown();
        Assert.Equal([RenderState.Canceled, RenderState.Waiting], NewQueue().Snapshot.Jobs.Select(j => j.State));
    }

    [Fact]
    public async Task Result_is_discarded_when_renoise_cannot_cancel()
    {
        var ids = AddSongs("One.xrns");
        _renoise.HoldRender = _renoise.IgnoreCancel = true;
        _queue.Add(ids, false);
        _queue.Start();
        await TestLibrary.WaitUntil(() => Job(ids[0]).State == RenderState.Rendering, 10);
        _queue.CancelAll();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(RenderState.Rendering, Job(ids[0]).State);
        _renoise.HoldRender = false;
        await UntilStopped();
        Assert.Equal(RenderState.Canceled, Job(ids[0]).State);
        Assert.Empty(Directory.GetFiles(_library.Music, "*.wav"));
    }

    [Fact]
    public async Task Silence_is_reported_and_the_queue_continues_afterwards()
    {
        var ids = AddSongs("One.xrns", "Two.xrns");
        _renoise.Frozen = true;
        _queue.Add(ids, false);
        _queue.Start();
        await TestLibrary.WaitUntil(() => _queue.Snapshot.Notice is not null, 15);
        Assert.All(_queue.Snapshot.Jobs, j => Assert.Equal(RenderState.Waiting, j.State));
        _renoise.Frozen = false;
        await UntilStopped();
        Assert.All(_queue.Snapshot.Jobs, j => Assert.Equal(RenderState.Done, j.State));
        Assert.Null(_queue.Snapshot.Notice);
    }

    [Fact]
    public async Task Closing_renoise_keeps_the_waiting_songs()
    {
        var ids = AddSongs("One.xrns", "Two.xrns");
        _renoise.HoldRender = true;
        _queue.Add(ids, false);
        _queue.Start();
        await TestLibrary.WaitUntil(() => Job(ids[0]).State == RenderState.Rendering, 10);
        _renoise.IsRunning = false;
        await UntilStopped();
        Assert.Equal((RenderState.Failed, RenderState.Waiting), (Job(ids[0]).State, Job(ids[1]).State));
        Assert.NotNull(_queue.Snapshot.Notice);
    }

    [Fact]
    public async Task Queue_survives_a_restart_and_does_not_start_by_itself()
    {
        var ids = AddSongs("One.xrns", "Two.xrns");
        _renoise.HoldRender = true;
        _queue.Add(ids, false);
        _queue.Add(ids, false); // no duplicates
        _queue.Start();
        await TestLibrary.WaitUntil(() => Job(ids[0]).State == RenderState.Rendering, 10);
        _queue.Shutdown();
        await TestLibrary.WaitUntil(() => _renoise.Finished, 5);
        var next = NewQueue();
        Assert.False(next.Snapshot.IsRunning);
        Assert.Equal(ids, next.Snapshot.Jobs.Select(j => j.SongId));
        Assert.All(next.Snapshot.Jobs, j => Assert.Equal(RenderState.Waiting, j.State));
    }

    [Fact]
    public async Task Wav_follows_a_song_renamed_during_its_render()
    {
        var ids = AddSongs("Old name.xrns");
        _renoise.BeforeDone = _ =>
        {
            File.Move(_library.File("Old name.xrns"), _library.File("New name.xrns"));
            _library.Sync();
        };
        _queue.Add(ids, false);
        _queue.Start();
        await UntilStopped();
        Assert.Equal(["New name.wav", "New name.xrns"], MusicFiles());
    }

    [Fact]
    public async Task Only_one_application_can_use_the_tool()
    {
        var ids = AddSongs("One.xrns");
        using var other = new RenoiseBridge(Bridge);
        _queue.Add(ids, false);
        _queue.Start();
        await UntilStopped();
        Assert.Contains("Another copy", _queue.Snapshot.Notice);
        Assert.Equal(RenderState.Waiting, Job(ids[0]).State);
    }

    [Fact]
    public void Embedded_tool_is_complete_and_has_one_version()
    {
        using var archive = new System.IO.Compression.ZipArchive(RenoiseHost.OpenTool());
        Assert.Equal(["main.lua", "manifest.xml"], archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using var reader = new StreamReader(archive.GetEntry("main.lua")!.Open());
        var script = reader.ReadToEnd();
        Assert.Contains($"local VERSION = \"{RenoiseHost.ToolVersion}\"", script);
        Assert.Contains($"local PROTOCOL = {RenoiseBridge.Protocol}\n", script.Replace("\r\n", "\n"));
    }

    private sealed class FakeRenoise : IRenoiseHost, IDisposable
    {
        private readonly string _bridge;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private int _beat;

        public FakeRenoise(string bridge)
        {
            _bridge = bridge;
            _loop = Task.Run(LoopAsync);
        }

        public volatile bool Frozen, HoldRender, IgnoreCancel, Corrupt, Finished;
        private volatile bool _running;
        public bool IsRunning { get => _running; set => _running = value; }
        public string FailOn { get; set; } = "Broken";
        public int Starts { get; private set; }
        public Action<string>? BeforeDone { get; set; }
        public Action? BeforeFinish { get; set; }

        public void Start() { Starts++; IsRunning = true; }

        private async Task LoopAsync()
        {
            string state = "ready", message = "", jobId = "0", session = "";
            var progress = 0.0;
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(30);
                if (Frozen || !IsRunning || Request() is not { } request) continue;
                if (request["session"] != session)
                {
                    if (request["command"] == "finish") continue;
                    (session, state, jobId, Finished) = (request["session"], "ready", "0", false);
                }
                switch (request["command"])
                {
                    case "finish":
                        BeforeFinish?.Invoke();
                        Reply(session, "finished", "0", 0, "");
                        session = "";
                        Finished = true;
                        continue;
                    case "render" when request["job"] != jobId:
                        (jobId, state, message, progress) = (request["job"], "loading", "", 0);
                        // Like Renoise, which saves the copy before it opens the next song.
                        try { File.AppendAllText(Path.Combine(_bridge, "output", $"{session}-{jobId}.xrns"), "saved"); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (state, message) = ("failed", e.Message); }
                        break;
                    case "render" or "cancel" when state == "loading": state = "rendering"; break;
                    case "render" or "cancel" when state == "rendering":
                        progress = Math.Min(progress + 0.25, 0.9);
                        if (request["command"] == "cancel" && !IgnoreCancel) { state = "canceled"; break; }
                        if (HoldRender) break;
                        var song = request.GetValueOrDefault("name", "");
                        if (FailOn.Length > 0 && song.Contains(FailOn)) { (state, message) = ("failed", "Test failure"); break; }
                        WriteOutput(Path.Combine(_bridge, "output", $"{session}-{jobId}.wav"), song);
                        BeforeDone?.Invoke(song);
                        state = "done";
                        break;
                }
                Reply(session, state, jobId, progress, message);
            }
        }

        private void WriteOutput(string file, string song)
        {
            if (Corrupt) File.WriteAllBytes(file, new byte[100]);
            else if (song.Contains("Silent")) { using var writer = new WaveFileWriter(file, new WaveFormat(44100, 24, 2)); writer.Write(new byte[44100 * 6], 0, 44100 * 6); }
            else AudioTests.WriteTone(file, new WaveFormat(44100, 24, 2), 0.5);
        }

        private Dictionary<string, string>? Request()
        {
            try
            {
                var values = File.ReadAllLines(Path.Combine(_bridge, "request.txt")).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
                return values.ContainsKey("end") ? values : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        private void Reply(string session, string state, string job, double progress, string message)
        {
            var text = string.Create(CultureInfo.InvariantCulture,
                $"protocol={RenoiseBridge.Protocol}\nversion=1.1\nsession={session}\nbeat={++_beat}\nstate={state}\njob={job}\nprogress={progress}\nmessage={message}\nend=1\n");
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try { File.WriteAllText(Path.Combine(_bridge, "reply.txt"), text, new UTF8Encoding(false)); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(5); }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _loop.Wait(2000);
            _stop.Dispose();
        }
    }
}
