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
