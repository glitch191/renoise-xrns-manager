namespace RenoiseXrnsManager.Audio;

/// <summary>
/// Position to show on each frame. The clock of the audio device can advance in steps longer than a frame, so the
/// position follows the time of the frames and is slowly pulled to the device.
/// </summary>
public struct PlaybackClock
{
    private const double Jump = 0.15, Pull = 0.5; // seconds

    private double _position;
    private TimeSpan? _lastFrame;

    public TimeSpan Advance(TimeSpan device, TimeSpan frame)
    {
        var elapsed = (frame - (_lastFrame ?? frame)).TotalSeconds;
        _position += elapsed;
        var error = device.TotalSeconds - _position;
        // A long way off means another place in the song. Otherwise the correction is always shorter than the frame,
        // so the position never goes back.
        if (_lastFrame is null || Math.Abs(error) > Jump) _position = device.TotalSeconds;
        else _position += error * (1 - Math.Exp(-elapsed / Pull));
        _lastFrame = frame;
        return TimeSpan.FromSeconds(_position);
    }
}
