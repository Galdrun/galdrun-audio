using System.Collections;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Multiroom.App;

// The rows of a MediaList, inside its ScrollViewer: only the rows near the viewport have a control. A control is made
// once per kind of row and kept in the tree; scrolling, or an item replaced (a part read into a whole list), only gives
// it another item as its DataContext. Avalonia's VirtualizingStackPanel takes a recycled row out of the tree and puts
// it back, building and styling it anew: on a phone a jump with the fast scroller took 65-100 ms a frame (measured).
// Rows of one kind have one height, measured once from the first such item; cells (IsCell, covers) stand Columns to
// a line, in their kind's height.
public sealed class VirtualListPanel : Panel
{
    public static readonly StyledProperty<IList?> ItemsSourceProperty =
        AvaloniaProperty.Register<VirtualListPanel, IList?>(nameof(ItemsSource));
    public IList? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<VirtualListPanel, int>(nameof(Columns), 1, coerce: (_, value) => Math.Max(1, value));
    public int Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }

    public Func<object?, string> KindOf { get; set; } = _ => "";
    public Func<object?, bool> IsCell { get; set; } = _ => false;
    public Func<string, Control>? CreateRow { get; set; }
    // An item got a control (it shows, or is about to): the list reads what it still lacks.
    public event Action<int>? Realized;

    // Rows bound beyond each end of the viewport, so a row is ready before it shows.
    private const double Spare = 300;
    private ScrollViewer? _scroll;
    private INotifyCollectionChanged? _observed;
    private double _width = double.NaN;
    private readonly Dictionary<string, double> _heights = [];
    private int[] _lineStart = [];   // Each line's first item.
    private double[] _lineTop = [0]; // Each line's top, and the end of the last.
    private bool _stale = true;
    private readonly Dictionary<int, Control> _bound = [];
    private readonly Dictionary<Control, string> _kinds = [];
    private readonly Dictionary<string, Stack<Control>> _pool = [];
    private readonly List<int> _wanted = [];
    private readonly List<KeyValuePair<int, Control>> _leaving = [];

    public int Count => ItemsSource?.Count ?? 0;
    // The control showing an item, while it has one.
    public Control? RowAt(int index) => _bound.GetValueOrDefault(index);
    public IEnumerable<(Control Row, int Index)> Rows => _bound.OrderBy(b => b.Key).Select(b => (b.Value, b.Key));
    // Where an item's line starts, for a jump to it.
    public double TopOf(int index)
    {
        if (_stale || _lineStart.Length == 0) return 0;
        var line = Array.BinarySearch(_lineStart, index);
        return _lineTop[line >= 0 ? line : ~line - 1];
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty)
        {
            if (_observed is { } old) old.CollectionChanged -= ItemsChanged;
            _observed = ItemsSource as INotifyCollectionChanged;
            if (_observed is { } now) now.CollectionChanged += ItemsChanged;
            _stale = true; InvalidateMeasure();
        }
        else if (change.Property == ColumnsProperty) { _heights.Clear(); _stale = true; InvalidateMeasure(); }
    }

    private void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // An item replaced by one of its kind (a blank by its row): the lines stay, a control showing it gets it.
        if (e is { Action: NotifyCollectionChangedAction.Replace, OldItems: [var old], NewItems: [var item] }
            && KindOf(old) == KindOf(item) && IsCell(old) == IsCell(item))
        {
            if (_bound.TryGetValue(e.NewStartingIndex, out var row)) row.DataContext = item;
            return;
        }
        _stale = true; InvalidateMeasure();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scroll = this.FindAncestorOfType<ScrollViewer>();
        if (_scroll is not null) _scroll.ScrollChanged += Scrolled;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_scroll is not null) _scroll.ScrollChanged -= Scrolled;
        _scroll = null;
    }

    private void Scrolled(object? sender, ScrollChangedEventArgs e) => InvalidateMeasure();

    private double CellWidth(double width) => width / Columns;

    // A kind's height, from the first of its items, measured once per width.
    private double HeightOf(string kind, object? item, bool cell)
    {
        if (_heights.TryGetValue(kind, out var height)) return height;
        var row = Take(kind);
        row.DataContext = item; row.IsVisible = true; // A hidden control measures as nothing.
        row.Measure(new Size(cell ? CellWidth(_width) : _width, double.PositiveInfinity));
        height = _heights[kind] = Math.Max(1, row.DesiredSize.Height);
        Give(row);
        return height;
    }

    private void Layout(IList items)
    {
        var starts = new List<int>();
        var tops = new List<double>();
        double y = 0;
        var columns = Columns;
        for (var i = 0; i < items.Count;)
        {
            starts.Add(i); tops.Add(y);
            var item = items[i];
            var kind = KindOf(item);
            var cell = IsCell(item);
            y += HeightOf(kind, item, cell);
            var next = i + 1;
            if (cell) while (next < items.Count && next - i < columns && IsCell(items[next]) && KindOf(items[next]) == kind) next++;
            i = next;
        }
        tops.Add(y);
        _lineStart = [.. starts]; _lineTop = [.. tops];
        _stale = false;
    }

    private int LineAt(double y)
    {
        var at = Array.BinarySearch(_lineTop, 0, _lineStart.Length, y);
        return Math.Clamp(at >= 0 ? at : ~at - 1, 0, Math.Max(0, _lineStart.Length - 1));
    }

    // The part of the panel in the viewport: the panel may stand below a header in the scrolled content.
    private (double Top, double Bottom) Window()
    {
        if (_scroll is not { } scroll) return (0, double.PositiveInfinity);
        var content = scroll.Content as Visual;
        var origin = content is null || ReferenceEquals(content, this) ? 0 : this.TranslatePoint(default, content)?.Y ?? 0;
        var viewport = scroll.Viewport.Height > 0 ? scroll.Viewport.Height : scroll.Bounds.Height > 0 ? scroll.Bounds.Height : 800;
        var top = scroll.Offset.Y - origin;
        return (top, top + viewport);
    }

    private Control Take(string kind)
    {
        if (_pool.TryGetValue(kind, out var free) && free.TryPop(out var row)) return row;
        row = CreateRow!(kind);
        row.IsVisible = false;
        _kinds[row] = kind;
        Children.Add(row);
        return row;
    }

    private void Give(Control row)
    {
        row.IsVisible = false;
        var kind = _kinds[row];
        if (!_pool.TryGetValue(kind, out var free)) _pool[kind] = free = new();
        free.Push(row);
    }

    // Gives the items of the lines in the window a control each: one that left the window first, of their kind.
    private void Bind(IList items, int firstLine, int lastLine)
    {
        _wanted.Clear();
        var end = lastLine + 1 < _lineStart.Length ? _lineStart[lastLine + 1] : items.Count;
        for (var i = _lineStart[firstLine]; i < end; i++) _wanted.Add(i);
        var from = _wanted.Count > 0 ? _wanted[0] : 0;
        var to = _wanted.Count > 0 ? _wanted[^1] : -1;
        _leaving.Clear();
        foreach (var bound in _bound) if (bound.Key < from || bound.Key > to) _leaving.Add(bound);
        foreach (var leaving in _leaving) _bound.Remove(leaving.Key);
        foreach (var index in _wanted)
        {
            var item = items[index];
            if (_bound.TryGetValue(index, out var shown))
            {
                if (!ReferenceEquals(shown.DataContext, item)) { shown.DataContext = item; Realized?.Invoke(index); }
                continue;
            }
            var kind = KindOf(item);
            Control? row = null;
            for (var i = 0; i < _leaving.Count; i++)
                if (_kinds[_leaving[i].Value] == kind) { row = _leaving[i].Value; _leaving.RemoveAt(i); break; }
            row ??= Take(kind);
            if (!ReferenceEquals(row.DataContext, item)) row.DataContext = item;
            row.IsVisible = true;
            _bound[index] = row;
            Realized?.Invoke(index);
        }
        foreach (var leaving in _leaving) Give(leaving.Value);
        _leaving.Clear();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
        if (width != _width) { _width = width; _heights.Clear(); _stale = true; }
        if (ItemsSource is not { Count: > 0 } items || CreateRow is null)
        {
            foreach (var row in _bound.Values) Give(row);
            _bound.Clear();
            return new Size(width, 0);
        }
        if (_stale) Layout(items);
        var (top, bottom) = Window();
        Bind(items, LineAt(top - Spare), LineAt(bottom + Spare));
        foreach (var (index, row) in _bound)
            row.Measure(new Size(IsCell(items[index]) ? CellWidth(width) : width, _heights[_kinds[row]]));
        return new Size(width, _lineTop[^1]);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var items = ItemsSource;
        foreach (var (index, row) in _bound)
        {
            if (items is null || index >= items.Count) continue;
            var line = Array.BinarySearch(_lineStart, index);
            if (line < 0) line = ~line - 1;
            var height = _heights[_kinds[row]];
            if (IsCell(items[index]))
            {
                var cell = CellWidth(finalSize.Width);
                row.Arrange(new Rect((index - _lineStart[line]) * cell, _lineTop[line], cell, height));
            }
            else row.Arrange(new Rect(0, _lineTop[line], finalSize.Width, height));
        }
        return finalSize;
    }
}
