using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RenoiseXrnsManager.Audio;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

namespace RenoiseXrnsManager.Views;

/// <summary>Details of the selected song, or the common actions when several songs are selected.</summary>
public partial class DetailsView : UserControl
{
    private readonly DispatcherTimer _noteTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private MainViewModel? _vm;
    private SongItem? _noteSong;
    private bool _noteDirty, _updating;
    private int _noteSaves;
    private DiskFile? _formatFile;

    public DetailsView()
    {
        InitializeComponent();
        _noteTimer.Tick += (_, _) => SaveNote();
    }

    private MainWindow Main => (MainWindow)Window.GetWindow(this)!;

    public void Attach(MainViewModel vm)
    {
        _vm = vm;
        vm.SelectionUpdated += Refresh;
        Refresh();
    }

    public void Refresh()
    {
        if (_vm is null) return;
        var songs = _vm.Selected;
        var song = _vm.Current;
        EmptyText.Visibility = Show(songs.Count == 0);
        Body.Visibility = Show(songs.Count > 0);
        UpdateNote(song);
        if (songs.Count == 0) return;

        _updating = true;
        TitleText.Text = song?.Name ?? $"{songs.Count} songs selected";
        Facts.Visibility = NoteArea.Visibility = OpenButton.Visibility = Show(song is not null);
        WarningBox.Visibility = Show(song?.HasWarning == true || song?.Song.IsMissing == true);
        MatchBox.Visibility = Show(song?.NeedsMatch == true);
        RemoveButton.Visibility = Show(songs.All(s => s.Song.IsMissing));
        if (song is not null)
        {
            OpenButton.IsEnabled = !song.Song.IsMissing;
            WarningText.Text = song.Song.IsMissing ? "The file no longer exists at this place. Its status, tags and note are kept in case it returns." : song.Warning;
            FolderText.Text = song.FolderText;
            ModifiedText.Text = song.ModifiedLong;
            SizeText.Text = song.Size;
            BpmText.Text = song.Bpm;
            WavText.Text = song.WavLabel;
            ShowFormat(song.Entry.Wav);
            if (song.NeedsMatch) ShowMatches(song);
        }
        ShowGeneration(songs);
        if (!ReferenceEquals(StatusBox.ItemsSource, _vm.Statuses)) StatusBox.ItemsSource = _vm.Statuses;
        StatusBox.SelectedItem = songs.All(s => s.Status == songs[0].Status) ? _vm.Statuses.FirstOrDefault(s => s.Id == songs[0].Status) : null;
        ShowTags(songs);
        _updating = false;
    }

    /// <summary>Reads the format again only when another file, or another version of it, is shown.</summary>
    private async void ShowFormat(DiskFile? wav)
    {
        DepthLabel.Visibility = DepthText.Visibility = RateLabel.Visibility = RateText.Visibility = Show(wav is not null);
        if (wav == _formatFile) return;
        _formatFile = wav;
        DepthText.Text = RateText.Text = "";
        if (wav is null) return;
        WavFormat? format = null;
        try { format = await Task.Run(() => WavFormat.Read(wav.Path)); }
        catch { } // damaged, or being written: read again after its next change
        if (_formatFile != wav) return;
        DepthText.Text = format is { BitDepth: > 0 } ? $"{format.BitDepth} bit{(format.IsFloat ? " float" : "")}" : "n/a";
        RateText.Text = format is null ? "n/a" : $"{format.SampleRate} Hz";
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void ShowGeneration(IReadOnlyList<SongItem> songs)
    {
        var free = songs.Where(s => !s.Song.IsMissing && !_vm!.IsInQueue(s)).ToList();
        void Set(Button button, WavState state, string single, string several)
        {
            var count = free.Count(s => s.WavState == state);
            button.Visibility = Show(count > 0);
            button.Content = songs.Count == 1 ? single : string.Format(System.Globalization.CultureInfo.InvariantCulture, several, count);
        }
        Set(GenerateButton, WavState.None, "Generate WAV", "Generate missing WAVs ({0})");
        Set(ReplaceButton, WavState.Outdated, "Replace outdated WAV", "Replace outdated WAVs ({0})");
        GenerateArea.Visibility = Show(GenerateButton.Visibility == Visibility.Visible || ReplaceButton.Visibility == Visibility.Visible);
    }

    private async void OnGenerate(object sender, RoutedEventArgs e) => await Main.GenerateAsync(_vm!.Selected, WavState.None);
    private async void OnReplace(object sender, RoutedEventArgs e) => await Main.GenerateAsync(_vm!.Selected, WavState.Outdated);

    private void ShowTags(IReadOnlyList<SongItem> songs)
    {
        TagList.Children.Clear();
        foreach (var tag in _vm!.Tags)
        {
            var count = songs.Count(s => s.Song.TagIds.Contains(tag.Id));
            if (count == 0) continue;
            var label = count == songs.Count ? tag.Name : $"{tag.Name} ({count} of {songs.Count})";
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new System.Windows.Shapes.Rectangle { Width = 8, Height = 8, Fill = tag.Brush, Margin = new Thickness(0, 1, 6, 0) });
            content.Children.Add(new TextBlock { Text = label, FontSize = 14, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(new TextBlock { Text = "Remove", Style = (Style)FindResource("Muted"), Margin = new Thickness(8, 1, 0, 0) });
            var button = new Button { Content = content, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 4), ToolTip = $"Remove the tag {tag.Name}" };
            button.Click += async (_, _) => await _vm.RemoveTagAsync(songs, tag.Id);
            TagList.Children.Add(button);
        }
        if (TagList.Children.Count == 0) TagList.Children.Add(new TextBlock { Text = "No tag", Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 4) });
    }

    private void ShowMatches(SongItem song)
    {
        MatchList.Children.Clear();
        foreach (var candidate in _vm!.Candidates.Where(c => c.SongId == song.Id).Select(c => _vm.Find(c.MissingSongId)).OfType<SongItem>())
        {
            var tags = candidate.HasTags ? ", " + string.Join(", ", candidate.Tags.Select(t => t.Name)) : "";
            var button = new Button
            {
                Content = new TextBlock { Text = $"{candidate.Name}, {candidate.FolderText}\n{candidate.StatusLabel}{tags}", TextWrapping = TextWrapping.Wrap },
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 4),
            };
            button.Click += async (_, _) => await ResolveAsync(song, candidate);
            MatchList.Children.Add(button);
        }
    }

    private async Task ResolveAsync(SongItem song, SongItem? missing)
    {
        SaveNote();
        await _vm!.Library.UpdateAsync(db => db.ResolveMatch(song.Id, missing?.Id));
        if (missing is not null) Main.SelectSongs([missing.Id]);
    }

    private async void OnNewSong(object sender, RoutedEventArgs e) { if (_vm?.Current is { } song) await ResolveAsync(song, null); }

    private async void OnStatusChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _vm is null || StatusBox.SelectedItem is not SongStatus status) return;
        var ids = _vm.Selected.Select(s => s.Id).ToList();
        await _vm.SetStatusAsync(_vm.Selected, status.Id);
        Main.SelectSongs(ids);
    }

    private void OnEditTags(object sender, RoutedEventArgs e) => Main.EditTags();
    private void OnOpen(object sender, RoutedEventArgs e) => Main.OpenSelected();

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var songs = _vm.Selected.Where(s => s.Song.IsMissing).ToList();
        var name = songs.Count == 1 ? $"\"{songs[0].Name}\"" : $"{songs.Count} missing songs";
        if (await Main.ConfirmAsync("Remove from library", $"Delete the status, tags and note of {name}? This cannot be undone. No file is deleted.", "Remove"))
            await _vm.Library.UpdateAsync(db => db.DeleteMissingSongs(songs.Select(s => s.Id)));
    }

    // Note

    private void UpdateNote(SongItem? song)
    {
        if (song != _noteSong) SaveNote();
        else if (_noteDirty || _noteSaves > 0) return; // keep what is being typed or stored
        _noteSong = song;
        var text = song?.Song.Note ?? "";
        if (NoteBox.Text == text) return;
        _updating = true;
        NoteBox.Text = text;
        _updating = false;
    }

    private void OnNoteChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        _noteDirty = true;
        _noteTimer.Stop();
        _noteTimer.Start();
    }

    private void OnNoteLostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveNote();

    /// <summary>
    /// Stores a pending change now. Called on a timer, when the song changes and when the window closes. The library
    /// finishes its changes before the application ends.
    /// </summary>
    public async void SaveNote()
    {
        _noteTimer.Stop();
        if (!_noteDirty || _noteSong is null || _vm is null) return;
        _noteDirty = false;
        var (song, text) = (_noteSong, NoteBox.Text);
        _noteSaves++;
        try { await _vm.Library.UpdateAsync(db => db.SetNote(song.Id, text)); }
        catch when (song == _noteSong)
        {
            _noteDirty = true; // the text stays and is stored with the next change
            throw;
        }
        finally { _noteSaves--; }
        UpdateNote(_vm.Current); // the song may have been left and chosen again in the meantime
    }
}
