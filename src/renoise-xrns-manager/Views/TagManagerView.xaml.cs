using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Views;

public partial class TagManagerView : UserControl
{
    // ToString is read by screen readers.
    public sealed record Row(TagItem Tag, int Count)
    {
        public override string ToString() => $"{Name}, {Uses}";
        public string Name => Tag.Name;
        public Brush Brush => Tag.Brush;
        public string Uses => Count == 1 ? "1 song" : $"{Count} songs";
    }

    private static readonly string[] ColorNames = ["Blue gray", "Olive", "Tan", "Rose", "Violet", "Teal", "Sand", "Mauve", "Slate blue", "Gray"];
    private readonly MainViewModel _vm;
    private readonly DialogHost _dialogs;
    private TagItem? _shown;

    public TagManagerView(MainViewModel vm, DialogHost dialogs)
    {
        InitializeComponent();
        _vm = vm;
        _dialogs = dialogs;
        for (var i = 0; i < Database.PaletteSize; i++)
        {
            var color = i;
            var swatch = new Button
            {
                Width = 40, Height = 32, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4), ToolTip = ColorNames[i],
                Content = new Border { Width = 20, Height = 16, Background = TagItem.BrushFor(i) },
            };
            AutomationProperties.SetName(swatch, ColorNames[i]);
            swatch.Click += async (_, _) => { if (Current is { } tag) await _vm.Library.UpdateAsync(db => db.SetTagColor(tag.Id, color)); };
            Palette.Children.Add(swatch);
        }
        vm.AfterRefresh += Refresh;
        Unloaded += (_, _) => vm.AfterRefresh -= Refresh;
        Refresh();
    }

    private TagItem? Current => (TagsList.SelectedItem as Row)?.Tag;

    private bool _refreshing;

    private void Refresh()
    {
        var rows = _vm.Tags.Select(t => new Row(t, _vm.AllSongs.Count(s => s.Song.TagIds.Contains(t.Id)))).ToList();
        if (TagsList.ItemsSource is List<Row> before && before.SequenceEqual(rows)) return;
        var selected = Current?.Id;
        _refreshing = true;
        TagsList.ItemsSource = rows;
        TagsList.SelectedItem = rows.FirstOrDefault(r => r.Tag.Id == selected);
        _refreshing = false;
        ShowEditor();
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e) { if (!_refreshing) ShowEditor(); }

    private void ShowEditor()
    {
        var tag = Current;
        Editor.Visibility = tag is null ? Visibility.Collapsed : Visibility.Visible;
        Hint.Visibility = tag is null ? Visibility.Visible : Visibility.Collapsed;
        Hint.Text = _vm.Tags.Count == 0 ? "There is no tag yet. Select songs in the main view and press T to add one." : "Select a tag to change it.";
        if (tag is null) { _shown = null; return; }
        // Keep what is being typed or chosen when something else changed in the library.
        if (tag.Id != _shown?.Id || tag.Name != _shown.Name) NameBox.Text = tag.Name;
        var target = tag.Id == _shown?.Id ? (MergeBox.SelectedItem as TagItem)?.Id : null;
        var targets = _vm.Tags.Where(t => t.Id != tag.Id).ToList();
        MergeBox.ItemsSource = targets;
        MergeBox.SelectedItem = targets.FirstOrDefault(t => t.Id == target);
        _shown = tag;
        MergeBox.IsEnabled = MergeButton.IsEnabled = _vm.Tags.Count > 1;
    }

    private void OnNameKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnRename(sender, e); }

    private async void OnRename(object sender, RoutedEventArgs e)
    {
        if (Current is not { } tag) return;
        var name = NameBox.Text;
        if (Database.CleanTagName(name).Length == 0) { _vm.Message = "Enter a tag name."; return; }
        var conflict = await _vm.Library.UpdateAsync(db => db.RenameTag(tag.Id, name));
        if (conflict is { } other && _vm.Tags.FirstOrDefault(t => t.Id == other) is { } target)
            await MergeAsync(tag, target, $"The tag \"{target.Name}\" already exists. ");
    }

    private async void OnMerge(object sender, RoutedEventArgs e)
    {
        if (Current is { } tag && MergeBox.SelectedItem is TagItem target) await MergeAsync(tag, target, "");
        else _vm.Message = "Choose the tag to merge into.";
    }

    private async Task MergeAsync(TagItem tag, TagItem target, string reason)
    {
        if (await _dialogs.ConfirmAsync("Merge tag", $"{reason}Every song tagged \"{tag.Name}\" gets the tag \"{target.Name}\" instead, and \"{tag.Name}\" is deleted. This cannot be undone.", "Merge tag"))
            await _vm.Library.UpdateAsync(db => db.MergeTags(tag.Id, target.Id));
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Current is not { } tag) return;
        var count = _vm.AllSongs.Count(s => s.Song.TagIds.Contains(tag.Id));
        if (await _dialogs.ConfirmAsync("Delete tag", $"Delete the tag \"{tag.Name}\" and remove it from {(count == 1 ? "1 song" : $"{count} songs")}? This cannot be undone.", "Delete tag"))
            await _vm.Library.UpdateAsync(db => db.DeleteTag(tag.Id));
    }
}
