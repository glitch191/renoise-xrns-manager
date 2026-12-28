using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Rendering;
using RenoiseXrnsManager.Shell;

namespace RenoiseXrnsManager.Views;

public partial class SettingsView : UserControl
{
    private readonly MainWindow _window;
    private readonly MainViewModel _vm;
    private readonly AppPaths _paths;
    private readonly ExplorerMenu _menu = ExplorerMenu.ForCurrentUser();
    private readonly StartupEntry _startup = StartupEntry.ForCurrentUser();
    private static string Executable => Environment.ProcessPath!;

    public SettingsView(MainWindow window, MainViewModel vm, AppPaths paths)
    {
        InitializeComponent();
        (_window, _vm, _paths) = (window, vm, paths);
        ExclusionsBox.Text = string.Join(Environment.NewLine, vm.Settings.ExcludedFolders);
        Unloaded += (_, _) => { SaveExclusions(); SaveDelays(); };
        ShowRenderChoices();
        Refresh();
    }

    public Button FirstButton => ChangeFolderButton;

    private void Refresh()
    {
        FolderText.Text = _vm.Settings.MusicFolder ?? "No folder chosen";
        ZoomText.Text = $"{_vm.Settings.Zoom * 100:0}%";
        QuitChoice.IsChecked = _vm.Settings.CloseBehavior == CloseBehavior.Quit;
        TrayChoice.IsChecked = !QuitChoice.IsChecked;
        StartupBox.IsChecked = _startup.IsEnabled;
        DiagnosticsBox.IsChecked = _window.DiagnosticsVisible;
        VersionText.Text = $"Version {AppVersion}. Data folder: {_paths.DataDir}";
        RenoiseText.Text = _vm.Renoise.Executable ?? "Renoise was not found.";
        var (tool, installed) = _vm.Renoise.GetToolState();
        ToolText.Text = tool switch
        {
            ToolState.Installed => $"The Renoise tool is installed, version {installed}.",
            ToolState.OtherVersion => $"The Renoise tool has version {installed ?? "n/a"}, this application needs {RenoiseHost.ToolVersion}.",
            ToolState.NotInstalled => "The Renoise tool is not installed. It lets Renoise render songs for this application.",
            _ => "Choose Renoise first.",
        };
        ToolButton.Content = tool == ToolState.OtherVersion ? "Update Renoise tool" : "Install Renoise tool";
        ToolButton.IsEnabled = tool is ToolState.OtherVersion or ToolState.NotInstalled;
        var state = _menu.GetState(Executable);
        MenuText.Text = state switch
        {
            ExplorerMenuState.Installed => "Installed. Right-click .xrns files, then \"Show more options\" on Windows 11.",
            ExplorerMenuState.NeedsRepair => "The menu points to another place, probably because the application was moved. Repair it to use this copy.",
            _ => "Not installed. It adds a \"Renoise status\" sub menu to .xrns files, for your Windows account only.",
        };
        InstallMenuButton.Content = state == ExplorerMenuState.NeedsRepair ? "Repair Explorer menu" : "Install Explorer menu";
        InstallMenuButton.IsEnabled = state != ExplorerMenuState.Installed;
        RemoveMenuButton.IsEnabled = state != ExplorerMenuState.NotInstalled;
    }

    /// <summary>Version of the published release, set by the build.</summary>
    public static string AppVersion =>
        System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly)?.InformationalVersion ?? "n/a";

    private void OnChangeFolder(object sender, RoutedEventArgs e)
    {
        SaveExclusions();
        if (FolderChoiceView.Browse(_vm.Settings.MusicFolder) is { } folder) _window.SetMusicFolder(folder);
        Refresh();
    }

    private void OnExclusionsLostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveExclusions();

    private void SaveExclusions()
    {
        var folders = ExclusionsBox.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.SequenceEqual(_vm.Settings.ExcludedFolders)) return;
        _vm.Settings.ExcludedFolders = folders;
        _vm.SaveSettings();
        _vm.Library.SetScope(_vm.Settings.MusicFolder, folders);
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) { _window.StepZoom(1); Refresh(); }
    private void OnZoomOut(object sender, RoutedEventArgs e) { _window.StepZoom(-1); Refresh(); }
    private void OnZoomReset(object sender, RoutedEventArgs e) { _window.SetZoom(Settings.DefaultZoom); Refresh(); }

    // WAV generation

    private bool _filling;

    private void ShowRenderChoices()
    {
        _filling = true;
        var s = _vm.Settings;
        RateBox.ItemsSource = Settings.SampleRates.Select(r => $"{r} Hz").ToList();
        RateBox.SelectedIndex = Array.IndexOf(Settings.SampleRates, s.RenderSampleRate);
        DepthBox.ItemsSource = Settings.BitDepths.Select(b => $"{b} bit").ToList();
        DepthBox.SelectedIndex = Array.IndexOf(Settings.BitDepths, s.RenderBitDepth);
        InterpolationBox.ItemsSource = new[] { "Default", "Precise" };
        InterpolationBox.SelectedIndex = Array.IndexOf(Settings.Interpolations, s.RenderInterpolation);
        PluginDelayBox.Text = $"{s.PluginDelaySeconds}";
        TimeoutBox.Text = $"{s.ResponseTimeoutSeconds}";
        _filling = false;
    }

    private void OnRenderChoice(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        var s = _vm.Settings;
        s.RenderSampleRate = Settings.SampleRates[RateBox.SelectedIndex];
        s.RenderBitDepth = Settings.BitDepths[DepthBox.SelectedIndex];
        s.RenderInterpolation = Settings.Interpolations[InterpolationBox.SelectedIndex];
        _vm.SaveSettings();
    }

    private void OnDelaysLostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveDelays();

    private void SaveDelays()
    {
        var s = _vm.Settings;
        if (int.TryParse(PluginDelayBox.Text, out var delay)) s.PluginDelaySeconds = Math.Clamp(delay, 0, 600);
        if (int.TryParse(TimeoutBox.Text, out var timeout)) s.ResponseTimeoutSeconds = Math.Clamp(timeout, 10, 3600);
        _vm.SaveSettings();
        PluginDelayBox.Text = $"{s.PluginDelaySeconds}";
        TimeoutBox.Text = $"{s.ResponseTimeoutSeconds}";
    }

    private void OnChooseRenoise(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose Renoise.exe", Filter = "Renoise|Renoise*.exe|Programs|*.exe", FileName = _vm.Renoise.Executable ?? "" };
        if (dialog.ShowDialog(_window) != true) return;
        _vm.Settings.RenoisePath = dialog.FileName;
        _vm.SaveSettings();
        Refresh();
    }

    private void OnInstallTool(object sender, RoutedEventArgs e) => _window.InstallRenoiseTool();

    private void OnCloseBehavior(object sender, RoutedEventArgs e)
    {
        _vm.Settings.CloseBehavior = TrayChoice.IsChecked == true ? CloseBehavior.KeepInNotificationArea : CloseBehavior.Quit;
        _vm.SaveSettings();
    }

    private void OnStartup(object sender, RoutedEventArgs e) => TryChange(() => _startup.Set(StartupBox.IsChecked == true, Executable));
    private void OnInstallMenu(object sender, RoutedEventArgs e) => TryChange(() => _menu.Install(Executable));
    private void OnRemoveMenu(object sender, RoutedEventArgs e) => TryChange(_menu.Uninstall);

    private void TryChange(Action change)
    {
        try { change(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Error("Changing Windows integration", e);
            _vm.Message = "Windows refused the change: " + e.Message;
        }
        Refresh();
    }

    private void OnDiagnostics(object sender, RoutedEventArgs e) => _window.DiagnosticsVisible = DiagnosticsBox.IsChecked == true;
}
