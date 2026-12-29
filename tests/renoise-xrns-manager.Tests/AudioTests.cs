using NAudio.Wave;
using RenoiseXrnsManager.Audio;

namespace RenoiseXrnsManager.Tests;

public sealed class AudioTests : IDisposable
{
    private readonly TestLibrary _library = new();
    public void Dispose() => _library.Dispose();

    /// <summary>Writes a 440 Hz tone at half level.</summary>
    internal static void WriteTone(string path, WaveFormat format, double seconds)
    {
        using var writer = new WaveFileWriter(path, format);
        for (var i = 0; i < (int)(seconds * format.SampleRate); i++)
            for (var channel = 0; channel < format.Channels; channel++)
                writer.WriteSample((float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / format.SampleRate)));
    }

    public static TheoryData<int, bool, bool> Formats => new()
    {
        { 16, false, false }, { 24, false, false }, { 32, false, false }, { 32, true, false }, { 16, false, true }, { 24, false, true }, { 32, true, true },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Reads_every_supported_format(int bits, bool isFloat, bool extensible)
    {
        var path = _library.File("tone.wav");
        WaveFormat plain = isFloat ? WaveFormat.CreateIeeeFloatWaveFormat(44100, 2) : new WaveFormat(44100, bits, 2);
        if (extensible)
        {
            var temp = _library.File("plain.wav");
            WriteTone(temp, plain, 1);
            using var reader = new WaveFileReader(temp);
            using var writer = new WaveFileWriter(path, new WaveFormatExtensible(44100, bits, 2, isFloat, bits, 3));
            var block = new byte[plain.BlockAlign * 1024];
            for (int n; (n = reader.Read(block, 0, block.Length)) > 0;) writer.Write(block, 0, n);
        }
        else WriteTone(path, plain, 1);

        Assert.Equal(new WavFormat(44100, bits, isFloat), WavFormat.Read(path));
        using var source = new WavSampleSource(path);
        Assert.Equal(1, source.Duration.TotalSeconds, 2);
        var buffer = new float[44100 * 2];
        var read = 0;
        for (int n; read < buffer.Length && (n = source.Read(buffer.AsSpan(read))) > 0;) read += n;
        Assert.Equal(buffer.Length, read);
        Assert.Equal(0.5, buffer.Max(), 2);
        Assert.Equal(-0.5, buffer.Min(), 2);
        source.Seek(TimeSpan.FromSeconds(0.5));
        Assert.True(source.Read(buffer) <= 44100);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(144)]
    [InlineData(360)]
    public void Shown_position_advances_evenly_when_the_device_clock_advances_in_steps(int rate)
    {
        var clock = new PlaybackClock();
        var last = -1.0;
        for (var frame = 0; frame < 3 * rate; frame++)
        {
            var time = (double)frame / rate;
            var device = 40 + Math.Floor(time / 0.02) * 0.02; // steps of 20 ms
            var shown = clock.Advance(TimeSpan.FromSeconds(device), TimeSpan.FromSeconds(time)).TotalSeconds;
            if (frame > 0) Assert.InRange((shown - last) * rate, 0.9, 1.1);
            Assert.InRange(shown - device, -0.025, 0.025);
            last = shown;
        }
        // Another place in the song is shown at once.
        Assert.Equal(10, clock.Advance(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(3)).TotalSeconds, 0.001);
    }

    [Fact]
    public void Position_never_goes_back_when_the_device_starts_late()
    {
        var clock = new PlaybackClock();
        var last = 0.0;
        for (var frame = 0; frame < 5 * 360; frame++)
        {
            var time = frame / 360.0;
            var shown = clock.Advance(TimeSpan.FromSeconds(24 + Math.Max(0, time - 0.3)), TimeSpan.FromSeconds(time)).TotalSeconds;
            Assert.True(shown > last, $"From {last} to {shown} after {time} s.");
            last = shown;
        }
        Assert.Equal(24 + 4.7, last, 0.02);
    }

    [Fact]
    public void Waveform_shows_where_the_sound_is()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            using (var writer = new WaveFileWriter(file, new WaveFormat(44100, 16, 2)))
                for (var i = 0; i < 44100; i++)
                {
                    writer.WriteSample(0); // silent left channel, sound in the second half of the right one
                    writer.WriteSample(i < 22050 ? 0 : i % 2 == 0 ? 0.5f : -0.25f);
                }
            var waveform = Waveform.Read(file, TestContext.Current.CancellationToken)!;
            Assert.Equal(Waveform.Parts, waveform.High.Length);
            Assert.All(waveform.High[..1990], v => Assert.Equal(0, v));
            Assert.All(waveform.High[2010..], v => Assert.Equal(0.5, v, 0.001));
            Assert.All(waveform.Low[2010..], v => Assert.Equal(-0.25, v, 0.001));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void File_being_read_can_be_replaced_and_deleted()
    {
        var path = _library.File("tone.wav");
        WriteTone(path, new WaveFormat(44100, 24, 2), 3);
        using var source = new WavSampleSource(path);
        var buffer = new float[4096];
        Assert.True(source.Read(buffer) > 0);
        File.WriteAllBytes(path, new byte[10]); // overwritten in place, as a renderer does
        while (source.Read(buffer) > 0) { }

        WriteTone(path, new WaveFormat(44100, 24, 2), 3);
        using var second = new WavSampleSource(path);
        File.Delete(path);
        Assert.False(File.Exists(path));
        WriteTone(path, new WaveFormat(44100, 24, 2), 1);
        Assert.True(second.Read(buffer) > 0);
    }

    [Fact]
    public void Loop_continues_at_the_beginning_without_a_gap()
    {
        var path = _library.File("tone.wav");
        WriteTone(path, new WaveFormat(8000, 16, 2), 0.5003); // does not end on a whole period
        using var source = new WavSampleSource(path);
        var once = new float[20000];
        var length = source.Read(once);
        Assert.Equal(8004, length, 4.0);
        Assert.Equal(0, source.Read(once.AsSpan(length)));

        source.Loop = true;
        source.Seek(TimeSpan.Zero);
        var looped = new float[length * 2 + 1000];
        for (var at = 0; at < looped.Length; at += 700) // blocks that do not end with the song
            Assert.Equal(Math.Min(700, looped.Length - at), source.Read(looped.AsSpan(at, Math.Min(700, looped.Length - at))));
        for (var i = 0; i < looped.Length; i++) Assert.Equal(once[i % length], looped[i]);
        Assert.Equal(2, source.Loops);
        source.Loop = false;
        Assert.InRange(source.Read(new float[length * 2]), 1, length);

        WriteTone(path + ".empty.wav", new WaveFormat(8000, 16, 2), 0);
        using var empty = new WavSampleSource(path + ".empty.wav") { Loop = true };
        Assert.Equal(0, empty.Read(once));
    }

    [Fact]
    public async Task Loop_can_be_switched_during_playback()
    {
        using (var devices = new NAudio.CoreAudioApi.MMDeviceEnumerator())
            Assert.SkipUnless(devices.HasDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Console), "No audio output device.");
        var path = _library.File("tone.wav");
        WriteTone(path, new WaveFormat(44100, 16, 2), 1);
        using var player = new AudioPlayer { Volume = 0, Loop = true };
        await player.PlayAsync(path);
        await TestLibrary.WaitUntil(() => player.Position.TotalSeconds > 0.8);
        await TestLibrary.WaitUntil(() => player.Position.TotalSeconds < 0.3); // second round
        await TestLibrary.WaitUntil(() => player.Position.TotalSeconds > 0.8);
        await TestLibrary.WaitUntil(() => player.Position.TotalSeconds < 0.3); // third round
        await player.SeekAsync(TimeSpan.FromSeconds(0.5));
        Assert.InRange(player.Position.TotalSeconds, 0.45, 0.7);
        Assert.Equal(PlayerState.Playing, player.State);
        player.Loop = false;
        await TestLibrary.WaitUntil(() => player.State == PlayerState.Stopped);
    }

    [Fact]
    public async Task Plays_pauses_and_seeks_with_the_device_clock()
    {
        using (var devices = new NAudio.CoreAudioApi.MMDeviceEnumerator())
            Assert.SkipUnless(devices.HasDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Console), "No audio output device.");
        var path = _library.File("tone.wav");
        WriteTone(path, new WaveFormat(44100, 24, 2), 5);
        using var player = new AudioPlayer { Volume = 0 };
        string? failure = null;
        player.Failed += message => failure = message;
        await player.PlayAsync(path);
        Assert.Null(failure);
        await TestLibrary.WaitUntil(() => player.Position.TotalSeconds > 0.3);
        await player.TogglePauseAsync();
        Assert.Equal(PlayerState.Paused, player.State);
        await player.SeekAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(4, player.Position.TotalSeconds, 1);
        await player.TogglePauseAsync();
        await TestLibrary.WaitUntil(() => player.State == PlayerState.Stopped);
    }
}
