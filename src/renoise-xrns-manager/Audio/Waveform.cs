namespace RenoiseXrnsManager.Audio;

/// <summary>Lowest and highest sample of each of many equal parts of a WAV, all channels together.</summary>
public sealed record Waveform(float[] Low, float[] High)
{
    public const int Parts = 4000;

    /// <summary>Reads the whole file. Returns null when there is nothing to show.</summary>
    public static Waveform? Read(string file, CancellationToken cancel)
    {
        using var source = new WavSampleSource(file);
        var channels = source.WaveFormat.Channels;
        var frames = (long)Math.Round(source.Duration.TotalSeconds * source.WaveFormat.SampleRate);
        if (frames <= 0) return null;
        var parts = (int)Math.Min(Parts, frames);
        var (low, high) = (new float[parts], new float[parts]);
        var buffer = new float[(1 << 14) * channels];
        long frame = 0;
        for (int read; (read = source.Read(buffer)) > 0;)
        {
            cancel.ThrowIfCancellationRequested();
            for (var i = 0; i + channels <= read; i += channels, frame++)
            {
                var part = (int)Math.Min(frame * parts / frames, parts - 1);
                for (var c = 0; c < channels; c++)
                {
                    var sample = buffer[i + c];
                    if (sample < low[part]) low[part] = sample;
                    if (sample > high[part]) high[part] = sample;
                }
            }
        }
        return new Waveform(low, high);
    }
}
