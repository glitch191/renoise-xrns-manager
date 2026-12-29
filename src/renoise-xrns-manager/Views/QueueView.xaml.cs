using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

namespace RenoiseXrnsManager.Views;

/// <summary>One song of the generation queue.</summary>
public sealed class RenderItem(RenderJob job, string name) : Observable
{
    public RenderJob Job { get; private set; } = job;
    public string Name { get; private set; } = name;
    public string StateText => Job.State switch
    {
        RenderState.Loading => "Loading, " + Elapsed,
        RenderState.Rendering when HasProgress => $"Rendering, {Percent:0}%, {Elapsed}",
        RenderState.Rendering => "Rendering, " + Elapsed,
        RenderState.Waiting when Job.Replace => "Waiting, replaces the outdated WAV",
        _ => Job.State.ToString(),
    };
    public double Percent => (Job.Progress ?? 0) * 100;
    public bool HasProgress => Job.State == RenderState.Rendering && Job.Progress is not null;
    public string Message => Job.Message;
    public bool HasMessage => Job.Message.Length > 0;
    public string ActionLabel => Job.IsOpen ? "Cancel" : "Retry";
    public string ActionName => $"{ActionLabel} {Name}";
    public bool HasAction => Job.IsOpen || Job.State is RenderState.Failed or RenderState.Canceled;

    private string Elapsed
    {
        get
        {
            var time = DateTime.UtcNow - (Job.StartedUtc ?? DateTime.UtcNow);
            return time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes} min {time.Seconds} s" : $"{(int)time.TotalSeconds} s";
        }
    }

    public void Update(RenderJob job, string name)
    {
        if (job == Job && name == Name) return;
        (Job, Name) = (job, name);
        Raise("");
    }

    public void UpdateTime() { if (Job.IsActive) Raise(nameof(StateText)); }
}

/// <summary>The generation queue with its commands.</summary>
public partial class QueueView : UserControl
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private MainViewModel? _vm;

    public QueueView()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => { foreach (var item in _vm!.RenderItems) item.UpdateTime(); };
        IsVisibleChanged += (_, _) => UpdateClock();
    }

    private MainWindow Main => (MainWindow)Window.GetWindow(this)!;

    public void Attach(MainViewModel vm)
    {
        _vm = vm;
        JobList.ItemsSource = vm.RenderItems;
        vm.QueueUpdated += Refresh;
        vm.AfterRefresh += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var queue = _vm!.QueueState;
        var waiting = queue.Jobs.Count(j => j.State == RenderState.Waiting);
        var failed = queue.Jobs.Count(j => j.State == RenderState.Failed);
        ActivityText.Text = (queue.IsRunning ? queue.Activity + (waiting > 0 ? $", {waiting} waiting" : "") + ". Do not use Renoise until the end."
            : waiting > 0 ? $"{Count(waiting)} waiting. Press Start to continue."
            : queue.Jobs.Count > 0 ? "Nothing is waiting."
            : "Renoise renders the songs you add here, one after the other.");
        NoticeText.Text = queue.Notice;
        NoticeBox.Visibility = queue.Notice is null ? Visibility.Collapsed : Visibility.Visible;
        // The numbers are those of the whole library. Songs that are in the queue already are not added twice.
        SetAll(AllButton, "Generate all missing WAVs", _vm.NoWavCount, _vm.SongsToGenerate.Count, "Add every song without a WAV");
        SetAll(OutdatedButton, "Replace all outdated WAVs", _vm.OutdatedCount, _vm.SongsToReplace.Count, "Render again every song that changed after its WAV");
        StartButton.IsEnabled = !queue.IsRunning && waiting > 0;
        CancelButton.IsEnabled = queue.OpenCount > 0;
        RetryButton.IsEnabled = failed > 0;
        ClearButton.IsEnabled = queue.Jobs.Count > queue.OpenCount;
        UpdateClock();
    }

    private static void SetAll(Button button, string label, int total, int free, string help)
    {
        button.Content = $"{label} ({total})";
        button.IsEnabled = free > 0;
        button.ToolTip = total == 0 ? "There is none" : free == 0 ? "All of them are in the queue already"
            : free < total ? $"{help}. {Count(total - free)} of them already in the queue" : help;
    }

    private void UpdateClock() => _clock.IsEnabled = IsVisible && _vm?.QueueState.IsRunning == true;

    private static string Count(int songs) => songs == 1 ? "1 song" : $"{songs} songs";

    private async void OnAllMissing(object sender, RoutedEventArgs e) => await Main.GenerateAsync(_vm!.SongsToGenerate, WavState.None);
    private async void OnAllOutdated(object sender, RoutedEventArgs e) => await Main.GenerateAsync(_vm!.SongsToReplace, WavState.Outdated);
    private async void OnStart(object sender, RoutedEventArgs e) => await Main.StartQueueAsync();
    private void OnCancelAll(object sender, RoutedEventArgs e) => Run(_vm!.Queue.CancelAll);
    private void OnClear(object sender, RoutedEventArgs e) => Run(_vm!.Queue.ClearFinished);
    private void OnRetryAll(object sender, RoutedEventArgs e)
    {
        var failed = _vm!.QueueState.Jobs.Where(j => j.State == RenderState.Failed).Select(j => j.Id).ToList();
        Run(() => _vm.Queue.Retry(failed));
    }

    private void OnJobAction(object sender, RoutedEventArgs e)
    {
        var job = ((RenderItem)((FrameworkElement)sender).DataContext).Job;
        if (job.IsOpen) Run(() => _vm!.Queue.Cancel(job.Id));
        else Run(() => _vm!.Queue.Retry([job.Id]));
    }

    // The queue writes to the database, which can wait for another process.
    private static void Run(Action change) => Task.Run(() =>
    {
        try { change(); }
        catch (Exception e) { Log.Error("Changing the queue", e); }
    });
}
