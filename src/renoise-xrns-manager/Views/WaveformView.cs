using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RenoiseXrnsManager.Audio;

namespace RenoiseXrnsManager.Views;

/// <summary>Draws the WAV above the playback position, with the played part in the accent color.</summary>
public sealed class WaveformView : FrameworkElement
{
    private const double HalfThumb = 6; // the thumb of the position slider stays inside its track

    private Waveform? _waveform;
    private Geometry? _shape;
    private Size _shapeSize;
    private double _progress;
    private string? _file;
    private DateTime _modified;
    private CancellationTokenSource? _loading;
    private bool _released;

    public WaveformView() => SnapsToDevicePixels = true;

    /// <summary>The user points at a place, from 0 to 1. Raised while the button is down.</summary>
    public event Action<double>? Pointing;
    /// <summary>The place where the button was released, or null when the action was interrupted.</summary>
    public event Action<double?>? Chosen;

    /// <summary>Shows a file, or nothing. Does no work when it is already shown and unchanged.</summary>
    public async void Show(string? file, DateTime modified)
    {
        if (file == _file && modified == _modified) return;
        (_file, _modified) = (file, modified);
        _loading?.Cancel();
        SetWaveform(null);
        if (file is null) return;
        var loading = _loading = new CancellationTokenSource();
        try
        {
            await Task.Delay(120, loading.Token); // songs that are only passed with the arrow keys are not read
            var waveform = await Task.Run(() => Waveform.Read(file, loading.Token), loading.Token);
            if (!loading.IsCancellationRequested) SetWaveform(waveform);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            Data.Log.Error("Reading a waveform", e); // playing the file tells the user
        }
    }

    public bool HasWaveform => _waveform is not null;

    /// <summary>Played part, from 0 to 1.</summary>
    public void SetProgress(double progress)
    {
        if (Math.Abs(progress - _progress) * ActualWidth < 0.25 && progress != 0 || progress == _progress) return;
        _progress = progress;
        if (_waveform is not null) InvalidateVisual();
    }

    private double ProgressAt(MouseEventArgs e) => ProgressAt(e.GetPosition(this).X);

    internal double ProgressAt(double x) =>
        Math.Clamp((x - HalfThumb) / Math.Max(1, ActualWidth - 2 * HalfThumb), 0, 1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_waveform is null || !CaptureMouse()) return;
        e.Handled = true;
        Pointing?.Invoke(ProgressAt(e));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) Pointing?.Invoke(ProgressAt(e));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        e.Handled = true;
        _released = true;
        ReleaseMouseCapture();
        Chosen?.Invoke(ProgressAt(e));
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_released) Chosen?.Invoke(null);
        _released = false;
    }

    private void SetWaveform(Waveform? waveform)
    {
        if (IsMouseCaptured) ReleaseMouseCapture(); // the pointed place belongs to the previous WAV
        (_waveform, _shape) = (waveform, null);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        if (_waveform is null || ActualWidth < 1 || ActualHeight < 1) return;
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // clicks between the lines count too
        if (_shape is null || _shapeSize != RenderSize) (_shape, _shapeSize) = (CreateShape(_waveform, RenderSize), RenderSize);
        context.DrawGeometry((Brush)FindResource("ControlBorderBrush"), null, _shape);
        if (_progress <= 0) return;
        context.PushClip(new RectangleGeometry(new Rect(0, 0, HalfThumb + _progress * Math.Max(0, ActualWidth - 2 * HalfThumb), ActualHeight)));
        context.DrawGeometry((Brush)FindResource("AccentBrush"), null, _shape);
        context.Pop();
    }

    /// <summary>One outline around the highest and lowest samples. Silence stays visible as a thin line.</summary>
    private static StreamGeometry CreateShape(Waveform waveform, Size size)
    {
        var parts = waveform.Low.Length;
        var columns = Math.Clamp((int)Math.Ceiling(size.Width), 2, parts < 2 ? 2 : parts);
        var middle = size.Height / 2;
        var (top, bottom) = (new Point[columns], new Point[columns]);
        for (var c = 0; c < columns; c++)
        {
            var from = (int)((long)c * parts / columns);
            var to = Math.Max(from + 1, (int)((long)(c + 1) * parts / columns));
            float low = 0, high = 0;
            for (var p = from; p < to && p < parts; p++) (low, high) = (Math.Min(low, waveform.Low[p]), Math.Max(high, waveform.High[p]));
            var x = c * size.Width / (columns - 1);
            top[c] = new Point(x, middle - Math.Max(0.5, Math.Min(high, 1) * middle));
            bottom[columns - 1 - c] = new Point(x, middle + Math.Max(0.5, Math.Min(-low, 1) * middle));
        }
        var shape = new StreamGeometry();
        using (var context = shape.Open())
        {
            context.BeginFigure(top[0], true, true);
            context.PolyLineTo(top, false, false);
            context.PolyLineTo(bottom, false, false);
        }
        shape.Freeze();
        return shape;
    }
}
