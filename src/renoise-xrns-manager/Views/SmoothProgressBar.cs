using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RenoiseXrnsManager.Views;

/// <summary>
/// A progress bar for values that arrive a few times per second. It moves to each new value on every frame of the
/// screen, during the time that passed between the last two values. The template names the bar PART_Fill.
/// </summary>
public sealed class SmoothProgressBar : ProgressBar
{
    private readonly ScaleTransform _fill = new(0, 1);
    private long _lastChange;

    /// <summary>The part that is drawn now, from 0 to 1.</summary>
    internal double Shown => _fill.ScaleX;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Fill") is FrameworkElement fill) fill.RenderTransform = _fill;
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        var target = Maximum > 0 ? newValue / Maximum : 0;
        // A little longer than the interval, so the bar does not wait for a value that is slightly late.
        var seconds = Math.Clamp(Stopwatch.GetElapsedTime(_lastChange).TotalSeconds * 1.1, 0.1, 2);
        _lastChange = Stopwatch.GetTimestamp();
        if (IsVisible && newValue > oldValue && SystemParameters.ClientAreaAnimation)
        {
            _fill.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(target, TimeSpan.FromSeconds(seconds)));
            return;
        }
        _fill.BeginAnimation(ScaleTransform.ScaleXProperty, null); // another song, or nobody is looking
        _fill.ScaleX = target;
    }
}
