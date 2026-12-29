using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RenoiseXrnsManager.Views;

/// <summary>
/// List of songs with virtualization, multiple selection that survives a drag, and drag support.
/// Single letter shortcuts are handled by the window, so text search is off.
/// </summary>
public sealed class SongListBox : ListBox
{
    private Point _dragStart;
    private bool _dragPossible;
    private ListBoxItem? _pressed;
    private ListBoxItem? _pressedSelected;

    public SongListBox()
    {
        SetResourceReference(StyleProperty, typeof(ListBox)); // implicit styles do not apply to derived controls
        SelectionMode = SelectionMode.Extended;
        IsTextSearchEnabled = false;
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(1));
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
    }

    public event Action? OpenRequested;
    /// <summary>Gives the pressed card and the pressed point on it.</summary>
    public event Action<ListBoxItem, Point>? DragRequested;

    public static SongItem? SongOf(object? item) => item as SongItem ?? (item as ListRow)?.Song;

    /// <summary>Selects exactly these items. Faster than changing SelectedItems one by one.</summary>
    public void SelectOnly(IEnumerable<object> items) => SetSelectedItems(items);

    /// <summary>Scrolls to an item and gives it the keyboard focus.</summary>
    public bool FocusItem(object item)
    {
        ScrollIntoView(item);
        UpdateLayout();
        return ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container && container.Focus();
    }

    public object? FocusedItem =>
        Keyboard.FocusedElement is ListBoxItem container && ItemsControlFromItemContainer(container) == this
            ? ItemContainerGenerator.ItemFromContainer(container) : null;

    /// <summary>Number of songs above a point of the list, where dragged songs would be inserted.</summary>
    public int InsertionIndex(Point point)
    {
        var index = 0;
        for (var i = 0; i < Items.Count; i++) // songs outside the view have no card
            if (ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem card)
            {
                if (point.Y < card.TranslatePoint(new Point(), this).Y + card.ActualHeight / 2) return i;
                index = i + 1;
            }
        return index;
    }

    /// <summary>Height of the gap above the song with this index.</summary>
    public double GapAt(int index)
    {
        var y = ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem next ? next.TranslatePoint(new Point(), this).Y - 2
            : index > 0 && ItemContainerGenerator.ContainerFromIndex(index - 1) is ListBoxItem last ? last.TranslatePoint(new Point(0, last.ActualHeight), this).Y + 2
            : 1;
        return Math.Clamp(y, 1, Math.Max(1, ActualHeight - 1));
    }

    private long _lastScroll;

    /// <summary>Scrolls while dragged songs are held near the upper or lower edge.</summary>
    public void ScrollDuringDrag(Point point)
    {
        const double edge = 32, speed = 700; // per second
        var seconds = Math.Min((Environment.TickCount64 - _lastScroll) / 1000.0, 0.1);
        _lastScroll = Environment.TickCount64;
        var direction = point.Y < edge ? -1 : point.Y > ActualHeight - edge ? 1 : 0;
        if (direction != 0 && FindScrollViewer(this) is { } viewer) viewer.ScrollToVerticalOffset(viewer.VerticalOffset + direction * speed * seconds);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } viewer) return viewer;
        }
        return null;
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragPossible = false;
        _pressedSelected = null;
        var container = ContainerAt(e.OriginalSource);
        if (container is null || SongOf(container.DataContext) is null) { base.OnPreviewMouseLeftButtonDown(e); return; }
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            OpenRequested?.Invoke();
            return;
        }
        _dragPossible = true;
        _pressed = container;
        _dragStart = e.GetPosition(this);
        if (container.IsSelected && SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            // Pressing a selected song may start a drag of the whole selection. It becomes the only one on release.
            _pressedSelected = container;
            container.Focus();
            CaptureMouse();
            e.Handled = true;
        }
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (!_dragPossible || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragPossible = false;
        _pressedSelected = null;
        ReleaseMouseCapture();
        if (_pressed is { IsVisible: true } card) DragRequested?.Invoke(card, TranslatePoint(_dragStart, card));
        e.Handled = true;
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_pressedSelected is { } container)
        {
            ReleaseMouseCapture();
            SelectedItem = ItemContainerGenerator.ItemFromContainer(container);
            _pressedSelected = null;
        }
        _dragPossible = false;
        base.OnPreviewMouseLeftButtonUp(e);
    }

    protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
    {
        // The context menu works on the selection, so select the song under the pointer first.
        if (ContainerAt(e.OriginalSource) is { IsSelected: false } container && SongOf(container.DataContext) is not null)
        {
            SelectedItem = ItemContainerGenerator.ItemFromContainer(container);
            container.Focus();
        }
        base.OnPreviewMouseRightButtonDown(e);
    }

    private static ListBoxItem? ContainerAt(object source)
    {
        for (var element = source as DependencyObject; element is not null;
             element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is ListBoxItem container) return container;
        return null;
    }
}

/// <summary>Places the status columns side by side: collapsed ones as narrow strips, the others with equal widths.</summary>
public sealed class ColumnsPanel : Panel
{
    public const double CollapsedWidth = 40, MinColumnWidth = 156, MaxColumnWidth = 400, Gap = 8;

    private static bool IsCollapsed(UIElement child) => ((child as FrameworkElement)?.DataContext as StatusColumn)?.IsCollapsed == true;

    private double ExpandedWidth(double available)
    {
        var collapsed = InternalChildren.Cast<UIElement>().Count(IsCollapsed);
        var expanded = InternalChildren.Count - collapsed;
        return expanded == 0 ? 0 : Math.Clamp((available - collapsed * CollapsedWidth - Gap * (InternalChildren.Count - 1)) / expanded, 0, MaxColumnWidth);
    }

    protected override Size MeasureOverride(Size available)
    {
        var width = ExpandedWidth(available.Width);
        foreach (UIElement child in InternalChildren) child.Measure(new Size(IsCollapsed(child) ? CollapsedWidth : width, available.Height));
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var width = ExpandedWidth(final.Width);
        double x = 0;
        foreach (UIElement child in InternalChildren)
        {
            var w = IsCollapsed(child) ? CollapsedWidth : width;
            child.Arrange(new Rect(x, 0, w, final.Height));
            x += w + Gap;
        }
        return final;
    }
}

/// <summary>Column widths shared by the header and all rows of the list view. Less important columns disappear in narrow windows.</summary>
public sealed class ListColumns : Observable
{
    public static ListColumns Current { get; } = new();
    private bool _narrow;
    public GridLength Folder => _narrow ? new GridLength(0) : new GridLength(1.2, GridUnitType.Star);
    public GridLength Size => new(_narrow ? 0 : 84);
    public void Adapt(double width)
    {
        var narrow = width < 980;
        if (narrow == _narrow) return;
        _narrow = narrow;
        Raise("");
    }
}
