using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PrismKeys;

/// <summary>
/// Lets the mouse drag an item of a list to another place under the same heading. A press that does not move is a click.
/// The list never sees the press: by itself it would pick every item the mouse passes over.
/// </summary>
sealed class ListDrag
{
    const double EdgeZone = 28, EdgeStep = 7;

    readonly ListBox list;
    readonly Canvas layer; // lies over the list, shows the dragged name and the line where it would go
    readonly Action<object> clicked;
    readonly Action<object, object, bool> moved;
    readonly Border line = new() { Height = 2, CornerRadius = new(1), IsHitTestVisible = false };
    readonly Border ghost = new() { CornerRadius = new(6), Padding = new(12, 8, 12, 8), Opacity = .85, IsHitTestVisible = false };
    readonly TextBlock ghostText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly DispatcherTimer edge = new() { Interval = TimeSpan.FromMilliseconds(20) };

    object? item;
    Point from, at;
    double grip; // from the top of the item to the mouse
    int place;

    /// <param name="moved">The item, a neighbour, and whether the item goes after that neighbour or before it.</param>
    public ListDrag(ListBox list, Canvas layer, Action<object> clicked, Action<object, object, bool> moved)
    {
        (this.list, this.layer, this.clicked, this.moved) = (list, layer, clicked, moved);
        line.Background = (Brush)list.FindResource("Accent");
        ghost.Background = (Brush)list.FindResource("RaisedOver");
        ghost.Child = ghostText;

        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!Press(e.OriginalSource as DependencyObject, e.GetPosition(list))) return;
            if (Mouse.Capture(layer)) e.Handled = true; else Cancel();
        };
        layer.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) Move(e.GetPosition(list)); else Cancel(); };
        layer.MouseLeftButtonUp += (_, _) => Release();
        layer.LostMouseCapture += (_, _) => Cancel();
        layer.MouseWheel += (_, e) => Scroll(-e.Delta / 3.0);
        edge.Tick += (_, _) =>
        {
            if (at.Y < EdgeZone) Scroll(-EdgeStep);
            else if (at.Y > list.ActualHeight - EdgeZone) Scroll(EdgeStep);
        };
    }

    public bool Dragging { get; private set; }

    /// <summary>When off, a press is only ever a click: for the cards, which sit side by side.</summary>
    public bool CanReorder { get; set; } = true;

    internal bool Press(DependencyObject? source, Point point)
    {
        for (var d = source; d != null && d != list; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ButtonBase) return false; // the star
            if (d is not ListBoxItem row) continue;
            (item, from, at, grip) = (row.Content, point, point, point.Y - Top(row));
            return item != null;
        }
        return false;
    }

    internal void Move(Point point)
    {
        if (item == null) return;
        at = point;
        if (!Dragging)
        {
            if (!CanReorder || Math.Abs(point.Y - from.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(point.X - from.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            Dragging = true;
            if (Row(item) is { } row)
            {
                row.Opacity = .35;
                ghost.Width = line.Width = row.ActualWidth;
            }
            ghostText.Text = item.ToString();
            layer.Children.Add(ghost);
            layer.Children.Add(line);
            layer.Cursor = Cursors.SizeNS;
            edge.Start();
        }
        Show();
    }

    internal void Release()
    {
        if (item == null) return;
        var (released, dragged, to) = (item, Dragging, place);
        var siblings = Siblings();
        Cancel();
        if (!dragged) { clicked(released); return; }
        int was = siblings.IndexOf(released);
        if (was < 0 || to == was || to == was + 1) return;
        if (to < siblings.Count) moved(released, siblings[to], false); else moved(released, siblings[^1], true);
    }

    public void Cancel()
    {
        if (item == null) return;
        if (Row(item) is { } row) row.Opacity = 1;
        item = null;
        Dragging = false;
        edge.Stop();
        layer.Children.Clear();
        layer.Cursor = null;
        if (layer.IsMouseCaptured) layer.ReleaseMouseCapture();
    }

    void Scroll(double by)
    {
        if (!Dragging || Viewer(list) is not { } viewer) return;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + by);
        viewer.UpdateLayout();
        Show();
    }

    /// <summary>Finds the gap nearest to the mouse among the items under the same heading, and draws there.</summary>
    void Show()
    {
        var rows = Siblings().Select(Row).OfType<ListBoxItem>().ToList();
        if (rows.Count == 0) return;
        place = rows.Count(r => Top(r) + r.ActualHeight / 2 < at.Y);
        double gap = place < rows.Count ? Top(rows[place]) : Top(rows[^1]) + rows[^1].ActualHeight;
        Canvas.SetTop(line, Math.Clamp(gap - 1, 0, Math.Max(0, list.ActualHeight - 2)));
        Canvas.SetTop(ghost, at.Y - grip);
        Canvas.SetLeft(ghost, 14); // a little aside, so the list and the line stay readable
    }

    List<object> Siblings() =>
        (list.Items.Groups?.Cast<CollectionViewGroup>().FirstOrDefault(g => g.Items.Contains(item))?.Items ?? (IEnumerable<object>)list.Items.Cast<object>()).ToList();

    ListBoxItem? Row(object of) => list.ItemContainerGenerator.ContainerFromItem(of) as ListBoxItem;
    double Top(ListBoxItem row) => row.TranslatePoint(new Point(), list).Y;

    static ScrollViewer? Viewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as ScrollViewer ?? Viewer(child)) is { } found) return found;
        }
        return null;
    }
}
