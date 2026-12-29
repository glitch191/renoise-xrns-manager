using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Views;

/// <summary>Changes the names, the colors, the order and the number of the statuses.</summary>
public partial class StatusManagerView : UserControl
{
    // ToString is read by screen readers.
    public sealed record Row(SongStatus Status, int Count)
    {
        public override string ToString() => $"{Name}, {Uses}";
        public string Name => Status.Name;
        public Brush Brush => StatusColumn.BrushFor(Status.Color);
        public string Uses => Songs(Count);
    }

    private static readonly (string Name, int Color)[] Colors =
    [
        ("Red", SongStatus.Defaults[0].Color), ("Orange", SongStatus.Defaults[1].Color), ("Amber", SongStatus.Defaults[2].Color),
        ("Yellow", SongStatus.Defaults[3].Color), ("Lime", SongStatus.Defaults[4].Color), ("Green", SongStatus.Defaults[5].Color),
        ("Teal", 0x4FADA0), ("Cyan", 0x58A9C4), ("Blue", 0x6C93D4), ("Indigo", 0x8B84D6), ("Violet", 0xAB7BCB), ("Pink", 0xC9739F),
        ("Brown", 0xA98566), ("Dark gray", 0x73797F), ("Gray", 0xA5A8AC), ("Light gray", 0xD9DADC),
    ];

    private readonly MainViewModel _vm;
    private readonly DialogHost _dialogs;
    private SongStatus? _shown;
    private bool _refreshing;

    public StatusManagerView(MainViewModel vm, DialogHost dialogs)
    {
        InitializeComponent();
        _vm = vm;
        _dialogs = dialogs;
        foreach (var (name, color) in Colors)
        {
            var swatch = new Button
            {
                Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4), ToolTip = name,
                Content = new Border { Width = 18, Height = 16, Background = StatusColumn.BrushFor(color) },
            };
            AutomationProperties.SetName(swatch, name);
            swatch.Click += (_, _) => SetColor(color);
            Palette.Children.Add(swatch);
        }
        vm.AfterRefresh += Refresh;
        Unloaded += (_, _) => vm.AfterRefresh -= Refresh;
        Refresh();
    }

    private SongStatus? Current => (StatusList.SelectedItem as Row)?.Status;

    private static string Songs(int count) => count == 1 ? "1 song" : $"{count} songs";

    private int CountOf(int status) => _vm.AllSongs.Count(s => s.Status == status);

    private void Refresh()
    {
        var rows = _vm.Statuses.Select(s => new Row(s, CountOf(s.Id))).ToList();
        AddButton.IsEnabled = NewNameBox.IsEnabled = rows.Count < Database.MaxStatuses;
        AddButton.ToolTip = $"At most {Database.MaxStatuses} statuses, one for each digit key";
        if (StatusList.ItemsSource is List<Row> before && before.SequenceEqual(rows)) return;
        var selected = Current?.Id;
        _refreshing = true;
        StatusList.ItemsSource = rows;
        StatusList.SelectedItem = rows.FirstOrDefault(r => r.Status.Id == selected);
        _refreshing = false;
        ShowEditor();
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e) { if (!_refreshing) ShowEditor(); }

    private void ShowEditor()
    {
        var status = Current;
        Editor.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        Hint.Visibility = status is null ? Visibility.Visible : Visibility.Collapsed;
        if (status is null) { _shown = null; return; }
        // Keep what is being typed when something else changed in the library.
        if (status.Id != _shown?.Id || status.Name != _shown.Name) NameBox.Text = status.Name;
        if (status.Id != _shown?.Id || status.Color != _shown.Color) ColorBox.Text = "#" + status.Color.ToString("X6", CultureInfo.InvariantCulture);
        LeftButton.IsEnabled = StatusList.SelectedIndex > 0;
        RightButton.IsEnabled = StatusList.SelectedIndex < _vm.Statuses.Count - 1;
        var isFirst = status.Id == SongStatus.ToSort;
        KeepText.Visibility = isFirst ? Visibility.Visible : Visibility.Collapsed;
        DeleteArea.Visibility = isFirst ? Visibility.Collapsed : Visibility.Visible;
        var target = status.Id == _shown?.Id ? (TargetBox.SelectedItem as SongStatus)?.Id : null;
        TargetBox.ItemsSource = _vm.Statuses.Where(s => s.Id != status.Id).ToList();
        TargetBox.SelectedItem = _vm.Statuses.FirstOrDefault(s => s.Id == (target ?? SongStatus.ToSort));
        _shown = status;
    }

    private void OnNewNameKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnAdd(sender, e); }
    private void OnNameKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnRename(sender, e); }
    private void OnColorKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnApplyColor(sender, e); }

    private bool IsNameValid(string name)
    {
        if (Database.CleanTagName(name).Length > 0) return true;
        _vm.Message = "Enter a status name.";
        return false;
    }

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        var name = NewNameBox.Text;
        if (!IsNameValid(name)) return;
        var used = _vm.Statuses.Select(s => s.Color).ToHashSet();
        var color = Colors.Select(c => c.Color).First(c => !used.Contains(c));
        if (await _vm.Library.UpdateAsync(db => db.AddStatus(name, color)) is not { } id) { _vm.Message = $"The status \"{Database.CleanTagName(name)}\" already exists."; return; }
        NewNameBox.Clear();
        // The new row arrives with the next refresh, which is already waiting.
        _ = Dispatcher.BeginInvoke(() => StatusList.SelectedItem = StatusList.Items.Cast<Row>().FirstOrDefault(r => r.Status.Id == id));
    }

    private async void OnRename(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text;
        if (Current is not { } status || !IsNameValid(name)) return;
        if (!await _vm.Library.UpdateAsync(db => db.RenameStatus(status.Id, name))) _vm.Message = $"The status \"{Database.CleanTagName(name)}\" already exists.";
    }

    private void OnApplyColor(object sender, RoutedEventArgs e)
    {
        var text = ColorBox.Text.Trim().TrimStart('#');
        if (text.Length == 6 && int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var color)) SetColor(color);
        else _vm.Message = "Enter a color as # and six digits or letters from A to F, for example #62B06E.";
    }

    private async void SetColor(int color) { if (Current is { } status) await _vm.Library.UpdateAsync(db => db.SetStatusColor(status.Id, color)); }

    private void OnMoveLeft(object sender, RoutedEventArgs e) => Move(-1);
    private void OnMoveRight(object sender, RoutedEventArgs e) => Move(1);
    private async void Move(int direction) { if (Current is { } status) await _vm.Library.UpdateAsync(db => db.MoveStatus(status.Id, direction)); }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Current is not { } status || TargetBox.SelectedItem is not SongStatus target) return;
        var count = CountOf(status.Id);
        var songs = count == 0 ? "" : $" {(count == 1 ? "Its song goes" : $"Its {Songs(count)} go")} to \"{target.Name}\".";
        if (await _dialogs.ConfirmAsync("Delete status", $"Delete the status \"{status.Name}\"?{songs} This cannot be undone.", "Delete status"))
            await _vm.Library.UpdateAsync(db => db.DeleteStatus(status.Id, target.Id));
    }
}
