using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Generators;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace LGLauncher;

internal sealed class SidebarGamePanel : VirtualizingPanel
{
    public static readonly StyledProperty<double> RowHeightProperty =
        AvaloniaProperty.Register<SidebarGamePanel, double>(nameof(RowHeight));

    private readonly SortedDictionary<int, Control> _realized = new();
    private readonly Stack<Control> _recycled = new();
    private IScrollAnchorProvider? _anchorProvider;
    private double[] _rowHeights = [];
    private double[] _rowEdges = [0];
    private double _width;
    private Rect _viewport;
    private (int First, int End) _range;

    public SidebarGamePanel()
    {
        EffectiveViewportChanged += (_, args) =>
        {
            _viewport = args.EffectiveViewport;
            if (BufferedRange() != _range)
                InvalidateMeasure();
        };
    }

    public double RowHeight
    {
        get => GetValue(RowHeightProperty);
        set => SetValue(RowHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (ItemContainerGenerator is not { } generator || !double.IsFinite(availableSize.Width) || RowHeight <= 0)
            return default;

        if (_width != availableSize.Width || _rowHeights.Length != Items.Count)
        {
            _width = availableSize.Width;
            _rowHeights = new double[Items.Count];
            Array.Fill(_rowHeights, RowHeight);
            _rowEdges = new double[Items.Count + 1];
            UpdateRowEdges(0);
        }

        var rowConstraint = new Size(_width, double.PositiveInfinity);
        var range = BufferedRange();
        while (true)
        {
            foreach (var (index, row) in _realized.ToArray())
            {
                if ((index < range.First || index >= range.End) && !row.IsKeyboardFocusWithin)
                    Recycle(index, row, generator);
            }
            for (var index = range.First; index < range.End; index++)
                Realize(index, generator);

            // Normal rows use the resource height. Transfer rows can wrap and change
            // height, so measure in the list's actual width and retain the result.
            var firstChanged = _rowHeights.Length;
            foreach (var (index, row) in _realized)
            {
                row.Measure(rowConstraint);
                var height = row.DesiredSize.Height > 0 ? row.DesiredSize.Height : RowHeight;
                if (_rowHeights[index] == height)
                    continue;

                _rowHeights[index] = height;
                firstChanged = Math.Min(firstChanged, index);
            }
            UpdateRowEdges(firstChanged);
            var measuredRange = BufferedRange();
            if (measuredRange == range)
                break;
            range = measuredRange;
        }

        _range = range;
        return new Size(_width, _rowEdges[^1]);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, row) in _realized)
        {
            var bounds = RowBounds(index, finalSize.Width);
            row.Arrange(bounds);
            if (_viewport.Intersects(bounds))
                _anchorProvider?.RegisterAnchorCandidate(row);
        }
        return finalSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        _anchorProvider = this.FindAncestorOfType<IScrollAnchorProvider>();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        foreach (var row in _realized.Values)
            _anchorProvider?.UnregisterAnchorCandidate(row);
        _anchorProvider = null;
        base.OnDetachedFromVisualTree(args);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs args)
    {
        if (ItemContainerGenerator is { } generator)
        {
            foreach (var (index, row) in _realized.ToArray())
                Recycle(index, row, generator);
        }
        ResetLayout();
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        _realized.Clear();
        _recycled.Clear();
        ResetLayout();
    }

    protected override Control? ContainerFromIndex(int index) => _realized.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, row) in _realized)
        {
            if (row == container)
                return index;
        }
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => _realized.Values;

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || !IsEffectivelyVisible)
            return null;

        UpdateLayout();
        if (index >= _rowHeights.Length)
            return null;

        this.BringIntoView(RowBounds(index, _width));
        UpdateLayout();
        var row = ContainerFromIndex(index);
        row?.BringIntoView();
        return row;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var index = from is Control row ? IndexFromContainer(row) : -1;
        int? target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Items.Count - 1,
            NavigationDirection.Next or NavigationDirection.Down when index >= 0 => index + 1,
            NavigationDirection.Previous or NavigationDirection.Up when index >= 0 => index - 1,
            NavigationDirection.Left or NavigationDirection.Right => index,
            _ => null
        };
        if (target is not { } targetIndex)
            return null;
        if (index == target)
            return from;
        if (wrap && index >= 0 && Items.Count > 0)
            targetIndex = (targetIndex + Items.Count) % Items.Count;
        return ScrollIntoView(targetIndex);
    }

    private void Realize(int index, ItemContainerGenerator generator)
    {
        if (_realized.ContainsKey(index))
            return;

        // LibraryGames contains data items and uses the same generated container for every game.
        var item = Items[index];
        generator.NeedsContainer(item, index, out var recycleKey);
        var row = _recycled.TryPop(out var recycled) ? recycled : generator.CreateContainer(item, index, recycleKey);
        generator.PrepareItemContainer(row, item, index);
        var position = _realized.Keys.TakeWhile(existing => existing < index).Count();
        _realized.Add(index, row);
        InsertInternalChild(position, row);
        generator.ItemContainerPrepared(row, item, index);
    }

    private void Recycle(int index, Control row, ItemContainerGenerator generator)
    {
        _anchorProvider?.UnregisterAnchorCandidate(row);
        generator.ClearItemContainer(row);
        RemoveInternalChild(row);
        _realized.Remove(index);
        _recycled.Push(row);
    }

    private (int First, int End) BufferedRange()
    {
        var count = _rowHeights.Length;
        // A standard wheel step advances 50 DIPs, farther than one standard row.
        var bufferedBottom = _viewport.Bottom + 2 * RowHeight;
        if (count == 0 || _viewport.Height <= 0 || bufferedBottom <= 0 || _viewport.Top >= _rowEdges[^1] + RowHeight)
            return default;

        var top = Array.BinarySearch(_rowEdges, _viewport.Top);
        var bottom = Array.BinarySearch(_rowEdges, _viewport.Bottom);
        var buffered = Array.BinarySearch(_rowEdges, bufferedBottom);
        var firstVisible = top >= 0 ? top : ~top - 1;
        var endVisible = bottom >= 0 ? bottom : ~bottom;
        var endBuffered = buffered >= 0 ? buffered : ~buffered;
        return (Math.Max(0, firstVisible - 1), Math.Min(count, Math.Max(endVisible + 1, endBuffered)));
    }

    private Rect RowBounds(int index, double width) => new(0, _rowEdges[index], width, _rowHeights[index]);

    private void UpdateRowEdges(int firstChanged)
    {
        for (var index = firstChanged; index < _rowHeights.Length; index++)
            _rowEdges[index + 1] = _rowEdges[index] + _rowHeights[index];
    }

    private void ResetLayout()
    {
        _rowHeights = [];
        _rowEdges = [0];
        _range = default;
        InvalidateMeasure();
    }
}
