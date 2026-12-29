using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using RenoiseXrnsManager.Audio;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;
using RenoiseXrnsManager.Rendering;
using RenoiseXrnsManager.Shell;
using RenoiseXrnsManager.Views;

namespace RenoiseXrnsManager;

public partial class App : Application
{
    private readonly AppPaths _paths;
    private readonly AppInstance _instance;
    private readonly Settings _settings;
    private readonly LibraryService _library;
    private readonly AudioPlayer _player = new();
    private readonly RenoiseHost _renoise;
    private readonly RenderQueue _queue;
    /// <summary>Started without a window, so the icon is the only way to open it.</summary>
    private readonly bool _startedInTray;
    private TrayIcon? _tray;
    private MainWindow? _window;

    public App(AppPaths paths, AppInstance instance, Database database, bool inTray)
    {
        InitializeComponent();
        _paths = paths;
        _instance = instance;
        _startedInTray = inTray;
        _settings = Settings.Load(paths);
        _library = new LibraryService(database);
        _renoise = new RenoiseHost(_settings);
        _queue = new RenderQueue(database, _settings, _renoise, RenoiseBridge.DefaultFolder);
        _queue.WavReady += _library.RequestScan;
        SessionEnding += (_, _) => _window?.QuitWithoutQuestion();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Interface", args.Exception);
            if (_window?.DataContext is not MainViewModel vm) return;
            vm.Message = "Something went wrong: " + args.Exception.Message + " Details are in app.log in the data folder.";
            args.Handled = true;
        };
        // WPF animations run at 60 frames per second unless told otherwise.
        Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata(DiagnosticsView.GetScreenFrequency(null)));

        ApplyZoom(_settings.Zoom);
        _player.Volume = (float)_settings.Volume;
        var vm = new MainViewModel(_paths, _settings, _library, _player, _queue, _renoise);
        _window = new MainWindow(vm, _paths);
        MainWindow = _window;
        _window.QuitRequested += Quit;
        _instance.Listen(() => Dispatcher.BeginInvoke(_window.BringToFront), () => Dispatcher.BeginInvoke(_window.RequestQuit));
        UpdateTray();
        _window.CloseBehaviorChanged += UpdateTray;
        if (!_startedInTray) _window.Show();
        PrepareStartWithWindows(vm);

        _library.SetScope(_settings.MusicFolders, _settings.ExcludedFolders);
        _library.Start();
        Task.Run(() =>
        {
            try { _library.Database.BackupIfDue(_paths.BackupDir, DateTime.Today); }
            catch (Exception ex) { Log.Error("Backing up the library", ex); }
            try { FormerExplorerMenu.Remove(Microsoft.Win32.Registry.CurrentUser); }
            catch (Exception ex) { Log.Error("Removing the former Explorer menu", ex); }
        });
    }

    private void PrepareStartWithWindows(MainViewModel vm)
    {
        if (SettingsView.AppVersion.EndsWith("-dev", StringComparison.Ordinal)) return; // a build that is being worked on
        try
        {
            if (!StartupEntry.ForCurrentUser(_paths).Prepare(_settings)) return;
            _settings.Save(_paths);
            vm.Message = "The application now starts with Windows. You can turn this off in Settings.";
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { Log.Error("Starting with Windows", e); }
    }

    public void ApplyZoom(double zoom)
    {
        var scale = new ScaleTransform(zoom, zoom);
        scale.Freeze();
        Resources["UiScale"] = scale;
    }

    private void UpdateTray()
    {
        if (_startedInTray || _settings.CloseBehavior == CloseBehavior.KeepInNotificationArea)
            _tray ??= new TrayIcon(() => _window!.BringToFront(), () => _window!.RequestQuit());
        else
        {
            _tray?.Dispose();
            _tray = null;
        }
    }

    private void Quit()
    {
        _tray?.Dispose();
        _player.Dispose();
        _queue.Shutdown();
        _library.Dispose();
        Shutdown();
    }
}
