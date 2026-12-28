using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace RenoiseXrnsManager.Views;

/// <summary>Shows the screen frequency and measured frame times. Measures only while it is visible.</summary>
public partial class DiagnosticsView : UserControl
{
    private readonly List<double> _frames = [];
    private TimeSpan _lastRender;
    private long _lastTick, _lastReport;

    public DiagnosticsView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            CompositionTarget.Rendering -= OnRendering;
            if (!IsVisible) return;
            _frames.Clear();
            _lastTick = 0;
            _lastReport = Stopwatch.GetTimestamp();
            Text.Text = "Measuring...";
            CompositionTarget.Rendering += OnRendering;
        };
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (time == _lastRender) return; // the event can be raised twice for one frame
        _lastRender = time;
        var now = Stopwatch.GetTimestamp();
        if (_lastTick != 0) _frames.Add(Stopwatch.GetElapsedTime(_lastTick, now).TotalMilliseconds);
        _lastTick = now;
        if (Stopwatch.GetElapsedTime(_lastReport, now).TotalSeconds < 1 || _frames.Count == 0) return;
        _lastReport = now;
        var average = _frames.Average();
        var worst = _frames.OrderDescending().Take(Math.Max(1, _frames.Count / 100)).Average();
        Text.Text = string.Create(CultureInfo.InvariantCulture,
            $"Screen: {GetScreenFrequency(Window.GetWindow(this))} Hz\nInterface: {1000 / average:0} frames per second\nAverage frame: {average:0.00} ms\nWorst 1%: {worst:0.00} ms\nMeasured over the last second");
        _frames.Clear();
    }

    /// <summary>Frequency of the screen that shows the window, or 60 when Windows does not report one.</summary>
    public static int GetScreenFrequency(Window? window)
    {
        var mode = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        string? device = null;
        if (window is not null && GetMonitorInfoW(MonitorFromWindow(new WindowInteropHelper(window).Handle, 2), ref info)) device = info.Device;
        return EnumDisplaySettingsW(device, -1, ref mode) && mode.Frequency > 1 ? mode.Frequency : 60;
    }

    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string? device, int mode, ref DevMode result);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, Frequency;
        public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
}
