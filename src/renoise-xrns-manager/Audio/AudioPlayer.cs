using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RenoiseXrnsManager.Audio;

public enum PlayerState { Stopped, Playing, Paused }

/// <summary>Plays one WAV at a time. File and device access happen on background threads.</summary>
public sealed class AudioPlayer : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WavSampleSource? _source;
    private VolumeSampleProvider? _volumeProvider;
    private WasapiPlayer? _output;
    private TimeSpan _offset; // file position minus device clock position
    private int _request;
    private float _volume = 0.8f;
    private volatile bool _loop;

    /// <summary>Raised on a background thread when the state changes.</summary>
    public event Action? StateChanged;
    /// <summary>Raised on a background thread with a message for the user.</summary>
    public event Action<string>? Failed;

    public PlayerState State { get; private set; }
    public string? File { get; private set; }
    public TimeSpan Duration { get; private set; }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = value;
            // A squared curve follows perceived loudness more closely than a linear one.
            if (_volumeProvider is { } provider) provider.Volume = value * value;
        }
    }

    /// <summary>Starts the WAV again at its end. Can be changed during playback.</summary>
    public bool Loop
    {
        get => _loop;
        set
        {
            _loop = value;
            if (_source is { } source) source.Loop = value;
        }
    }

    /// <summary>Position from the clock of the audio device.</summary>
    public TimeSpan Position
    {
        get
        {
            var output = _output;
            if (output is null || State == PlayerState.Stopped) return TimeSpan.Zero;
            try
            {
                var position = Clock(output) + _offset;
                var loops = _source?.Loops ?? 0;
                position -= loops * Duration;
                // The samples are read a little before they are heard, so the last return to the start may still be ahead.
                for (; position < TimeSpan.Zero && loops > 0; loops--) position += Duration;
                return position < TimeSpan.Zero ? TimeSpan.Zero : position > Duration ? Duration : position;
            }
            catch (Exception) { return TimeSpan.Zero; } // the device was just released
        }
    }

    private static TimeSpan Clock(WasapiPlayer output) =>
        TimeSpan.FromSeconds((double)output.GetPosition() / output.OutputWaveFormat.AverageBytesPerSecond);

    /// <param name="start">Where to start, from 0 (beginning) to 1 (end).</param>
    public Task PlayAsync(string file, double start = 0)
    {
        var request = Interlocked.Increment(ref _request);
        return RunAsync(() =>
        {
            if (request != _request) return; // the user already moved on
            Release();
            try
            {
                _source = new WavSampleSource(file) { Loop = _loop };
                Duration = _source.Duration;
                var position = Duration * Math.Clamp(start, 0, 1);
                if (start > 0) _source.Seek(position);
                _volumeProvider = new VolumeSampleProvider(_source) { Volume = _volume * _volume };
                var output = new WasapiPlayerBuilder().WithSharedMode().WithEventSync().WithLatency(100).Build();
                _output = output;
                output.PlaybackStopped += (_, e) => OnStopped(output, e.Exception);
                output.Init(new SampleToWaveProvider(_volumeProvider));
                _offset = position;
                output.Play();
                File = file;
                SetState(PlayerState.Playing);
            }
            catch (Exception e)
            {
                Data.Log.Error("Playing a WAV", e);
                Release();
                SetState(PlayerState.Stopped);
                Failed?.Invoke(e switch
                {
                    FileNotFoundException or DirectoryNotFoundException => "The WAV no longer exists.",
                    NotSupportedException => e.Message,
                    FormatException or InvalidDataException or EndOfStreamException => "The WAV is damaged or incomplete. Render it again.",
                    IOException => "The WAV cannot be opened now because another program is using it. Try again in a moment.",
                    _ => "Playback failed. Check that an audio output device is available. " + e.Message,
                });
            }
        });
    }

    public Task TogglePauseAsync() => RunAsync(() =>
    {
        if (_output is null) return;
        if (State == PlayerState.Playing) { _output.Pause(); SetState(PlayerState.Paused); }
        else if (State == PlayerState.Paused) { _output.Play(); SetState(PlayerState.Playing); }
    });

    public Task SeekAsync(TimeSpan position) => RunAsync(() =>
    {
        if (_source is null || _output is null) return;
        _source.Seek(position);
        _offset = position - Clock(_output);
    });

    public Task StopAsync()
    {
        Interlocked.Increment(ref _request);
        return RunAsync(() => { Release(); SetState(PlayerState.Stopped); });
    }

    private void OnStopped(WasapiPlayer output, Exception? error) => _ = RunAsync(() =>
    {
        if (output != _output) return; // stopped on purpose
        Release();
        SetState(PlayerState.Stopped);
        if (error is null) return;
        Data.Log.Error("Audio output", error);
        Failed?.Invoke("Playback stopped because the audio output device is no longer available.");
    });

    private Task RunAsync(Action action) => Task.Run(async () =>
    {
        await _gate.WaitAsync();
        try { action(); }
        catch (Exception e) { Data.Log.Error("Audio", e); }
        finally { _gate.Release(); }
    });

    private void SetState(PlayerState state)
    {
        State = state;
        if (state == PlayerState.Stopped) { File = null; Duration = TimeSpan.Zero; }
        StateChanged?.Invoke();
    }

    private void Release()
    {
        var output = _output;
        _output = null;
        try { output?.Dispose(); } catch (Exception e) { Data.Log.Error("Releasing the audio device", e); }
        _source?.Dispose();
        _source = null;
        _volumeProvider = null;
    }

    public void Dispose()
    {
        _gate.Wait(TimeSpan.FromSeconds(2));
        Release();
    }
}
