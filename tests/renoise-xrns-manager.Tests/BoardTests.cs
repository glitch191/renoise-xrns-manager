using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RenoiseXrnsManager.Audio;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;
using RenoiseXrnsManager.Rendering;
using RenoiseXrnsManager.Views;

namespace RenoiseXrnsManager.Tests;

/// <summary>Runs the real main window outside the visible screen area.</summary>
public sealed class BoardTests : IDisposable
{
    private const string DragFormat = "renoise-xrns-manager/songs";
    private readonly TestLibrary _library = new();
    public void Dispose() => _library.Dispose();

    [Fact]
    public async Task Songs_can_be_dropped_anywhere_on_another_column()
    {
        for (var i = 0; i < 6; i++) _library.AddSong($"Song {i}.xrns");
        AudioTests.WriteTone(_library.File("Song 5.wav"), new NAudio.Wave.WaveFormat(44100, 16, 2), 30);
        _library.Sync();
        var releaseId = _library.Song("Song 5.xrns").Id;
        _library.Database.SetStatus(new Dictionary<long, int> { [releaseId] = SongStatus.Release });

        var finished = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            _ = RunAsync(finished);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // On a card, on the empty part of a list, on a header and on a collapsed column.
        Assert.Equal(SongStatus.Release, _library.Song("Song 0.xrns").Status);
        Assert.Equal(SongStatus.Release, _library.Song("Song 1.xrns").Status);
        Assert.Equal(SongStatus.Potential, _library.Song("Song 2.xrns").Status);
        Assert.Equal(SongStatus.Draft, _library.Song("Song 3.xrns").Status);
        Assert.Equal(SongStatus.InProgress, _library.Song("Song 4.xrns").Status);
    }

    private async Task RunAsync(TaskCompletionSource finished)
    {
        try
        {
            // The resources of the application without its own startup.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (var theme in new[] { "Colors", "Controls" })
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/renoise-xrns-manager;component/Themes/{theme}.xaml") });
            app.Resources["UiScale"] = new ScaleTransform(1.25, 1.25);
            var settings = new Settings { MusicFolders = [_library.Music], ExcludedFolders = [], CollapsedColumns = [SongStatus.InProgress], ShowFolders = false, ShowDetails = false };
            using var service = new LibraryService(_library.Database);
            using var player = new AudioPlayer { Volume = 0 };
            var renoise = new RenoiseHost(settings);
            var vm = new MainViewModel(_library.Paths, settings, service, player, new RenderQueue(_library.Database, settings, renoise, Path.Combine(_library.Paths.DataDir, "bridge")), renoise);
            var window = new MainWindow(vm, _library.Paths) { ShowActivated = false, ShowInTaskbar = false };
            Assert.Equal($"renoise-xrns-manager v{SettingsView.AppVersion}", window.Title);
            window.SourceInitialized += (_, _) =>
            {
                HwndSource.FromHwnd(new WindowInteropHelper(window).Handle).AddHook(AllowLargerThanScreen);
                (window.Left, window.Top, window.Width, window.Height) = (-9000, 0, 1900, 900);
            };
            service.SetScope([_library.Music], []);
            service.Start();
            window.Show();
            Assert.Equal((1900, 900), (window.ActualWidth, window.ActualHeight));
            await Until(() => vm.AllSongs.Count == 6 && Lists(window).Count >= 6 && Lists(window)[^1].Items.Count == 1);

            var release = Column(window, SongStatus.Release);
            await DropAsync(vm, ["Song 0", "Song 1"], release, new Point(80, 60)); // on the card
            await DropAsync(vm, ["Song 2"], Column(window, SongStatus.Potential), new Point(80, 400));
            await DropAsync(vm, ["Song 3"], Column(window, SongStatus.Draft), new Point(60, 14));
            await DropAsync(vm, ["Song 4"], Column(window, SongStatus.InProgress), new Point(20, 300));
            await CheckGhostAsync(window);
            await CheckStatusesAsync(window, vm);

            await CheckArrangementAsync(window, vm);
            await CheckTagsAsync(vm);
            await CheckSearchAndProgressAsync(window, vm);

            // Choosing another song ends the one that is playing.
            var song = vm.AllSongs.Single(s => s.Name == "Song 5");
            var waveform = (WaveformView)window.FindName("WaveformArea");
            var slider = (FrameworkElement)window.FindName("PositionSlider");
            double Y(string name, double part) => ((FrameworkElement)window.FindName(name)) is var e ? e.TranslatePoint(new Point(0, e.ActualHeight * part), window).Y : 0;
            // Without a WAV, the position is level with the controls on both sides.
            vm.SetSelection([vm.AllSongs.Single(s => s.Name == "Song 0")]);
            window.UpdateLayout();
            foreach (var name in new[] { "PositionSlider", "PositionText", "DurationText", "VolumeSlider" }) Assert.Equal(Y("PlayButton", 0.5), Y(name, 0.5), 1.0);
            var height = Y("PlayButton", 0.5);
            vm.SetSelection([song]);
            await Until(() => waveform.HasWaveform);
            Assert.Equal(slider.ActualWidth, waveform.ActualWidth, 0.5);
            Assert.Equal(slider.TranslatePoint(new Point(), window).X, waveform.TranslatePoint(new Point(), window).X, 0.5);

            // With one, the controls do not move, and the waveform and the position are above and below their middle.
            window.UpdateLayout();
            Assert.Equal(height, Y("PlayButton", 0.5), 0.1);
            Assert.Equal(height, Y("LoopBox", 1), 1.5);
            Assert.Equal(height, Y("AutoPlayBox", 0), 1.5);
            Assert.True(Y("WaveformArea", 0.5) < height && Y("PositionSlider", 0.5) > height);

            // A press and a release on the waveform choose a place. The mouse itself is not moved.
            var chosen = new List<double?>();
            waveform.Chosen += chosen.Add;
            foreach (var kind in new[] { UIElement.MouseLeftButtonDownEvent, UIElement.MouseLeftButtonUpEvent })
                waveform.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = kind });
            Assert.NotNull(Assert.Single(chosen));
            Assert.Equal(0.5, waveform.ProgressAt(waveform.ActualWidth / 2), 0.001);
            await Until(() => vm.Playing is null || player.State == PlayerState.Playing);
            await player.StopAsync();
            await Until(() => vm.Playing is null);

            // It starts the selected song there, or moves the one that is playing.
            window.OnWaveformChosen(0.5);
            Assert.Equal(song, vm.Playing);
            await Until(() => player.State == PlayerState.Playing || vm.HasMessage);
            if (player.State == PlayerState.Playing) // computers without an audio device cannot play
            {
                Assert.InRange(player.Position.TotalSeconds, 14.9, 16);
                window.OnWaveformPointing(0.9);
                window.OnWaveformPointing(0.8);
                Assert.InRange(player.Position.TotalSeconds, 14.9, 17); // only the release moves it
                window.OnWaveformChosen(0.8);
                await Until(() => player.Position.TotalSeconds > 20);
                Assert.InRange(player.Position.TotalSeconds, 23.8, 25);

                // The handle advances on the frames of the screen, a little each time and never back.
                var range = (System.Windows.Controls.Slider)slider;
                Assert.InRange(range.Value, 23.8, 25.5);
                var values = new List<double>();
                range.ValueChanged += (_, e) => values.Add(e.NewValue);
                await Task.Delay(1000);
                var steps = values.Zip(values.Skip(1), (a, b) => b - a).ToList();
                Assert.True(steps.Count > 25, $"Only {steps.Count} steps in one second.");
                Assert.All(steps, step => Assert.True(step > 0));
                TestContext.Current.TestOutputHelper?.WriteLine($"{steps.Count} steps per second, longest {steps.Max() * 1000:0.0} ms");

                // Closing the window ends the music, also when the application stays in the notification area.
                settings.CloseBehavior = CloseBehavior.KeepInNotificationArea;
                window.Close();
                Assert.False(window.IsVisible);
                await Until(() => player.State == PlayerState.Stopped && vm.Playing is null);
                settings.CloseBehavior = CloseBehavior.Quit;
                window.Show();
            }
            vm.SetSelection([vm.AllSongs.Single(s => s.Name == "Song 0")]);
            await Until(() => vm.Playing is null && !waveform.HasWaveform); // Song 0 has no WAV
            await CheckDetailsAndAutoPlayAsync(window, vm, song);
            window.Close();
            finished.TrySetResult();
        }
        catch (Exception e) { finished.TrySetException(e); }
        finally { Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
    }

    [Fact]
    public void Card_follows_the_pointer_the_same_way_at_every_frame_rate()
    {
        static Point After(double seconds, int rate)
        {
            var spring = new Spring(new Point(0, 0));
            for (var i = 0; i < seconds * rate; i++) spring.Advance(new Point(500, 100), 1.0 / rate);
            return spring.Position;
        }
        Assert.InRange(After(0.05, 60).X, 50, 400); // late at first
        Assert.InRange(After(0.6, 60).X, 499, 501); // then exactly at the pointer
        foreach (var time in new[] { 0.05, 0.1, 0.2 }) Assert.InRange(After(time, 360).X - After(time, 60).X, -5, 5);
    }

    private async Task CheckDetailsAndAutoPlayAsync(MainWindow window, MainViewModel vm, SongItem song)
    {
        var details = (DetailsView)window.FindName("Details");
        var (depth, rate) = ((System.Windows.Controls.TextBlock)details.FindName("DepthText"), (System.Windows.Controls.TextBlock)details.FindName("RateText"));
        Assert.Equal(Visibility.Collapsed, depth.Visibility);
        Assert.Equal(Visibility.Collapsed, rate.Visibility);

        // The option is stored, and selecting the card is then enough to play it.
        var option = (System.Windows.Controls.CheckBox)window.FindName("AutoPlayBox");
        Assert.False(option.IsChecked);
        option.IsChecked = true;
        Assert.True(Settings.Load(_library.Paths).AutoPlay);
        var list = Lists(window).Single(l => l.Items.Contains(song));
        list.SelectedItem = song;
        Assert.Equal(song, vm.Playing);
        var format = Audio.WavFormat.Read(song.Entry.Wav!.Path);
        await Until(() => rate.Text == $"{format.SampleRate} Hz" && depth.Text.StartsWith($"{format.BitDepth} bit", StringComparison.Ordinal));
        Assert.Equal(Visibility.Visible, depth.Visibility);
        await vm.Player.StopAsync();
        option.IsChecked = false;
        Assert.False(Settings.Load(_library.Paths).AutoPlay);
    }

    private static async Task CheckStatusesAsync(MainWindow window, MainViewModel vm)
    {
        string[] Titles() => [.. Descendants(window).OfType<System.Windows.Controls.Border>().Where(b => b.Name == "Frame")
            .OrderBy(b => b.TranslatePoint(new Point(), window).X).Select(b => ((StatusColumn)b.DataContext).Title)];
        static Color Outline(FrameworkElement column) => ((SolidColorBrush)((System.Windows.Controls.Border)column).BorderBrush).Color;
        Assert.Equal(["To sort", "Draft", "Potential", "In progress", "Finalizing", "Release"], Titles());
        Color first = Outline(Column(window, SongStatus.ToSort)), last = Outline(Column(window, SongStatus.Release));
        Assert.True(first.R > first.G && last.G > last.R, "From red to green.");

        // A new column works like the others, also after it was moved.
        var id = (await vm.Library.UpdateAsync(db => db.AddStatus("Mixed", 0x112233)))!.Value;
        await Until(() => Titles().Contains("Mixed"));
        await DropAsync(vm, ["Song 1"], Column(window, id), new Point(80, 60));
        await vm.Library.UpdateAsync(db => { db.MoveStatus(id, -1); db.RenameStatus(id, "Mix"); db.SetStatusColor(id, 0x445566); });
        await Until(() => Titles() is [.., "Mix", "Release"]);
        Assert.Equal(Color.FromRgb(0x44, 0x55, 0x66), Outline(Column(window, id)));
        Assert.Equal("Mix", vm.AllSongs.Single(s => s.Name == "Song 1").StatusLabel);
        await DropAsync(vm, ["Song 3"], Column(window, id), new Point(80, 60));
        await Until(() => Descendants(Column(window, id)).OfType<System.Windows.Controls.ListBoxItem>().Count() == 2);
        window.SelectSongs([vm.AllSongs.Single(s => s.Name == "Song 3").Id]);
        Assert.Equal("Song 3", vm.Current?.Name); // the selection follows the moved column

        vm.Filter = vm.Filter with { Statuses = new HashSet<int> { id } };
        Assert.Equal("Status: Mix", vm.StatusFilterLabel);
        await vm.Library.UpdateAsync(db => db.DeleteStatus(id, SongStatus.Draft));
        await Until(() => !Titles().Contains("Mix"));
        Assert.Equal("Status: any", vm.StatusFilterLabel);
        Assert.Equal("Draft", vm.AllSongs.Single(s => s.Name == "Song 1").StatusLabel);
        await DropAsync(vm, ["Song 1"], Column(window, SongStatus.Release), new Point(80, 60));
    }

    private static async Task CheckArrangementAsync(MainWindow window, MainViewModel vm)
    {
        var column = Column(window, SongStatus.Release);
        var list = Descendants(column).OfType<SongListBox>().Single();
        var state = (StatusColumn)column.DataContext;
        var layer = (System.Windows.Controls.Canvas)window.FindName("DragLayer");
        string[] Names() => [.. state.Items.Select(s => s.Name)];
        System.Windows.Controls.ListBoxItem Card(string name) => (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(state.Items.Single(s => s.Name == name));
        // A place inside the card, from its top (0) to its bottom (1).
        Point On(string name, double part) { var card = Card(name); return card.TranslatePoint(new Point(30, card.ActualHeight * part), column); }
        void Drag(string[] names, Point to) { vm.SetSelection([.. vm.AllSongs.Where(s => names.Contains(s.Name))]); Drop(column, to); }
        async Task Shows(params string[] names) { await Until(() => Names().SequenceEqual(names)); list.UpdateLayout(); }
        await Shows("Song 0", "Song 1", "Song 5");

        // With another order a drop in the same column explains what to do.
        Drag(["Song 5"], On("Song 0", 0.1));
        Assert.Contains("manual order", vm.Message);
        vm.Message = null;

        vm.SetBoardLayout(SongOrder.NameDown, false);
        await Shows("Song 5", "Song 1", "Song 0");
        vm.SetColumnLayout(state.Status, new ColumnLayout(SongOrder.Manual, true));
        Assert.Equal(SongOrder.NameDown, vm.Columns[0].Order);
        Assert.False(vm.Columns[0].IsCompact);
        var start = Names();
        await Until(() => Card("Song 0").ActualHeight is > 20 and < 60);
        TestContext.Current.TestOutputHelper?.WriteLine($"Compact card: {Card("Song 0").ActualHeight}");

        Drag([start[2]], On(start[0], 0.2));
        await Shows(start[2], start[0], start[1]);
        Assert.Empty(layer.Children); // the line is gone
        Drag([start[2]], On(start[0], 0.9));
        await Shows(start[0], start[2], start[1]);
        Drag([start[0], start[2]], new Point(80, 420)); // below the last card
        await Shows(start[1], start[0], start[2]);
        Drag([start[1]], On(start[1], 0.9)); // the same place is no change
        await Task.Delay(100);

        // Songs outside the view can be reached during a drag.
        vm.SetColumnLayout(state.Status, new ColumnLayout(SongOrder.Manual));
        window.Height = 500;
        await Until(() => Card(start[1]).ActualHeight > 80 && list.ActualHeight < 200);
        double Offset() => -Card(start[1]).TranslatePoint(new Point(), list).Y;
        var offset = Offset();
        for (var i = 0; i < 3; i++) { list.ScrollDuringDrag(new Point(30, list.ActualHeight - 5)); await Task.Delay(40); }
        Assert.InRange(Offset() - offset, 10, 300);
        for (var i = 0; i < 12; i++) { list.ScrollDuringDrag(new Point(30, 5)); await Task.Delay(40); }
        Assert.Equal(offset, Offset(), 0.5);
        window.Height = 900;
        vm.SetColumnLayout(state.Status, new ColumnLayout(SongOrder.Manual, true));
        await Until(() => Card(start[1]).ActualHeight < 60 && list.ActualHeight > 300);

        // A hidden song keeps its place, and a song of another column arrives where it is dropped.
        vm.SearchText = "Song";
        vm.Filter = vm.Filter with { Search = start[0] };
        await Shows(start[0]);
        vm.ClearFilters();
        await Shows(start[1], start[0], start[2]);
        Drag(["Song 4"], On(start[0], 0.8));
        await Shows(start[1], start[0], "Song 4", start[2]);

        // Pinned songs stay on top, in every order.
        await vm.PinAsync([vm.AllSongs.Single(s => s.Name == "Song 4")], true);
        await Shows("Song 4", start[1], start[0], start[2]);
        Drag([start[2]], On("Song 4", 0.1));
        await Shows("Song 4", start[2], start[1], start[0]);
        vm.SetColumnLayout(state.Status, new ColumnLayout());
        await Shows("Song 4", "Song 5", "Song 1", "Song 0");
        Assert.False(state.IsCompact);
        vm.SetColumnLayout(state.Status, new ColumnLayout(SongOrder.Manual));
        await Shows("Song 4", start[2], start[1], start[0]);

        foreach (var expected in new[] { new[] { "Song 4", start[1], start[0], start[2] }, [start[1], start[0], "Song 4", start[2]], [start[1], start[0], start[2]], [start[0], start[2], start[1]], [start[2], start[0], start[1]], start })
        {
            await vm.UndoAsync();
            await Shows(expected);
        }
        Assert.Equal(SongStatus.InProgress, vm.AllSongs.Single(s => s.Name == "Song 4").Status);
        vm.SetColumnLayout(state.Status, new ColumnLayout());
        vm.SetBoardLayout(SongOrder.NameUp, false);
        await Shows("Song 0", "Song 1", "Song 5");
    }

    private static async Task CheckTagsAsync(MainViewModel vm)
    {
        // Two tags in quick succession, before the first one is shown.
        SongItem Song() => vm.AllSongs.Single(s => s.Name == "Song 4");
        await Task.WhenAll(vm.AddTagAsync([Song()], "First"), vm.AddTagAsync([Song()], "Second"));
        await Until(() => Song().Tags.Count > 0);
        Assert.Equal(["First", "Second"], Song().Tags.Select(t => t.Name));

        // What is being typed stays when something else changes in the library.
        var manager = new TagManagerView(vm, new DialogHost(new System.Windows.Controls.Grid()));
        manager.TagsList.SelectedIndex = 0;
        manager.NameBox.Text = "Firs";
        manager.MergeBox.SelectedIndex = 0;
        await vm.Library.UpdateAsync(db => db.SetNote(Song().Id, "changed"));
        await Until(() => Song().Song.Note == "changed");
        Assert.Equal(("Firs", 0), (manager.NameBox.Text, manager.MergeBox.SelectedIndex));
        await vm.AddTagAsync([vm.AllSongs.Single(s => s.Name == "Song 3")], "Second");
        await Until(() => ((TagManagerView.Row)manager.TagsList.Items[1]).Count == 2);
        Assert.Equal(("Firs", 0), (manager.NameBox.Text, manager.MergeBox.SelectedIndex));
        await vm.Library.UpdateAsync(db => db.RenameTag(Song().Tags[0].Id, "Primary"));
        await Until(() => manager.NameBox.Text == "Primary");
    }

    private static async Task CheckSearchAndProgressAsync(MainWindow window, MainViewModel vm)
    {
        var search = (System.Windows.Controls.TextBox)window.FindName("SearchBox");
        var clear = (System.Windows.Controls.Button)window.FindName("ClearSearchButton");
        Assert.False(clear.IsVisible);
        search.Text = "Song 3";
        await Until(() => clear.IsVisible && vm.SearchText == "Song 3");
        clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal("", search.Text);
        Assert.Equal("", vm.SearchText);
        await Until(() => !clear.IsVisible);

        // Three values per second become a movement on every frame, never backwards and never past the value.
        var bar = new SmoothProgressBar { Width = 200, Height = 4 };
        var layer = (System.Windows.Controls.Canvas)window.FindName("DragLayer");
        layer.Children.Add(bar);
        await Task.Delay(50);
        var shown = new List<double>();
        void OnFrame(object? sender, EventArgs e) { if (shown.Count == 0 || shown[^1] != bar.Shown) shown.Add(bar.Shown); }
        CompositionTarget.Rendering += OnFrame;
        foreach (var value in new[] { 10, 20, 30, 40 })
        {
            bar.Value = value;
            await Task.Delay(300);
            Assert.InRange(bar.Shown, 0, value / 100.0);
        }
        await Until(() => bar.Shown > 0.399);
        CompositionTarget.Rendering -= OnFrame;
        if (SystemParameters.ClientAreaAnimation) Assert.True(shown.Count > 30, $"Only {shown.Count} steps.");
        Assert.Equal(shown.Order(), shown);
        bar.Value = 5; // the next song starts again without moving back slowly
        Assert.Equal(0.05, bar.Shown, 0.001);
        layer.Children.Remove(bar);
    }

    private static async Task CheckGhostAsync(MainWindow window)
    {
        var cards = Descendants(Lists(window)[^1]).OfType<System.Windows.Controls.ListBoxItem>().ToList();
        Assert.Equal(3, cards.Count);
        foreach (var each in cards)
        {
            // The picture shows the whole card, wherever the card is in its list.
            var picture = DragGhost.Picture(each);
            foreach (var (x, y) in new[] { (0.5, 0.05), (0.5, 0.5), (0.5, 0.95), (0.05, 0.5), (0.95, 0.5) })
            {
                var pixel = new byte[4];
                picture.CopyPixels(new Int32Rect((int)(x * picture.PixelWidth), (int)(y * picture.PixelHeight), 1, 1), pixel, 4, 0);
                Assert.Equal(255, pixel[3]);
            }
        }
        var card = cards[^1];
        var pointer = card.PointToScreen(new Point(20, 10));
        var layer = (System.Windows.Controls.Canvas)window.FindName("DragLayer");
        var start = card.TranslatePoint(new Point(), layer);
        using (var ghost = new DragGhost(layer, card, new Point(20, 10), 2, () => pointer))
        {
            Assert.InRange((ghost.Position - start).Length, 0, 1.5); // starts on the card
            pointer.Offset(500, 125); // 400 and 100 at 125%
            await Until(() => (ghost.Position - start).X > 20);
            // Without the "Animation effects" of Windows, as on build servers, it goes there at once.
            if (SystemParameters.ClientAreaAnimation) Assert.True((ghost.Position - start).X < 395, "The card must not jump to the pointer.");
            await Until(() => (ghost.Position - start - new Vector(400, 100)).Length < 1.5);
        }
        Assert.Empty(layer.Children);
    }

    private static async Task DropAsync(MainViewModel vm, string[] names, FrameworkElement target, Point position)
    {
        vm.SetSelection([.. vm.AllSongs.Where(s => names.Contains(s.Name))]);
        Drop(target, position);
        var status = ((StatusColumn)target.DataContext).Status;
        await Until(() => vm.AllSongs.Where(s => names.Contains(s.Name)).All(s => s.Status == status));
    }

    /// <summary>Calls the drop target that Windows calls at the end of a drag.</summary>
    private static void Drop(FrameworkElement target, Point position)
    {
        var source = (HwndSource)PresentationSource.FromVisual(target)!;
        var pointer = GetProp(source.Handle, "OleDropTargetInterface");
        Assert.NotEqual(0, pointer);
        var dropTarget = Marshal.GetObjectForIUnknown(pointer);
        var contract = dropTarget.GetType().GetInterfaces().Single(i => i.Name.EndsWith("DropTarget", StringComparison.Ordinal));
        var screen = target.PointToScreen(position);
        var point = (long)(uint)(int)screen.X | (long)(int)screen.Y << 32;
        var data = new DataObject(DragFormat, true);

        int Call(string name, params object[] arguments)
        {
            var method = contract.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single(m => m.Name.EndsWith(name, StringComparison.Ordinal));
            method.Invoke(dropTarget, arguments);
            return (int)arguments[^1];
        }

        const int move = 2;
        Assert.Equal(move, Call("DragEnter", data, 1, point, move));
        Assert.Equal(move, Call("DragOver", 1, point, move));
        Assert.Equal(move, Call("Drop", data, 0, point, move));
    }

    /// <summary>Windows limits a window to the size of the screen, which is small on build servers. The columns need more room.</summary>
    private static nint AllowLargerThanScreen(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int getMinMaxInfo = 0x24, maxTrackSize = 32; // offset of ptMaxTrackSize in MINMAXINFO
        if (message == getMinMaxInfo)
        {
            Marshal.WriteInt32(lParam, maxTrackSize, 8000);
            Marshal.WriteInt32(lParam, maxTrackSize + 4, 8000);
        }
        return 0;
    }

    private static FrameworkElement Column(DependencyObject window, int status) =>
        Descendants(window).OfType<System.Windows.Controls.Border>().First(b => b.Name == "Frame" && b.DataContext is StatusColumn c && c.Status == status);

    private static List<SongListBox> Lists(DependencyObject window) =>
        [.. Descendants(window).OfType<SongListBox>().Where(l => l.DataContext is StatusColumn).OrderBy(l => l.TranslatePoint(new Point(), (UIElement)window).X)];

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var deeper in Descendants(child)) yield return deeper;
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.True(i < 400, "The window did not reach the expected state.");
            await Task.Delay(20);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetProp(nint window, string name);
}
