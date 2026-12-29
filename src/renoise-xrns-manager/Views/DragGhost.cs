using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RenoiseXrnsManager.Views;

/// <summary>A value that follows its target like a weight on a spring. The result does not depend on the frame rate.</summary>
public struct Spring(Point position)
{
    private const double Frequency = 22, Damping = 0.75, MaxStep = 0.001;
    private Vector _velocity;

    public Point Position { get; private set; } = position;

    public void Advance(Point target, double seconds)
    {
        seconds = Math.Clamp(seconds, 0, 0.1);
        var steps = (int)Math.Ceiling(seconds / MaxStep);
        for (var i = 0; i < steps; i++)
        {
            var step = seconds / steps;
            _velocity += ((target - Position) * Frequency - _velocity * (2 * Damping)) * (Frequency * step);
            Position += _velocity * step;
        }
    }
}

/// <summary>Picture of the dragged card that follows the pointer with a little inertia. Draws frames only while it exists.</summary>
public sealed class DragGhost : IDisposable
{
    private readonly Canvas _layer;
    private readonly Grid _card;
    private readonly TranslateTransform _place = new();
    private readonly Vector _grab;
    private readonly Func<Point> _pointer;
    private Spring _spring;
    private TimeSpan? _lastFrame;

    /// <param name="layer">Covers the window and ignores the mouse, so columns still receive the drop.</param>
    /// <param name="source">The card that was pressed.</param>
    /// <param name="grab">Where it was pressed, relative to the card.</param>
    /// <param name="count">Number of dragged songs.</param>
    /// <param name="pointer">Pointer position on the screen. Mouse events do not arrive during a drag.</param>
    public DragGhost(Canvas layer, FrameworkElement source, Point grab, int count, Func<Point>? pointer = null)
    {
        (_layer, _grab, _pointer) = (layer, (Vector)grab, pointer ?? ScreenPointer);
        _card = new Grid { Width = source.ActualWidth, Height = source.ActualHeight, Opacity = 0.92, RenderTransform = _place };
        _card.Children.Add(new Image { Source = Picture(source), Stretch = Stretch.Fill });
        if (count > 1)
            _card.Children.Add(new Border
            {
                Background = (Brush)layer.FindResource("RaisedBrush"),
                BorderBrush = (Brush)layer.FindResource("AccentBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = (CornerRadius)layer.FindResource("Radius"),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 6, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = $"{count} songs", FontSize = 13 },
            });
        _spring = new Spring(Target);
        Place();
        layer.Children.Add(_card);
        CompositionTarget.Rendering += OnFrame;
    }

    /// <summary>Top left corner of the card in the layer.</summary>
    public Point Position => _spring.Position;

    private Point Target => _layer.PointFromScreen(_pointer()) - _grab;

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return; // WPF can raise the event more than once per frame
        // The setting "Animation effects" of Windows turns the inertia off.
        if (SystemParameters.ClientAreaAnimation) _spring.Advance(Target, (now - (_lastFrame ?? now)).TotalSeconds);
        else _spring = new Spring(Target);
        _lastFrame = now;
        Place();
    }

    private void Place() => (_place.X, _place.Y) = (_spring.Position.X, _spring.Position.Y);

    /// <summary>A copy of the pixels, because the list may reuse or change the card during the drag.</summary>
    internal static BitmapSource Picture(FrameworkElement source)
    {
        var size = new Size(source.ActualWidth, source.ActualHeight);
        var screen = source.PointToScreen(new Point(size.Width, size.Height)) - source.PointToScreen(new Point());
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            // The brush sees the card at its place in the list.
            var place = new Rect((Point)VisualTreeHelper.GetOffset(source), size);
            context.DrawRectangle(new VisualBrush(source) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = place }, null, new Rect(size));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(screen.X), (int)Math.Ceiling(screen.Y), 96 * screen.X / size.Width, 96 * screen.Y / size.Height, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }

    public void Dispose()
    {
        CompositionTarget.Rendering -= OnFrame;
        _layer.Children.Remove(_card);
    }

    private static Point ScreenPointer() => GetCursorPos(out var p) ? new Point(p.X, p.Y) : new Point();

    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);
}
