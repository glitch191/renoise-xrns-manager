using System.Buffers.Binary;
using NAudio.Wave;

namespace RenoiseXrnsManager.Audio;

/// <summary>Streams a WAV file as floating point samples: 8, 16, 24 and 32 bit integer, and 32 and 64 bit float.</summary>
public sealed class WavSampleSource : ISampleProvider, IDisposable
{
    private readonly WaveFileReader _reader;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;
    private readonly Lock _gate = new();
    private byte[] _buffer = [];

    public WavSampleSource(string path)
    {
        // Renoise and other programs can replace or delete the file at any time.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        try
        {
            _reader = new WaveFileReader(stream);
            var format = _reader.WaveFormat is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat() : _reader.WaveFormat;
            _isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat;
            _bytesPerSample = format.BitsPerSample / 8;
            var supported = _isFloat ? _bytesPerSample is 4 or 8 : format.Encoding == WaveFormatEncoding.Pcm && _bytesPerSample is >= 1 and <= 4;
            if (!supported) throw new NotSupportedException($"This WAV format is not supported ({format.Encoding}, {format.BitsPerSample} bits).");
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels);
        }
        catch
        {
            _reader?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    public WaveFormat WaveFormat { get; }

    private int FrameSize => _bytesPerSample * WaveFormat.Channels;

    public TimeSpan Duration => TimeSpan.FromSeconds((double)(_reader.Length / FrameSize) / WaveFormat.SampleRate);

    public void Seek(TimeSpan position)
    {
        lock (_gate)
        {
            var frame = (long)(Math.Clamp(position.TotalSeconds, 0, Duration.TotalSeconds) * WaveFormat.SampleRate);
            _reader.Position = Math.Min(frame * FrameSize, _reader.Length);
        }
    }

    public int Read(Span<float> buffer)
    {
        lock (_gate)
        {
            var wanted = buffer.Length / WaveFormat.Channels * FrameSize;
            if (_buffer.Length < wanted) _buffer = new byte[wanted];
            int read;
            // A file truncated or removed during playback simply ends.
            try { read = _reader.Read(_buffer.AsSpan(0, wanted)); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { return 0; }
            var count = read / _bytesPerSample;
            ReadOnlySpan<byte> bytes = _buffer;
            for (var i = 0; i < count; i++)
            {
                var sample = bytes.Slice(i * _bytesPerSample, _bytesPerSample);
                buffer[i] = (_isFloat, _bytesPerSample) switch
                {
                    (true, 4) => BinaryPrimitives.ReadSingleLittleEndian(sample),
                    (true, _) => (float)BinaryPrimitives.ReadDoubleLittleEndian(sample),
                    (_, 1) => (sample[0] - 128) / 128f,
                    (_, 2) => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
                    (_, 3) => ((sample[2] << 24 | sample[1] << 16 | sample[0] << 8) >> 8) / 8388608f,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
                };
            }
            return count;
        }
    }

    public void Dispose()
    {
        lock (_gate) _reader.Dispose();
    }
}
