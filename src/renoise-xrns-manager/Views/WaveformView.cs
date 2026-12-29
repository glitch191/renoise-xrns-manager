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
    // Each color is drawn once and kept as a picture. During playback only the clip of the second one moves.
    private readonly DrawingVisual _all = new(), _played = new();
    private readonly RectangleGeometry _playedPart = new();
    private readonly ContainerVisual _playedLayer;
    private double _progress;
    private string? _file;
    private DateTime _modified;
    private CancellationTokenSource? _loading;
    private bool _released;

    public WaveformView()
    {
        SnapsToDevicePixels = true;
        _playedLayer = new ContainerVisual { Clip = _playedPart };
        _playedLayer.Children.Add(_played);
        AddVisualChild(_all);
        AddVisualChild(_playedLayer);
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _all : _playedLayer;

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
        if (progress == _progress) return;
        _progress = progress;
        ClipPlayedPart();
    }

    private void ClipPlayedPart() => _playedPart.Rect = _progress <= 0 ? Rect.Empty
        : new Rect(0, 0, HalfThumb + _progress * Math.Max(0, ActualWidth - 2 * HalfThumb), ActualHeight);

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
        _waveform = waveform;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        var shape = _waveform is null || ActualWidth < 1 || ActualHeight < 1 ? null : CreateShape(_waveform, RenderSize);
        if (shape is not null) context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // clicks between the lines count too
        Draw(_all, "ControlBorderBrush");
        Draw(_played, "AccentBrush");
        ClipPlayedPart();

        void Draw(DrawingVisual visual, string brush)
        {
            using (var drawing = visual.RenderOpen())
                if (shape is not null) drawing.DrawGeometry((Brush)FindResource(brush), null, shape);
            var zoom = ((ScaleTransform)FindResource("UiScale")).ScaleX * VisualTreeHelper.GetDpi(this).DpiScaleX;
            visual.CacheMode = new BitmapCache(zoom) { SnapsToDevicePixels = true };
        }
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
