using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RenoiseXrnsManager.Audio;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;
using RenoiseXrnsManager.Rendering;

namespace RenoiseXrnsManager.Views;

public partial class MainWindow : Window
{
    /// <summary>Widths without zoom: 1360 is 1700 physical pixels at 125%.</summary>
    private const double WideLayout = 1360;
    /// <summary>2300 physical pixels at 125%: room for the details and the queue side by side.</summary>
    private const double ExtraWideLayout = 1840;
    private const string DragFormat = "renoise-xrns-manager/songs";

    private readonly MainViewModel _vm;
    private readonly AppPaths _paths;
    private readonly DialogHost _dialogs;
    private readonly DispatcherTimer _messageTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly List<SongListBox> _lists = [];
    private readonly HashSet<SongListBox> _knownLists = [];
    private bool _syncingSelection, _updatingSlider, _draggingSlider, _quitting, _adapting, _queueShown;
    private bool _narrowFolders, _narrowDetails; // choices in a narrow window are not remembered
    private int _expandCounter;
    private PlaybackClock _playbackClock;
    private bool _followingPlayback;
    private int _seeks;
    private List<object> _keptSelection = [];
    private object? _keptFocus;

    public MainWindow(MainViewModel vm, AppPaths paths)
    {
        InitializeComponent();
        Title = $"renoise-xrns-manager v{SettingsView.AppVersion}";
        _vm = vm;
        _paths = paths;
        _dialogs = new DialogHost(DialogLayer);
        DataContext = vm;
        SongMenu = CreateSongMenu();
        vm.BeforeRefresh += RememberSelection;
        vm.AfterRefresh += RestoreSelection;
        vm.PropertyChanged += (_, e) => OnViewModelChanged(e.PropertyName);
        Details.Attach(vm);
        vm.QueueUpdated += Details.Refresh;
        QueueList.Attach(vm);
        _queueShown = vm.QueueState.OpenCount > 0;
        VolumeSlider.Value = vm.Settings.Volume;
        AutoPlayBox.IsChecked = vm.Settings.AutoPlay;
        LoopBox.IsChecked = vm.Player.Loop = vm.Settings.Loop;
        // Not the click, because assistive programs switch a check box without one.
        AutoPlayBox.Checked += OnAutoPlayChanged;
        AutoPlayBox.Unchecked += OnAutoPlayChanged;
        LoopBox.Checked += OnLoopChanged;
        LoopBox.Unchecked += OnLoopChanged;
        _messageTimer.Tick += (_, _) => vm.Message = null;
        IsVisibleChanged += (_, _) => FollowPlayback();
        StateChanged += (_, _) => FollowPlayback();
        PositionSlider.ValueChanged += OnPositionChanged;
        vm.SelectionUpdated += UpdateWaveform;
        WaveformArea.Pointing += OnWaveformPointing;
        WaveformArea.Chosen += OnWaveformChosen;
        PositionSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _draggingSlider = true));
        PositionSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { _draggingSlider = false; Seek(); }));
        MainArea.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnAnyClick));
        Root.SizeChanged += (_, _) => AdaptLayout();
        vm.Columns.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FitColumns);
        SongArea.SizeChanged += (_, _) => { FitColumns(); ListColumns.Current.Adapt(SongArea.ActualWidth); };
        Activated += (_, _) => vm.Library.RequestScan(); // safety net for drives that report no events
        SourceInitialized += (_, _) => { UseDarkTitleBar(); RestorePlacement(); };
        Loaded += OnLoaded;
        OnViewModelChanged(nameof(vm.IsListView));
        OnViewModelChanged(nameof(vm.SortColumn));
    }

    public event Action? QuitRequested;
    public event Action? CloseBehaviorChanged;

    public ContextMenu SongMenu { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        FocusSongs();
        if (_vm.Settings.MusicFolders.Count == 0) await ChooseFirstFolderAsync();
    }

    private void OnViewModelChanged(string? property)
    {
        switch (property)
        {
            case nameof(_vm.IsListView):
                Board.Visibility = _vm.IsListView ? Visibility.Collapsed : Visibility.Visible;
                ListArea.Visibility = _vm.IsListView ? Visibility.Visible : Visibility.Collapsed;
                break;
            case nameof(_vm.SortColumn):
                foreach (var button in ListHeader.Children.OfType<Button>())
                {
                    var column = (string)button.Tag;
                    button.Content = column == _vm.SortColumn ? column + (_vm.SortDescending ? " \u2193" : " \u2191") : column;
                }
                break;
            case nameof(_vm.Message):
                _messageTimer.Stop();
                if (_vm.HasMessage) _messageTimer.Start();
                break;
            case nameof(_vm.PlayerState):
                UpdatePlayer();
                break;
            case nameof(_vm.FolderProblem):
                FolderProblemBar.Visibility = _vm.FolderProblem is null ? Visibility.Collapsed : Visibility.Visible;
                break;
        }
    }

    // Selection across the columns

    private void OnSongListLoaded(object sender, RoutedEventArgs e)
    {
        var list = (SongListBox)sender;
        if (_lists.Contains(list)) return;
        _lists.Add(list);
        if (!_knownLists.Add(list)) return; // its column was moved
        list.Unloaded += (_, _) =>
        {
            if (list.IsLoaded) return;
            _lists.Remove(list);
            if (list.DataContext is not StatusColumn column || !_vm.Columns.Contains(column)) _knownLists.Remove(list);
        };
        list.SelectionChanged += (_, args) => OnListSelectionChanged(list, args);
        list.OpenRequested += OpenSelected;
        list.DragRequested += DragSelected;
    }

    private void OnListSelectionChanged(SongListBox list, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != list || _syncingSelection) return;
        if (e.AddedItems.Count > 0 && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _syncingSelection = true;
            foreach (var other in _lists.Where(l => l != list)) other.UnselectAll();
            _syncingSelection = false;
        }
        PublishSelection();
    }

    private void PublishSelection() => _vm.SetSelection(
        _lists.SelectMany(l => l.SelectedItems.Cast<object>()).Select(SongListBox.SongOf).OfType<SongItem>().Distinct().ToList());

    private void RememberSelection()
    {
        _keptSelection = _lists.SelectMany(l => l.SelectedItems.Cast<object>()).ToList();
        _keptFocus = _lists.Select(l => l.FocusedItem).FirstOrDefault(i => i is not null);
        _syncingSelection = true;
    }

    private void RestoreSelection()
    {
        _syncingSelection = false;
        ApplySelection(_keptSelection, _keptFocus);
    }

    /// <summary>Selects songs wherever they are now, optionally giving one of them the focus.</summary>
    private void ApplySelection(IReadOnlyList<object> wanted, object? focus)
    {
        var rows = wanted.OfType<ListRow>().ToHashSet();
        var songs = wanted.Select(SongListBox.SongOf).OfType<SongItem>().ToHashSet();
        _syncingSelection = true;
        foreach (var list in _lists)
        {
            if (list.Items.Count == 0) { list.UnselectAll(); continue; }
            var items = list.Items.Cast<object>().Where(i => i is ListRow row ? rows.Contains(row) : i is SongItem song && songs.Contains(song)).ToList();
            if (list == SongTable)
            {
                // Rows change when grouping changes. Fall back to the first row of the song.
                var covered = items.Select(SongListBox.SongOf).ToHashSet();
                items.AddRange(songs.Where(s => !covered.Contains(s)).Select(s => _vm.Rows.FirstOrDefault(r => r.Song == s)).OfType<object>());
            }
            if (!list.SelectedItems.Cast<object>().ToHashSet().SetEquals(items)) list.SelectOnly(items);
        }
        _syncingSelection = false;
        PublishSelection();
        if (focus is not null) FocusSong(SongListBox.SongOf(focus), focus);
    }

    private void FocusSong(SongItem? song, object? item)
    {
        if (song is null) return;
        foreach (var list in _lists)
        {
            var target = list == SongTable
                ? (object?)_vm.Rows.FirstOrDefault(r => r.Equals(item)) ?? _vm.Rows.FirstOrDefault(r => r.Song == song)
                : list.Items.Contains(song) ? song : null;
            if (target is null) continue;
            if (!Equals(list.FocusedItem, target)) list.FocusItem(target);
            return;
        }
        FocusSongs();
    }

    public void SelectSongs(IReadOnlyList<long> ids)
    {
        var songs = ids.Select(_vm.Find).OfType<SongItem>().ToList<object>();
        ApplySelection(songs, songs.FirstOrDefault());
    }

    /// <summary>Puts the keyboard focus on the selected song, or on the first one.</summary>
    private void FocusSongs()
    {
        if (_vm.Selected.Count > 0 && _lists.Any(l => l.Items.Cast<object>().Any(i => SongListBox.SongOf(i) == _vm.Selected[0])))
        {
            FocusSong(_vm.Selected[0], null);
            return;
        }
        var list = OrderedLists.FirstOrDefault(l => l.IsVisible && l.Items.Count > 0);
        if (list is null || !list.FocusItem(list.Items.Cast<object>().First(i => SongListBox.SongOf(i) is not null))) Focus();
    }

    // Changes

    /// <summary>0 is the status of new songs, 1 to 9 are the others in the order of the columns.</summary>
    private void ChangeStatusByKey(int digit)
    {
        var status = digit == 0 ? _vm.Statuses.FirstOrDefault(s => s.Id == SongStatus.ToSort) : _vm.Statuses.Where(s => s.Id != SongStatus.ToSort).ElementAtOrDefault(digit - 1);
        if (status is not null) ChangeStatus(status.Id);
    }

    private async void ChangeStatus(int status)
    {
        var songs = _vm.Selected;
        if (songs.Count == 0) { _vm.Message = "Select one or more songs first."; return; }
        // On the board the song leaves its column, so the next one takes its place.
        SongItem? next = null;
        var column = _vm.IsListView ? null : _vm.Columns.FirstOrDefault(c => c.Status == songs[^1].Status);
        if (column is not null && column.Status != status)
        {
            var last = column.Items.IndexOf(songs[^1]);
            next = column.Items.Skip(last + 1).FirstOrDefault(s => !songs.Contains(s)) ?? column.Items.Take(last).LastOrDefault(s => !songs.Contains(s));
        }
        await _vm.SetStatusAsync(songs, status);
        SelectSongs(next is not null ? [next.Id] : [.. songs.Select(s => s.Id)]);
    }

    private async void Undo()
    {
        var songs = await _vm.UndoAsync();
        if (songs.Count > 0) SelectSongs(songs);
    }

    public void EditTags()
    {
        if (_vm.Selected.Count == 0) { _vm.Message = "Select one or more songs first."; return; }
        var view = new TagEntryView(_vm, _dialogs.CloseTop);
        var title = _vm.Current is { } song ? $"Tags of {song.Name}" : $"Tags of {_vm.Selected.Count} songs";
        _ = _dialogs.ShowAsync(title, view, 440, focus: view.InputBox);
    }

    public async void OpenSelected()
    {
        var songs = _vm.Selected.Where(s => !s.Song.IsMissing).ToList();
        if (songs.Count == 0) return;
        if (songs.Count > 1) { _vm.Message = "Select a single song to open it."; return; }
        var path = songs[0].Song.Path;
        var problem = await Task.Run(() =>
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return null;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
            {
                Log.Error("Opening a song", e);
                return "The song could not be opened. Check that Renoise is installed and associated with .xrns files. " + e.Message;
            }
        });
        if (problem is not null) _vm.Message = problem;
    }

    private ContextMenu CreateSongMenu()
    {
        var menu = new ContextMenu();
        MenuItem Add(string header, string gesture, Action action)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        var play = Add("Play or pause", "Space", _vm.PlayOrPause);
        var open = Add("Open in Renoise", "Enter", OpenSelected);
        Add("Edit tags", "T", EditTags);
        var pin = Add("", "", () => _ = _vm.PinAsync(_vm.Selected, !AllPinned()));
        var generate = Add("Generate WAV", "", () => _ = GenerateAsync(_vm.Selected, WavState.None));
        var replace = Add("Replace outdated WAV", "", () => _ = GenerateAsync(_vm.Selected, WavState.Outdated));
        menu.Opened += (_, _) =>
        {
            play.IsEnabled = _vm.Current is { WavState: not WavState.None };
            open.IsEnabled = _vm.Current is { Song.IsMissing: false };
            pin.Header = AllPinned() ? "Unpin" : "Pin to the top of the column";
            pin.Visibility = _vm.IsListView ? Visibility.Collapsed : Visibility.Visible;
            generate.IsEnabled = _vm.Selected.Any(s => CanGenerate(s, WavState.None));
            replace.IsEnabled = _vm.Selected.Any(s => CanGenerate(s, WavState.Outdated));
        };
        return menu;
    }

    private bool AllPinned() => _vm.Selected.Count > 0 && _vm.Selected.All(s => s.IsPinned);

    // Order and cards of the board

    private ContextMenu? _layoutMenu;

    private void OnBoardLayout(object sender, RoutedEventArgs e) => ShowLayoutMenu((Button)sender, false, _vm.Settings.BoardOrder, _vm.Settings.CompactCards,
        (order, compact) => _vm.SetBoardLayout(order!.Value, compact!.Value));

    private void OnColumnLayout(object sender, RoutedEventArgs e)
    {
        var status = ((StatusColumn)((FrameworkElement)sender).DataContext).Status;
        var layout = _vm.LayoutOf(status);
        ShowLayoutMenu((Button)sender, true, layout.Order, layout.Compact, (order, compact) => _vm.SetColumnLayout(status, new ColumnLayout(order, compact)));
    }

    /// <summary>Null stands for the choice of the board and is only offered for a column.</summary>
    private void ShowLayoutMenu(Button button, bool isColumn, SongOrder? order, bool? compact, Action<SongOrder?, bool?> choose)
    {
        var menu = _layoutMenu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        void Add(string label, bool isChecked, Action action)
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = isChecked };
            // Not the click, because assistive programs switch the item without one.
            item.Checked += OnChosen;
            item.Unchecked += OnChosen;
            menu.Items.Add(item);
            void OnChosen(object sender, RoutedEventArgs e) { menu.IsOpen = false; action(); }
        }
        if (isColumn) Add("Order of the board", order is null, () => choose(null, compact));
        foreach (var value in Enum.GetValues<SongOrder>()) Add(StatusColumn.OrderLabel(value), order == value, () => choose(value, compact));
        menu.Items.Add(new Separator());
        if (isColumn) Add("Cards of the board", compact is null, () => choose(order, null));
        Add("Full cards", compact == false, () => choose(order, false));
        Add("Compact cards", compact == true, () => choose(order, true));
        menu.Closed += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (!_dialogs.IsOpen && !IsTyping) FocusSongs(); });
        menu.IsOpen = true;
    }

    // WAV generation

    private bool CanGenerate(SongItem song, WavState state) => !song.Song.IsMissing && song.WavState == state && !_vm.IsInQueue(song);

    /// <summary>Adds the songs whose WAV is missing, or those whose WAV is outdated. The two are never mixed.</summary>
    public async Task GenerateAsync(IReadOnlyList<SongItem> songs, WavState state)
    {
        var wanted = songs.Where(s => CanGenerate(s, state)).ToList();
        if (wanted.Count == 0 || !await CheckRenoiseToolAsync()) return;
        if (state == WavState.Outdated && !await _dialogs.ConfirmAsync("Replace outdated WAV",
                $"Render {(wanted.Count == 1 ? $"\"{wanted[0].Name}\"" : $"{wanted.Count} songs")} again? {(wanted.Count == 1 ? "The" : "Each")} old WAV goes to the Recycle Bin once the new one is complete and checked.",
                wanted.Count == 1 ? "Replace WAV" : "Replace WAVs")) return;
        if (!_vm.QueueState.IsRunning && !await ConfirmStartAsync(wanted.Count + _vm.QueueState.OpenCount)) return;
        ShowQueue();
        await RunQueueAsync(() =>
        {
            _vm.Queue.Add(wanted.Select(s => s.Id), state == WavState.Outdated);
            _vm.Queue.Start();
        });
    }

    public async Task StartQueueAsync()
    {
        if (!await CheckRenoiseToolAsync() || !await ConfirmStartAsync(_vm.QueueState.OpenCount)) return;
        await RunQueueAsync(_vm.Queue.Start);
    }

    private async Task RunQueueAsync(Action change)
    {
        try { await Task.Run(change); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            Log.Error("Changing the queue", e);
            _vm.Message = "The queue could not be saved: " + e.Message;
        }
    }

    private async Task<bool> CheckRenoiseToolAsync()
    {
        var (state, _) = await Task.Run(_vm.Renoise.GetToolState);
        switch (state)
        {
            case ToolState.Installed: return true;
            case ToolState.RenoiseNotFound:
                _vm.Message = "Renoise was not found. Choose Renoise.exe in Settings, WAV generation.";
                return false;
        }
        if (await _dialogs.ConfirmAsync(state == ToolState.OtherVersion ? "Update the Renoise tool" : "Install the Renoise tool",
                "Renoise needs a small tool to render songs for this application. Renoise opens and installs it. Then start the generation again.",
                state == ToolState.OtherVersion ? "Update the tool" : "Install the tool")) InstallRenoiseTool();
        return false;
    }

    public async void InstallRenoiseTool()
    {
        try
        {
            await Task.Run(() => _vm.Renoise.InstallTool(_paths.DataDir));
            _vm.Message = "Renoise is installing the tool. If Renoise asks, accept.";
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Log.Error("Installing the Renoise tool", e);
            _vm.Message = "The tool could not be installed: " + e.Message;
        }
    }

    private async Task<bool> ConfirmStartAsync(int count)
    {
        var songs = count == 1 ? "1 song" : $"{count} songs";
        return await Task.Run(() => _vm.Renoise.IsRunning)
            ? await _dialogs.ConfirmAsync("Renoise is open",
                $"Save your song in Renoise first. Renoise then opens and renders {songs}, one at a time, and cannot be used until the end. Your .xrns files are not changed. The song that is open now is opened again at the end if it was saved as a file.",
                "I have saved, start")
            : await _dialogs.ConfirmAsync("Generate WAV files",
                $"Renoise starts, then opens and renders {songs}, one at a time. Do not use Renoise until the end. Your .xrns files are not changed.",
                "Start");
    }

    private void ShowQueue()
    {
        _queueShown = true;
        if (!IsWide) _narrowFolders = _narrowDetails = false;
        AdaptLayout();
    }

    private void OnClearSearch(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource(); // without the delay used while typing
        SearchBox.Focus();
    }

    // Keyboard

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? OnControlKey(key) : !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && OnPlainKey(key);
    }

    private bool OnControlKey(Key key)
    {
        switch (key)
        {
            case Key.OemPlus or Key.Add: StepZoom(1); return true;
            case Key.OemMinus or Key.Subtract: StepZoom(-1); return true;
            case Key.D0 or Key.NumPad0: SetZoom(Settings.DefaultZoom); return true;
            case Key.D when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): DiagnosticsVisible = !DiagnosticsVisible; return true;
        }
        if (_dialogs.IsOpen) return false;
        switch (key)
        {
            case Key.F: SearchBox.Focus(); SearchBox.SelectAll(); return true;
            case Key.D1 or Key.NumPad1: _vm.IsListView = false; FocusSongs(); return true;
            case Key.D2 or Key.NumPad2: _vm.IsListView = true; FocusSongs(); return true;
            case Key.Z when !IsTyping: Undo(); return true;
            case Key.Back when !IsTyping: _vm.ClearFilters(); return true;
        }
        return false;
    }

    private bool OnPlainKey(Key key)
    {
        if (key == Key.Escape)
        {
            if (_dialogs.IsOpen) { _dialogs.CancelTop(); return true; }
            if (IsTyping) { FocusSongs(); return true; }
            return false;
        }
        if (_dialogs.IsOpen) return false;
        if (key == Key.F1) { ShowHelp(); return true; }
        if (key == Key.Enter && SearchBox.IsKeyboardFocused) { FocusSongs(); return true; }
        if (IsTyping || IsInPopup) return false;

        var focused = Keyboard.FocusedElement;
        var focusList = _lists.FirstOrDefault(l => l.IsKeyboardFocusWithin);
        switch (key)
        {
            case Key.Space when focused is not ButtonBase: _vm.PlayOrPause(); return true;
            case Key.Enter when focusList is not null: OpenSelected(); return true;
            case Key.T: EditTags(); return true;
            case >= Key.D0 and <= Key.D9: ChangeStatusByKey(key - Key.D0); return true;
            case >= Key.NumPad0 and <= Key.NumPad9: ChangeStatusByKey(key - Key.NumPad0); return true;
            case Key.Left or Key.Right when focusList is not null && focusList != SongTable: MoveToColumn(focusList, key == Key.Right ? 1 : -1); return true;
        }
        return false;
    }

    private static bool IsTyping => Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem or MenuItem;

    private bool IsInPopup => Keyboard.FocusedElement is Visual visual && PresentationSource.FromVisual(visual) != PresentationSource.FromVisual(this);

    /// <summary>From left to right.</summary>
    private IEnumerable<SongListBox> OrderedLists => _lists.OrderBy(l => l.DataContext is StatusColumn column ? _vm.Columns.IndexOf(column) : -1);

    private void MoveToColumn(SongListBox from, int direction)
    {
        var columns = OrderedLists.Where(l => l != SongTable).ToList();
        var index = Math.Max(from.Items.IndexOf(from.FocusedItem ?? from.SelectedItem), 0);
        for (var i = columns.IndexOf(from) + direction; i >= 0 && i < columns.Count; i += direction)
        {
            var list = columns[i];
            if (!list.IsVisible || list.Items.Count == 0) continue;
            var song = (SongItem)list.Items[Math.Min(index, list.Items.Count - 1)];
            ApplySelection([song], song);
            return;
        }
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            StepZoom(Math.Sign(e.Delta));
            e.Handled = true;
        }
        base.OnPreviewMouseWheel(e);
    }

    /// <summary>After a click on a button the arrow keys and shortcuts go to the songs again.</summary>
    private void OnAnyClick(object sender, RoutedEventArgs e)
    {
        if (_layoutMenu?.IsOpen == true) return;
        if (e.OriginalSource is ToggleButton { IsChecked: true } toggle && (toggle == StatusFilterButton || toggle == TagFilterButton || toggle == WavFilterButton)) return;
        if (InputManager.Current.MostRecentInputDevice is MouseDevice)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (!_dialogs.IsOpen && !IsTyping && !IsInPopup) FocusSongs(); });
    }

    // Zoom and layout

    public void StepZoom(int direction) => SetZoom(Math.Round(_vm.Settings.Zoom * 20 + direction) / 20);

    public void SetZoom(double zoom)
    {
        zoom = Settings.ClampZoom(zoom);
        if (zoom == _vm.Settings.Zoom) return;
        _vm.Settings.Zoom = zoom;
        ((App)Application.Current).ApplyZoom(zoom);
        _vm.SaveSettings();
    }

    private bool IsWide => Root.ActualWidth >= WideLayout;
    private bool FoldersShown => IsWide ? _vm.Settings.ShowFolders ?? true : _narrowFolders;
    private bool DetailsShown => IsWide ? (_vm.Settings.ShowDetails ?? true) && (!_queueShown || Root.ActualWidth >= ExtraWideLayout) : _narrowDetails;

    private void AdaptLayout()
    {
        _adapting = true;
        FoldersToggle.IsChecked = FoldersShown;
        DetailsToggle.IsChecked = DetailsShown;
        QueueToggle.IsChecked = _queueShown;
        _adapting = false;
        FolderPanel.Visibility = FoldersShown ? Visibility.Visible : Visibility.Collapsed;
        DetailsPanel.Visibility = DetailsShown ? Visibility.Visible : Visibility.Collapsed;
        QueuePanel.Visibility = _queueShown ? Visibility.Visible : Visibility.Collapsed;
        // The long text would take the width of the position in a narrow window.
        AutoPlayBox.Content = Root.ActualWidth < 1000 ? "Play when selected" : "Play the WAV as soon as a song is selected";
    }

    private void OnToggleFolders(object sender, RoutedEventArgs e)
    {
        if (_adapting) return;
        var show = FoldersToggle.IsChecked == true;
        if (IsWide) { _vm.Settings.ShowFolders = show; _vm.SaveSettings(); }
        else { _narrowFolders = show; if (show) _narrowDetails = _queueShown = false; } // one panel at a time when space is short
        AdaptLayout();
    }

    private void OnToggleDetails(object sender, RoutedEventArgs e)
    {
        if (_adapting) return;
        var show = DetailsToggle.IsChecked == true;
        if (show && Root.ActualWidth < ExtraWideLayout) _queueShown = false; // it takes the place of the queue
        if (IsWide) { _vm.Settings.ShowDetails = show; _vm.SaveSettings(); }
        else { _narrowDetails = show; if (show) _narrowFolders = false; }
        AdaptLayout();
    }

    private void OnToggleQueue(object sender, RoutedEventArgs e)
    {
        if (_adapting) return;
        if (QueueToggle.IsChecked == true) ShowQueue();
        else { _queueShown = false; AdaptLayout(); }
    }

    /// <summary>Collapses columns instead of squeezing them when the window is too narrow for all.</summary>
    private void FitColumns()
    {
        var available = SongArea.ActualWidth - ColumnsPanel.Gap * (_vm.Columns.Count - 1);
        if (available <= 0) return;
        var candidates = _vm.Columns.Where(c => !c.UserCollapsed).OrderByDescending(c => c.LastExpanded).ToList();
        var fitting = Math.Max(1, (int)((available - _vm.Columns.Count * ColumnsPanel.CollapsedWidth) / (ColumnsPanel.MinColumnWidth - ColumnsPanel.CollapsedWidth)));
        for (var i = 0; i < candidates.Count; i++) candidates[i].AutoCollapsed = i >= fitting;
        InvalidateColumns();
    }

    private void InvalidateColumns()
    {
        // The panel is inside an items presenter and does not see changes of the column state.
        for (DependencyObject? element = _lists.FirstOrDefault(l => l != SongTable); element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is ColumnsPanel panel) { panel.InvalidateMeasure(); panel.InvalidateArrange(); return; }
    }

    private void OnToggleColumn(object sender, RoutedEventArgs e)
    {
        var column = (StatusColumn)((FrameworkElement)sender).DataContext;
        if (column.IsCollapsed) { column.UserCollapsed = column.AutoCollapsed = false; column.LastExpanded = ++_expandCounter; }
        else column.UserCollapsed = true;
        _vm.Settings.CollapsedColumns = [.. _vm.Columns.Where(c => c.UserCollapsed).Select(c => c.Status)];
        _vm.SaveSettings();
        FitColumns();
    }

    // Drag and drop

    /// <summary>Returns when the songs are dropped or the drag is canceled.</summary>
    internal void DragSelected(ListBoxItem card, Point grab)
    {
        if (_vm.IsListView || _vm.Selected.Count == 0) return;
        using var ghost = new DragGhost(DragLayer, card, grab, _vm.Selected.Count);
        DragDrop.DoDragDrop(card, new DataObject(DragFormat, true), DragDropEffects.Move);
        ShowDropLine(null, 0);
    }

    private System.Windows.Shapes.Rectangle? _dropLine;

    /// <summary>Shows where the songs would be inserted. Without a list the line disappears.</summary>
    private void ShowDropLine(SongListBox? list, int index)
    {
        if (list is null) { DragLayer.Children.Remove(_dropLine); _dropLine = null; return; }
        if (_dropLine is null) DragLayer.Children.Insert(0, _dropLine = new System.Windows.Shapes.Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = (Brush)FindResource("AccentBrush") });
        var place = list.TranslatePoint(new Point(4, list.GapAt(index) - 1.5), DragLayer);
        _dropLine.Width = Math.Max(0, list.ActualWidth - 8);
        Canvas.SetLeft(_dropLine, place.X);
        Canvas.SetTop(_dropLine, place.Y);
    }

    /// <summary>The place under the pointer in a column with the manual order. Null elsewhere, for example over the title.</summary>
    private (SongListBox List, int Index)? DropPlace(StatusColumn column, DragEventArgs e)
    {
        if (column.Order != SongOrder.Manual || column.IsCollapsed || _lists.Find(l => l.DataContext == column) is not { } list || e.GetPosition(list).Y < 0) return null;
        var index = list.InsertionIndex(e.GetPosition(list));
        // Pinned songs stay above the others.
        var pinned = column.Items.Count(s => s.IsPinned);
        if (_vm.Selected.All(s => !s.IsPinned)) index = Math.Max(index, pinned);
        else if (_vm.Selected.All(s => s.IsPinned)) index = Math.Min(index, pinned);
        return (list, index);
    }

    private void OnColumnDragOver(object sender, DragEventArgs e)
    {
        var accepted = e.Data.GetDataPresent(DragFormat);
        e.Effects = accepted ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        if (!accepted) return;
        ((Border)sender).Background = (Brush)FindResource("PressedBrush");
        var place = DropPlace((StatusColumn)((FrameworkElement)sender).DataContext, e);
        place?.List.ScrollDuringDrag(e.GetPosition(place.Value.List));
        ShowDropLine(place?.List, place?.Index ?? 0);
    }

    private void OnColumnDragLeave(object sender, DragEventArgs e)
    {
        ((Border)sender).ClearValue(Border.BackgroundProperty);
        ShowDropLine(null, 0);
    }

    private async void OnColumnDrop(object sender, DragEventArgs e)
    {
        OnColumnDragLeave(sender, e);
        e.Handled = true;
        if (!e.Data.GetDataPresent(DragFormat)) return;
        var songs = _vm.Selected;
        var column = (StatusColumn)((FrameworkElement)sender).DataContext;
        if (DropPlace(column, e) is { } place) await _vm.PlaceAsync(songs, column, place.Index);
        else if (column.Order != SongOrder.Manual && songs.All(s => s.Status == column.Status))
            _vm.Message = $"To arrange the songs yourself, choose the manual order in the menu of the column \"{column.Title}\".";
        else await _vm.SetStatusAsync(songs, column.Status);
        SelectSongs([.. songs.Select(s => s.Id)]);
    }

    // Toolbar

    private void OnStatusFilterOpened(object? sender, EventArgs e)
    {
        StatusFilterItems.Children.Clear();
        foreach (var status in _vm.Statuses)
            AddFilterBox(StatusFilterItems, status.Name, null, _vm.Filter.Statuses.Contains(status.Id), on =>
                _vm.Filter = _vm.Filter with { Statuses = Toggle(_vm.Filter.Statuses, status.Id, on) });
    }

    private void OnTagFilterOpened(object? sender, EventArgs e)
    {
        TagFilterItems.Children.Clear();
        AddFilterBox(TagFilterItems, "Untagged", null, _vm.Filter.Untagged, on =>
        {
            _vm.Filter = _vm.Filter with { Untagged = on, Tags = on ? new HashSet<long>() : _vm.Filter.Tags };
            if (on) OnTagFilterOpened(sender, e);
        });
        foreach (var tag in _vm.Tags)
            AddFilterBox(TagFilterItems, tag.Name, tag.Brush, _vm.Filter.Tags.Contains(tag.Id), on =>
            {
                _vm.Filter = _vm.Filter with { Tags = Toggle(_vm.Filter.Tags, tag.Id, on), Untagged = false };
                ((CheckBox)TagFilterItems.Children[0]).IsChecked = false;
            });
        TagFilterItems.Children.Add(new TextBlock
        {
            Text = _vm.Tags.Count == 0 ? "No tag yet. Press T to add one." : "Songs must have all checked tags.",
            Style = (Style)FindResource("Muted"), Margin = new Thickness(2, 4, 2, 4),
        });
    }

    private void OnWavFilterOpened(object? sender, EventArgs e)
    {
        WavFilterItems.Children.Clear();
        foreach (WavState? state in new WavState?[] { null, WavState.None, WavState.Outdated, WavState.Ready })
        {
            var choice = new RadioButton { Content = state is { } s ? SongItem.WavStateLabel(s) : "Any", IsChecked = _vm.Filter.Wav == state, GroupName = "WavFilter" };
            choice.Click += (_, _) => _vm.Filter = _vm.Filter with { Wav = state };
            WavFilterItems.Children.Add(choice);
        }
    }

    private static HashSet<T> Toggle<T>(IReadOnlySet<T> set, T value, bool on)
    {
        var result = new HashSet<T>(set);
        if (on) result.Add(value); else result.Remove(value);
        return result;
    }

    private static void AddFilterBox(Panel panel, string label, Brush? color, bool isChecked, Action<bool> changed)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (color is not null) content.Children.Add(new System.Windows.Shapes.Rectangle { Width = 10, Height = 10, Fill = color, Margin = new Thickness(0, 1, 6, 0) });
        content.Children.Add(new TextBlock { Text = label, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = label });
        var box = new CheckBox { Content = content, IsChecked = isChecked };
        box.Click += (_, _) => changed(box.IsChecked == true);
        panel.Children.Add(box);
    }

    private void OnClearFilters(object sender, RoutedEventArgs e) => _vm.ClearFilters();
    private void OnSort(object sender, RoutedEventArgs e) => _vm.SortBy((string)((Button)sender).Tag);
    private void OnCloseMessage(object sender, RoutedEventArgs e) => _vm.Message = null;

    private void OnFolderSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderNode node) _vm.FilterFolder(node);
    }

    // The tree has no horizontal scrolling, and WPF would otherwise try to reveal the full width of a row.
    private void OnFolderBringIntoView(object sender, RequestBringIntoViewEventArgs e) => e.Handled = e.TargetRect.IsEmpty && sender != e.OriginalSource;

    // Dialogs

    private void ShowHelp() => _ = _dialogs.ShowAsync("Keyboard shortcuts", HelpContent.Create(this, _vm.Statuses), 640);
    private void OnHelp(object sender, RoutedEventArgs e) => ShowHelp();

    private void OnManageStatuses(object sender, RoutedEventArgs e) => _ = _dialogs.ShowAsync("Statuses", new StatusManagerView(_vm, _dialogs), 680);
    private void OnManageTags(object sender, RoutedEventArgs e) => _ = _dialogs.ShowAsync("Tags", new TagManagerView(_vm, _dialogs), 680);

    private async void OnSettings(object sender, RoutedEventArgs e)
    {
        var view = new SettingsView(this, _vm, _paths);
        await _dialogs.ShowAsync("Settings", view, 640, focus: view.FirstButton);
        CloseBehaviorChanged?.Invoke();
    }

    private void OnAddFolders(object sender, RoutedEventArgs e) => AddMusicFolders();

    /// <summary>Lets the user choose folders and adds them to the present ones.</summary>
    public void AddMusicFolders()
    {
        var present = _vm.Settings.MusicFolders;
        var folders = present;
        string? covered = null;
        foreach (var folder in FolderChoiceView.Browse(present.LastOrDefault(), true))
        {
            if (LibraryScope.Add(folders, folder, out var parent) is { } added) folders = added;
            else covered = $"\"{folder}\" is already part of {parent}. If its songs are not shown, look at the excluded sub folders in Settings.";
        }
        if (folders != present) SetMusicFolders(folders);
        if (covered is not null) _vm.Message = covered;
    }

    private async Task ChooseFirstFolderAsync()
    {
        var view = new FolderChoiceView(folder => { SetMusicFolders([folder]); _dialogs.CloseTop(); });
        await _dialogs.ShowAsync("Choose your music folder", view, 620, canCancel: false, focus: view.DefaultButton);
    }

    public void SetMusicFolders(List<string> folders)
    {
        _vm.Settings.MusicFolders = folders;
        _vm.SaveSettings();
        _vm.ClearFilters();
        _vm.Library.SetScope(folders, _vm.Settings.ExcludedFolders);
    }

    public Task<bool> ConfirmAsync(string title, string text, string confirmLabel) => _dialogs.ConfirmAsync(title, text, confirmLabel);

    public bool DiagnosticsVisible
    {
        get => Diagnostics.IsVisible;
        set => Diagnostics.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    // Player

    private void OnPlayClick(object sender, RoutedEventArgs e) => _vm.PlayOrPause();

    private void UpdatePlayer()
    {
        var state = _vm.PlayerState;
        PlayIcon.Text = state == PlayerState.Playing ? "\uE769" : "\uE768";
        PlayText.Text = state == PlayerState.Playing ? "Pause" : "Play";
        PositionSlider.IsEnabled = state != PlayerState.Stopped;
        _updatingSlider = true;
        PositionSlider.Maximum = Math.Max(_vm.Player.Duration.TotalSeconds, 0.1);
        _updatingSlider = false;
        DurationText.Text = Format(_vm.Player.Duration);
        UpdatePosition(_vm.Player.Position);
        FollowPlayback();
        UpdateWaveform();
    }

    /// <summary>Shows the loaded song, or the selected one while nothing is loaded.</summary>
    private void UpdateWaveform()
    {
        var wav = (_vm.Playing ?? _vm.Current)?.Entry.Wav;
        WaveformArea.Show(wav?.Path, wav?.ModifiedUtc ?? default);
        // Decided by the file and not by the waveform, which is read later: nothing moves between two songs with a WAV.
        foreach (var element in new FrameworkElement[] { PositionText, PositionSlider, DurationText })
        {
            Grid.SetRow(element, wav is null ? 0 : 1);
            Grid.SetRowSpan(element, wav is null ? 2 : 1);
        }
    }

    /// <summary>
    /// Moves the position on every frame of the screen, whatever its frequency. Nothing runs while no song plays or
    /// the window cannot be seen.
    /// </summary>
    private void FollowPlayback()
    {
        var follow = _vm.PlayerState == PlayerState.Playing && IsVisible && WindowState != WindowState.Minimized;
        if (follow == _followingPlayback) return;
        _followingPlayback = follow;
        _playbackClock = new PlaybackClock();
        if (follow) CompositionTarget.Rendering += OnPlaybackFrame;
        else CompositionTarget.Rendering -= OnPlaybackFrame;
    }

    private void OnPlaybackFrame(object? sender, EventArgs e)
    {
        if (_seeks > 0) return; // the player is still at the previous place
        var position = _playbackClock.Advance(_vm.Player.Position, ((RenderingEventArgs)e).RenderingTime);
        UpdatePosition(position < _vm.Player.Duration ? position : _vm.Player.Duration);
    }

    private void UpdatePosition(TimeSpan position)
    {
        if (_draggingSlider) return;
        _updatingSlider = true;
        PositionSlider.Value = position.TotalSeconds;
        _updatingSlider = false;
        WaveformArea.SetProgress(PositionSlider.Value / PositionSlider.Maximum);
        SetPositionText(position);
    }

    internal void OnWaveformPointing(double progress)
    {
        if (_vm.PlayerState == PlayerState.Stopped) { WaveformArea.SetProgress(progress); return; }
        _draggingSlider = true;
        PositionSlider.Value = progress * PositionSlider.Maximum;
    }

    internal void OnWaveformChosen(double? progress)
    {
        _draggingSlider = false;
        if (progress is not { } chosen) UpdatePosition(_vm.Player.Position);
        else if (_vm.PlayerState != PlayerState.Stopped) Seek();
        else if (_vm.Current is { } song) _vm.Play(song, chosen); // the waveform of the selected song
    }

    private void SetPositionText(TimeSpan position)
    {
        var text = Format(position);
        if (PositionText.Text != text) PositionText.Text = text;
    }

    private void OnPositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSlider) return;
        WaveformArea.SetProgress(e.NewValue / PositionSlider.Maximum);
        if (_draggingSlider) SetPositionText(TimeSpan.FromSeconds(e.NewValue));
        else Seek();
    }

    private async void Seek()
    {
        _seeks++;
        await _vm.Player.SeekAsync(TimeSpan.FromSeconds(PositionSlider.Value));
        _playbackClock = new PlaybackClock();
        _seeks--;
    }

    private static string Format(TimeSpan time) => time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_vm is null) return;
        _vm.Settings.Volume = e.NewValue; // saved when the window closes
        _vm.Player.Volume = (float)e.NewValue;
    }

    private void OnLoopChanged(object sender, RoutedEventArgs e)
    {
        _vm.Settings.Loop = _vm.Player.Loop = LoopBox.IsChecked == true;
        _vm.SaveSettings();
    }

    private void OnAutoPlayChanged(object sender, RoutedEventArgs e)
    {
        _vm.Settings.AutoPlay = AutoPlayBox.IsChecked == true;
        _vm.SaveSettings();
    }

    // Window

    public void BringToFront()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }

    public void RequestQuit()
    {
        _quitting = true;
        Close();
    }

    /// <summary>Windows is ending the session.</summary>
    public void QuitWithoutQuestion() => _quitConfirmed = _quitting = true;

    private bool _quitConfirmed;

    private async void ConfirmQuit()
    {
        BringToFront();
        var quit = await _dialogs.ConfirmAsync("Quit during the generation?",
            "The current render is stopped. Its song and the waiting ones stay in the queue, and you can continue at the next launch.", "Quit", "Continue the generation");
        if (!quit) { _quitting = false; return; }
        _quitConfirmed = true;
        RequestQuit();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        var keepRunning = !_quitting && _vm.Settings.CloseBehavior == CloseBehavior.KeepInNotificationArea;
        if (!keepRunning && !_quitConfirmed && _vm.QueueState.IsRunning)
        {
            e.Cancel = true;
            // The question has to wait until this attempt to close is over.
            if (!_dialogs.IsOpen) Dispatcher.BeginInvoke(ConfirmQuit); else { _quitting = false; BringToFront(); }
            return;
        }
        Details.SaveNote();
        SavePlacement();
        _vm.SaveSettings();
        if (keepRunning)
        {
            e.Cancel = true;
            DiagnosticsVisible = false;
            _ = _vm.Player.StopAsync(); // nothing on the screen could stop the music anymore
            Hide();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        QuitRequested?.Invoke();
    }

    private void UseDarkTitleBar()
    {
        var enabled = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref enabled, sizeof(int));
    }

    private void SavePlacement()
    {
        var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(new WindowInteropHelper(this).Handle, ref placement)) return;
        var s = _vm.Settings;
        (s.WindowLeft, s.WindowTop) = (placement.Left, placement.Top);
        (s.WindowWidth, s.WindowHeight) = (placement.Right - placement.Left, placement.Bottom - placement.Top);
        s.WindowMaximized = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && (placement.Flags & 2) != 0);
    }

    /// <summary>Windows moves the rectangle to a visible place if the screens have changed.</summary>
    private void RestorePlacement()
    {
        var s = _vm.Settings;
        var handle = new WindowInteropHelper(this).Handle;
        if (s is not { WindowLeft: { } left, WindowTop: { } top, WindowWidth: > 200 and var width, WindowHeight: > 200 and var height })
        {
            var area = SystemParameters.WorkArea;
            Width = Math.Min(area.Width * 0.9, 2000);
            Height = Math.Min(area.Height * 0.9, 1200);
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + (area.Height - Height) / 2;
            return;
        }
        var placement = new WindowPlacement
        {
            Length = Marshal.SizeOf<WindowPlacement>(),
            ShowCommand = 0, // stays hidden until WPF shows the window
            Left = (int)left, Top = (int)top, Right = (int)(left + width), Bottom = (int)(top + height),
        };
        SetWindowPlacement(handle, ref placement);
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Length, Flags, ShowCommand, MinX, MinY, MaxX, MaxY, Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint window, ref WindowPlacement placement);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
