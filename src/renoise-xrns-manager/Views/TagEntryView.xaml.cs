using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RenoiseXrnsManager.Data;

namespace RenoiseXrnsManager.Views;

/// <summary>Adds tags to the selected songs or removes them, with suggestions from the existing tags.</summary>
public partial class TagEntryView : UserControl
{
    public sealed record Choice(TagItem? Tag, string Label, string State, Brush Brush);

    private readonly MainViewModel _vm;
    private readonly IReadOnlyList<long> _songIds;
    private readonly Action _close;

    public TagEntryView(MainViewModel vm, Action close)
    {
        InitializeComponent();
        _vm = vm;
        _close = close;
        _songIds = vm.Selected.Select(s => s.Id).ToList();
        vm.AfterRefresh += OnLibraryChanged;
        Unloaded += (_, _) => vm.AfterRefresh -= OnLibraryChanged;
        Refresh();
    }

    /// <summary>The highlighted line stays the same, because Enter applies it.</summary>
    private void OnLibraryChanged()
    {
        var before = Choices.SelectedItem as Choice;
        Refresh();
        if (before is null || Choices.Items.Cast<Choice>().FirstOrDefault(c => c.Tag?.Id == before.Tag?.Id) is not { } same) return;
        Choices.SelectedItem = same;
        Choices.ScrollIntoView(same);
    }

    public TextBox InputBox => Input;

    // The songs can disappear while the dialog is open.
    private List<SongItem> Songs => _songIds.Select(_vm.Find).OfType<SongItem>().ToList();

    private void OnTextChanged(object sender, TextChangedEventArgs e) { if (_vm is not null) Refresh(); }

    private void Refresh()
    {
        var songs = Songs;
        var text = Database.CleanTagName(Input.Text);
        var choices = _vm.Tags
            .Where(t => text.Length == 0 || t.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(t => t.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase))
            .Select(t =>
            {
                var count = songs.Count(s => s.Song.TagIds.Contains(t.Id));
                var state = count == 0 ? "" : count == songs.Count ? "Added" : $"On {count} of {songs.Count}";
                return new Choice(t, t.Name, state, t.Brush);
            }).ToList();
        var exact = choices.FindIndex(c => string.Equals(c.Label, text, StringComparison.CurrentCultureIgnoreCase));
        if (text.Length > 0 && exact < 0) choices.Add(new Choice(null, $"Create \"{text}\"", "New tag", Brushes.Transparent));
        Choices.ItemsSource = choices;
        // Nothing is highlighted in an empty field, so Enter closes the dialog instead of changing a tag.
        Choices.SelectedIndex = text.Length == 0 ? -1 : Math.Max(exact, 0);
    }

    private async void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up:
                e.Handled = true;
                if (Choices.Items.Count == 0) return;
                Choices.SelectedIndex = Math.Clamp(Choices.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Choices.Items.Count - 1);
                Choices.ScrollIntoView(Choices.SelectedItem);
                break;
            case Key.Enter:
                e.Handled = true;
                if (Choices.SelectedItem is Choice choice) await ApplyAsync(choice);
                else _close();
                break;
        }
    }

    private async void OnClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as System.Windows.FrameworkElement)?.DataContext is Choice choice) await ApplyAsync(choice);
    }

    private async Task ApplyAsync(Choice choice)
    {
        var songs = Songs;
        var name = Input.Text;
        Input.Clear();
        Input.Focus();
        if (choice.Tag is null) await _vm.AddTagAsync(songs, name);
        else if (songs.All(s => s.Song.TagIds.Contains(choice.Tag.Id))) await _vm.RemoveTagAsync(songs, choice.Tag.Id);
        else await _vm.AddTagAsync(songs, choice.Tag.Id);
    }
}
