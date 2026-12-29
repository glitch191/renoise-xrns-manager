using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace RenoiseXrnsManager.Views;

/// <summary>
/// Shows dialogs on a layer inside the window: they follow the zoom without a second scaling, and several can be stacked.
/// </summary>
public sealed class DialogHost(Grid layer)
{
    private sealed record Entry(FrameworkElement Frame, TaskCompletionSource Closed, IInputElement? PreviousFocus, bool CanCancel);

    private readonly List<Entry> _stack = [];

    public bool IsOpen => _stack.Count > 0;

    /// <summary>Completes when the dialog is closed.</summary>
    public Task ShowAsync(string title, FrameworkElement content, double width = 560, bool canCancel = true, IInputElement? focus = null)
    {
        var frame = new Border
        {
            Background = (System.Windows.Media.Brush)layer.FindResource("PanelBrush"),
            BorderBrush = (System.Windows.Media.Brush)layer.FindResource("ControlBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            MaxWidth = width,
            Margin = new Thickness(16),
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(16, 10, 6, 12),
        };
        var panel = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 10, 8) };
        if (canCancel)
        {
            var close = new Button { Content = "Close", Style = (Style)layer.FindResource("FlatButton") };
            close.Click += (_, _) => CloseTop();
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
        }
        header.Children.Add(new TextBlock { Text = title, Style = (Style)layer.FindResource("Heading"), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        content.Margin = new Thickness(0, 0, 10, 0);
        panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = content });
        frame.Child = panel;
        AutomationProperties.SetName(frame, title);
        KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(frame, KeyboardNavigationMode.Cycle);

        foreach (var entry in _stack) entry.Frame.IsEnabled = false;
        var closed = new TaskCompletionSource();
        _stack.Add(new Entry(frame, closed, Keyboard.FocusedElement, canCancel));
        layer.Children.Add(frame);
        layer.Visibility = Visibility.Visible;
        frame.Loaded += (_, _) =>
        {
            if (focus is null || !focus.Focus()) content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
        return closed.Task;
    }

    /// <summary>Closes the top dialog unless it requires an answer.</summary>
    public void CancelTop() { if (_stack.Count > 0 && _stack[^1].CanCancel) CloseTop(); }

    public void CloseTop()
    {
        if (_stack.Count == 0) return;
        var entry = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        layer.Children.Remove(entry.Frame);
        if (_stack.Count > 0) _stack[^1].Frame.IsEnabled = true;
        else layer.Visibility = Visibility.Collapsed;
        entry.PreviousFocus?.Focus();
        entry.Closed.SetResult();
    }

    public async Task<bool> ConfirmAsync(string title, string text, string confirmLabel, string cancelLabel = "Cancel")
    {
        var result = false;
        var confirm = new Button { Content = confirmLabel, Margin = new Thickness(0, 0, 8, 0), Style = (Style)layer.FindResource("PrimaryButton") };
        confirm.Click += (_, _) => { result = true; CloseTop(); };
        var cancel = new Button { Content = cancelLabel };
        cancel.Click += (_, _) => CloseTop();
        var content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = text, Style = (Style)layer.FindResource("Paragraph") },
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0), Children = { confirm, cancel } },
            },
        };
        await ShowAsync(title, content, 520, focus: cancel);
        return result;
    }
}

/// <summary>List of all keyboard shortcuts.</summary>
public static class HelpContent
{
    private static readonly (string Keys, string Action)[] Shortcuts =
    [
        ("Arrow keys", "Select another song. Left and Right change the column on the board"),
        ("Shift or Ctrl + arrows, click", "Select several songs"),
        ("Ctrl + A", "Select all songs of the current column or list"),
        ("Space", "Play or pause the selected song"),
        ("T", "Add or remove tags"),
        ("Enter, double-click", "Open the song in Renoise"),
        ("Ctrl + Z", "Undo the last change of a status, an order, a pin or tags"),
        ("Ctrl + F", "Search"),
        ("Ctrl + Backspace", "Clear all filters"),
        ("Ctrl + 1, Ctrl + 2", "Board, list"),
        ("Ctrl + plus, Ctrl + minus, Ctrl + wheel", "Zoom, 100% to 200%"),
        ("Ctrl + 0", "Zoom back to 125%"),
        ("F1", "This help"),
        ("Ctrl + Shift + D", "Screen and frame time diagnostics"),
        ("Esc", "Close a dialog, or leave a text field"),
    ];

    private static IEnumerable<(string Keys, string Action)> StatusKeys(IReadOnlyList<Data.SongStatus> statuses)
    {
        var others = statuses.Where(s => s.Id != Data.SongStatus.ToSort).Select(s => s.Name).ToList();
        if (others.Count > 0) yield return (others.Count == 1 ? "1" : $"1 to {others.Count}", "Status: " + string.Join(", ", others));
        yield return ("0", "Status: " + (statuses.FirstOrDefault(s => s.Id == Data.SongStatus.ToSort)?.Name ?? "n/a"));
    }

    public static FrameworkElement Create(FrameworkElement resources, IReadOnlyList<Data.SongStatus> statuses)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(220) }, new ColumnDefinition() } };
        foreach (var (keys, action) in Shortcuts.Take(4).Concat(StatusKeys(statuses)).Concat(Shortcuts.Skip(4)))
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var left = new TextBlock { Text = keys, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 12, 4) };
            var right = new TextBlock { Text = action, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            Grid.SetRow(left, row);
            Grid.SetRow(right, row);
            Grid.SetColumn(right, 1);
            grid.Children.Add(left);
            grid.Children.Add(right);
        }
        return new StackPanel
        {
            Children =
            {
                grid,
                new TextBlock
                {
                    Text = "On the board, a status key moves the selection on to the next song of the column, so a column can be sorted without the mouse. Shortcuts of one key are off while you type in a text field.",
                    Style = (Style)resources.FindResource("Paragraph"), Margin = new Thickness(0, 12, 0, 0),
                },
            },
        };
    }
}
