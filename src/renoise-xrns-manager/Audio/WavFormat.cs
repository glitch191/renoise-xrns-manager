using NAudio.Wave;

namespace RenoiseXrnsManager.Audio;

/// <summary>How the samples of a WAV file are stored.</summary>
public sealed record WavFormat(int SampleRate, int BitDepth, bool IsFloat)
{
    /// <summary>Reads the header only. Also works for formats that cannot be played.</summary>
    public static WavFormat Read(string path)
    {
        using var stream = OpenShared(path);
        using var reader = new WaveFileReader(stream);
        var format = Plain(reader.WaveFormat);
        return new WavFormat(format.SampleRate, format.BitsPerSample, format.Encoding == WaveFormatEncoding.IeeeFloat);
    }

    /// <summary>Renoise and other programs can replace or delete the file at any time.</summary>
    internal static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    internal static WaveFormat Plain(WaveFormat format) => format is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat() : format;
}
