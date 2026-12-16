using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace LGLauncher;

internal sealed class HomeLibraryPanel : VirtualizingPanel
{
    private readonly Func<Game[], double, double> _rowHeight;
    private readonly SortedDictionary<int, Control> _realized = new();
    private double[] _rowEdges = [0];
    private double _width;
    private Rect _viewport;
    private (int First, int End) _range;

    public HomeLibraryPanel(Func<Game[], double, double> rowHeight)
    {
        _rowHeight = rowHeight;
        UseLayoutRounding = false;
        EffectiveViewportChanged += (_, args) =>
        {
            // Interface scaling can clip the effective viewport before the page scroller ends.
            // Keep the scroll clip and the row edges in the same layout coordinates.
            _viewport = this.FindAncestorOfType<ScrollContentPresenter>() is { } presenter &&
                presenter.TranslatePoint(default, this) is { } origin
                ? new Rect(origin, presenter.Bounds.Size)
                : args.EffectiveViewport;
            // Scrolling inside the same rows only repositions the scroll content.
            if (BufferedRange() != _range) InvalidateMeasure();
        };
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (ItemContainerGenerator is not { } generator || !double.IsFinite(availableSize.Width)) return default;

        if (_width != availableSize.Width || _rowEdges.Length != Items.Count + 1)
        {
            _width = availableSize.Width;
            _rowEdges = new double[Items.Count + 1];
            for (var index = 0; index < Items.Count; index++)
            {
                _rowEdges[index + 1] = _rowEdges[index] + _rowHeight((Game[])Items[index]!, _width);
            }
        }

        _range = BufferedRange();
        foreach (var (index, row) in _realized.ToArray())
        {
            if ((index < _range.First || index >= _range.End) && !row.IsKeyboardFocusWithin) RemoveRow(index, row);
        }
        for (var index = _range.First; index < _range.End; index++)
        {
            if (_realized.ContainsKey(index)) continue;
            var item = Items[index];
            generator.NeedsContainer(item, index, out var recycleKey);
            var row = generator.CreateContainer(item, index, recycleKey);
            generator.PrepareItemContainer(row, item, index);
            var position = _realized.Keys.TakeWhile(existing => existing < index).Count();
            _realized.Add(index, row);
            InsertInternalChild(position, row);
            generator.ItemContainerPrepared(row, item, index);
        }
        foreach (var row in _realized.Values)
        {
            row.Measure(new Size(_width, double.PositiveInfinity));
        }
        return new Size(_width, _rowEdges[^1]);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, row) in _realized)
        {
            row.Arrange(RowBounds(index));
        }
        return finalSize;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs args)
    {
        foreach (var (index, row) in _realized.ToArray())
        {
            RemoveRow(index, row);
        }
        _rowEdges = [0];
        InvalidateMeasure();
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        _realized.Clear();
        _rowEdges = [0];
        InvalidateMeasure();
    }

    protected override Control? ContainerFromIndex(int index) => _realized.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, row) in _realized)
        {
            if (row == container) return index;
        }
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => _realized.Values;

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= _rowEdges.Length - 1 || !IsEffectivelyVisible) return null;
        this.BringIntoView(RowBounds(index));
        UpdateLayout();
        return ContainerFromIndex(index);
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var index = from is Control control ? IndexFromContainer(control) : -1;
        var target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Items.Count - 1,
            NavigationDirection.Next or NavigationDirection.Down when index >= 0 => index + 1,
            NavigationDirection.Previous or NavigationDirection.Up when index >= 0 => index - 1,
            _ => index
        };
        if (index == target) return from;
        if (wrap && Items.Count > 0) target = (target + Items.Count) % Items.Count;
        return ScrollIntoView(target);
    }

    private (int First, int End) BufferedRange()
    {
        var count = _rowEdges.Length - 1;
        if (count == 0) return default;
        // A fully clipped panel may receive no further viewport notifications until it overlaps.
        if (_viewport.Height <= 0 || _viewport.Bottom <= 0) return (0, 1);

        var top = Array.BinarySearch(_rowEdges, _viewport.Top);
        var bottom = Array.BinarySearch(_rowEdges, _viewport.Bottom);
        var firstVisible = top >= 0 ? top : ~top - 1;
        var endVisible = bottom >= 0 ? bottom : ~bottom;
        return (Math.Max(0, firstVisible - 1), Math.Min(count, endVisible + 1));
    }

    private Rect RowBounds(int index) => new(0, _rowEdges[index], _width, _rowEdges[index + 1] - _rowEdges[index]);

    private void RemoveRow(int index, Control row)
    {
        ItemContainerGenerator?.ClearItemContainer(row);
        RemoveInternalChild(row);
        _realized.Remove(index);
    }
}
