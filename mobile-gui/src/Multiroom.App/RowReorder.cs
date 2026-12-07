using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Transformation;

namespace Multiroom.App;

// Drag-to-reorder for a list of rows of one height (the queue, an open playlist): a row's grip pressed starts it
// (the press taken from the scroll viewer: the page must not scroll along), the row follows the finger, dimmed over
// the others (class dragging), which slide aside to show where it lands (class reordering on the list: their
// transition). Near the list's top or bottom edge it scrolls by itself. Let go, Moved gets the row and where it
// lands; the owner moves it in its collection at once, so the row stays where it was dropped.
internal sealed class RowReorder
{
    private const double Threshold = 6, Edge = 56, MaxStep = 18;
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(30);
    private readonly Control _list;
    private readonly ScrollViewer _scroll;
    private readonly Func<IEnumerable<(Control Row, int Index)>> _rows;
    private readonly Func<Control, int> _indexOf;
    private readonly UiTimer _edgeScroll;
    private Control? _item;
    private IPointer? _pointer;
    private Point _press, _at;
    // The finger's height in the visible part of the list (the scroll viewer's), for the edges.
    private double _viewportY;
    private int _from, _to;
    private bool _shiftsShown;

    public RowReorder(Control list, ScrollViewer scroll, Func<IEnumerable<(Control Row, int Index)>> rows, Func<Control, int> indexOf)
    {
        (_list, _scroll, _rows, _indexOf) = (list, scroll, rows, indexOf);
        _edgeScroll = new UiTimer(ScrollAtEdge);
    }
    // The row and the index it lands at, when it moved.
    public event Action<Control, int>? Moved;
    public bool IsDragging { get; private set; }
    public bool IsPressed => _item is not null;

    // A grip pressed on the row: the press is the reorder's, not the scroll viewer's.
    public void Press(Control row, PointerPressedEventArgs e)
    {
        _item = row; _pointer = e.Pointer;
        _press = _at = e.GetPosition(_list);
        e.Handled = true;
        e.PreventGestureRecognition();
    }

    // True while the press is the reorder's (the owner does nothing else with it).
    public bool Move(PointerEventArgs e)
    {
        if (_item is null || _pointer != e.Pointer) return false;
        _at = e.GetPosition(_list);
        if (!IsDragging)
        {
            var delta = _at - _press;
            if (Math.Abs(delta.X) < Threshold && Math.Abs(delta.Y) < Threshold) return true;
            IsDragging = true;
            e.Pointer.Capture(_list);
            _item.Classes.Add("dragging");
            _list.Classes.Add("reordering");
            _from = _to = _indexOf(_item);
        }
        Follow();
        _viewportY = e.GetPosition(_scroll).Y;
        if (_viewportY < Edge || _viewportY > _scroll.Bounds.Height - Edge) { if (!_edgeScroll.IsRunning) _edgeScroll.Start(Tick); }
        else _edgeScroll.Stop();
        return true;
    }

    // True when the press was the reorder's; a drag let go moves the row.
    public bool Release(PointerReleasedEventArgs e)
    {
        if (_item is null) return false;
        var (item, dragging, from, to) = (_item, IsDragging, _from, _to);
        Reset();
        e.Pointer.Capture(null);
        e.Handled = true;
        if (dragging && from >= 0 && to != from) Moved?.Invoke(item, to);
        return true;
    }

    public void Reset()
    {
        _edgeScroll.Stop();
        // Without the slide, so the rows do not animate back from where they were shown.
        _list.Classes.Remove("reordering");
        if (IsDragging) foreach (var (row, _) in _rows()) row.ClearValue(Visual.RenderTransformProperty);
        _item?.Classes.Remove("dragging");
        _item = null; _pointer = null;
        IsDragging = false; _shiftsShown = false;
    }

    // Held near an edge: the list scrolls (faster nearer the edge) and the row stays under the finger.
    private void ScrollAtEdge()
    {
        if (!IsDragging || _item is null) { _edgeScroll.Stop(); return; }
        var viewport = _viewportY;
        var height = _scroll.Bounds.Height;
        var step = viewport < Edge ? -MaxStep * (Edge - viewport) / Edge : viewport > height - Edge ? MaxStep * (viewport - height + Edge) / Edge : 0;
        var max = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        var next = Math.Clamp(_scroll.Offset.Y + step, 0, max);
        var moved = next - _scroll.Offset.Y;
        if (moved == 0) return;
        _scroll.Offset = new Vector(_scroll.Offset.X, next);
        _at = new Point(_at.X, _at.Y + moved);
        Follow();
    }

    // The dragged row at the finger; it lands before the first row whose middle is below the finger (after the last
    // whose middle is above it), and the rows between slide by its height to make room. The others only change when
    // the landing index does: set on every move, their slide restarted and the drag stuttered.
    private void Follow()
    {
        if (_item is null || _from < 0) return;
        var offset = _at.Y - _press.Y;
        if (_item.RenderTransform is TranslateTransform follow) follow.Y = offset;
        else _item.RenderTransform = new TranslateTransform(0, offset);
        var rows = _rows().ToArray();
        var to = _from;
        foreach (var (row, index) in rows)
        {
            var middle = row.Bounds.Top + row.Bounds.Height / 2;
            if (index < _from && _at.Y < middle) to = Math.Min(to, index);
            else if (index > _from && _at.Y > middle) to = Math.Max(to, index);
        }
        if (to == _to && _shiftsShown) return;
        _to = to; _shiftsShown = true;
        var step = _item.Bounds.Height;
        foreach (var (row, index) in rows)
        {
            if (ReferenceEquals(row, _item)) continue;
            var shift = index > _from && index <= to ? -step : index < _from && index >= to ? step : 0;
            if (shift == 0) row.ClearValue(Visual.RenderTransformProperty);
            else row.RenderTransform = TransformOperations.Parse($"translateY({shift.ToString(System.Globalization.CultureInfo.InvariantCulture)}px)");
        }
    }
}
