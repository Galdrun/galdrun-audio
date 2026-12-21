using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Multiroom.App.Api;

namespace Multiroom.App;

// The base of the app's lists (but the queue's): its items in a VirtualListPanel, with a header above them that
// scrolls along, a spinner below them while more are read, and one scroll bar at the right edge, dragged to move
// anywhere in the list. On a sorted list (letters from the server, or a whole list sorted by SortKeyOf) a bubble
// beside the bar names the letter there. A tap on a row raises ItemTapped, a long press ItemHeld; rows give no
// touch feedback (a finger scrolling the list would light the row it started on).
// A derived list says what its rows are: CreateRow, KindOf, IsCell and ColumnsFor.
public abstract class MediaList : Grid
{
    public static readonly StyledProperty<IList?> ItemsSourceProperty =
        AvaloniaProperty.Register<MediaList, IList?>(nameof(ItemsSource));
    public IList? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public static readonly StyledProperty<object?> HeaderProperty =
        AvaloniaProperty.Register<MediaList, object?>(nameof(Header));
    public object? Header { get => GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public static readonly StyledProperty<bool> IsLoadingMoreProperty =
        AvaloniaProperty.Register<MediaList, bool>(nameof(IsLoadingMore));
    public bool IsLoadingMore { get => GetValue(IsLoadingMoreProperty); set => SetValue(IsLoadingMoreProperty, value); }
    // The server's letters of a sorted list, by their first row; without them a sorted whole list gets its own.
    public static readonly StyledProperty<IReadOnlyList<BrowseLetter>?> LettersProperty =
        AvaloniaProperty.Register<MediaList, IReadOnlyList<BrowseLetter>?>(nameof(Letters));
    public IReadOnlyList<BrowseLetter>? Letters { get => GetValue(LettersProperty); set => SetValue(LettersProperty, value); }
    // The scroll bar at the right edge, dragged to move anywhere in the list; off, a special list has none (nor its
    // strip that takes the finger).
    public static readonly StyledProperty<bool> ShowScrollBarProperty =
        AvaloniaProperty.Register<MediaList, bool>(nameof(ShowScrollBar), true);
    public bool ShowScrollBar { get => GetValue(ShowScrollBarProperty); set => SetValue(ShowScrollBarProperty, value); }
    public static readonly StyledProperty<bool> ShowLettersProperty =
        AvaloniaProperty.Register<MediaList, bool>(nameof(ShowLetters), true);
    public bool ShowLetters { get => GetValue(ShowLettersProperty); set => SetValue(ShowLettersProperty, value); }
    // The rows' space at the sides and below (a header can run edge to edge).
    public static readonly StyledProperty<Thickness> RowsMarginProperty =
        AvaloniaProperty.Register<MediaList, Thickness>(nameof(RowsMargin));
    public Thickness RowsMargin { get => GetValue(RowsMarginProperty); set => SetValue(RowsMarginProperty, value); }

    public event Action<object>? ItemTapped;
    // A long press: true when it opened something (its release then taps nothing).
    public event Func<object, bool>? ItemHeld;
    // An item got a row: what it still lacks is read (a whole list's parts).
    public event Action<int>? Realized;
    // The end of what is read comes near (a screen or so ahead): the next part is read.
    public event Action? NearEnd;

    public ScrollViewer Scroll { get; }
    public VirtualListPanel Rows { get; }
    private readonly ContentControl _header = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Arc _more = new() { Classes = { "busy" }, Width = 28, Height = 28, Margin = new Thickness(0, 12), IsVisible = false };
    private readonly Grid _bar = new() { Classes = { "ownswipe" }, Width = 44, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent };
    private readonly Border _thumb = new() { Width = 2, Height = 32, Background = Brush.Parse("#858585"),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 9, 0), IsVisible = false };
    private readonly TextBlock _letter = new() { FontSize = 34, FontWeight = FontWeight.Bold, Foreground = Brush.Parse("#CBEC97"),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _bubble;
    private bool _scrubbing;
    private IReadOnlyList<BrowseLetter>? _scrubLetters;
    private bool _held;

    protected MediaList()
    {
        Rows = new VirtualListPanel { KindOf = KindOf, IsCell = IsCell, CreateRow = CreateRow };
        Rows.Realized += index => Realized?.Invoke(index);
        Scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            Content = new StackPanel { Children = { _header, Rows, _more } },
        };
        _bubble = new Border { Width = 72, Height = 72, CornerRadius = new CornerRadius(36, 36, 4, 36), Background = Brush.Parse("#2C372F"),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsVisible = false, IsHitTestVisible = false,
            Child = _letter };
        _bar.Children.Add(_thumb);
        Children.Add(Scroll); Children.Add(_bar); Children.Add(_bubble);
        Avalonia.Automation.AutomationProperties.SetName(_bar, Loc.T("List.FastScroll"));

        Scroll.ScrollChanged += Scrolled;
        SizeChanged += (_, e) => Rows.Columns = ColumnsFor(e.NewSize.Width - RowsMargin.Left - RowsMargin.Right);
        _bar.PointerPressed += BarPressed;
        _bar.PointerMoved += (_, e) => { if (_scrubbing) Scrub(e.GetPosition(_bar).Y); };
        _bar.PointerReleased += (_, _) => EndScrub();
        _bar.PointerCaptureLost += (_, _) => EndScrub();
        Rows.AddHandler(PointerPressedEvent, (_, _) => _held = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        Rows.AddHandler(TappedEvent, RowTapped, handledEventsToo: true);
        Rows.AddHandler(ContextRequestedEvent, RowHeld);
    }

    protected abstract Control CreateRow(string kind);
    protected virtual string KindOf(object? item) => "";
    protected virtual bool IsCell(object? item) => false;
    protected virtual int ColumnsFor(double width) => 1;
    // The text a sorted list is sorted by (its letters come from it); null where the list is not sorted by name.
    protected virtual string? SortKeyOf(object? item) => null;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty) Rows.ItemsSource = ItemsSource;
        else if (change.Property == HeaderProperty) _header.Content = Header;
        else if (change.Property == IsLoadingMoreProperty) _more.IsVisible = IsLoadingMore;
        else if (change.Property == RowsMarginProperty) Rows.Margin = RowsMargin;
        else if (change.Property == ShowScrollBarProperty) { _bar.IsVisible = ShowScrollBar; if (!ShowScrollBar) EndScrub(); }
    }

    public void ScrollToTop() { _pending = null; Scroll.Offset = default; }
    // Scrolls to an offset once the list has its rows (a page loading back to where it was left): in the layout pass
    // that lays them out, so the list never shows at its top first.
    public void ScrollTo(double offset) { _pending = offset; ApplyPending(); }
    private double? _pending;
    private void ApplyPending()
    {
        if (_pending is not { } offset || Scroll.Extent.Height <= Scroll.Viewport.Height) return;
        _pending = null;
        Scroll.Offset = new Vector(0, Math.Min(offset, Scroll.Extent.Height - Scroll.Viewport.Height));
    }
    public void ScrollToItem(int index) => Scroll.Offset = new Vector(0, Rows.Bounds.Y + Rows.TopOf(index));

    // The control a pointer event came from: the row of the panel holding it.
    private object? ItemOf(RoutedEventArgs e)
    {
        for (var visual = e.Source as Visual; visual is not null; visual = visual.GetVisualParent())
            if (visual is Control row && ReferenceEquals(row.Parent, Rows)) return row.DataContext;
        return null;
    }
    private void RowTapped(object? sender, TappedEventArgs e)
    {
        if (_held) { _held = false; return; }
        if (ItemOf(e) is { } item) ItemTapped?.Invoke(item);
    }
    private void RowHeld(object? sender, ContextRequestedEventArgs e)
    {
        if (ItemOf(e) is not { } item || ItemHeld?.Invoke(item) != true) return;
        e.Handled = true; _held = true;
    }

    private bool Scrollable => Scroll.Extent.Height > Scroll.Viewport.Height + 1;

    private void Scrolled(object? sender, ScrollChangedEventArgs e)
    {
        ApplyPending();
        _thumb.IsVisible = Scrollable;
        var shown = Scroll.Extent.Height > 0 ? Scroll.Viewport.Height / Scroll.Extent.Height : 1;
        _thumb.Height = Math.Max(32, Math.Min(1, shown) * _bar.Bounds.Height);
        if (!_scrubbing) PlaceThumb(Scroll.Offset.Y / Math.Max(1, Scroll.Extent.Height - Scroll.Viewport.Height));
        if (Scroll.Extent.Height - Scroll.Offset.Y - Scroll.Viewport.Height < Math.Max(600, Scroll.Viewport.Height)) NearEnd?.Invoke();
    }

    // Pressed, the drag is the bar's own (not the list's scroll, not the menu's swipe).
    private void BarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!Scrollable) return;
        e.PreventGestureRecognition(); e.Pointer.Capture(_bar); e.Handled = true;
        _scrubbing = true;
        _scrubLetters = ShowLetters ? Letters ?? OwnLetters() : null;
        Scrub(e.GetPosition(_bar).Y);
    }
    private void Scrub(double y)
    {
        var fraction = Math.Clamp(y / Math.Max(1, _bar.Bounds.Height), 0, 1);
        PlaceThumb(fraction);
        Scroll.Offset = new Vector(0, fraction * Math.Max(0, Scroll.Extent.Height - Scroll.Viewport.Height));
        if (_scrubLetters is not { Count: > 1 } letters || ItemsSource is not { Count: > 0 } items) return;
        var at = fraction * items.Count;
        _letter.Text = (letters.LastOrDefault(l => l.Offset <= at) ?? letters[0]).Letter;
        _bubble.IsVisible = true;
        _bubble.Margin = new Thickness(0, Math.Clamp(_thumb.Margin.Top + _thumb.Height / 2 - _bubble.Height, 0,
            Math.Max(0, _bar.Bounds.Height - _bubble.Height)), 48, 0);
    }
    private void EndScrub() { _scrubbing = false; _bubble.IsVisible = false; }
    private void PlaceThumb(double fraction) =>
        _thumb.Margin = new Thickness(0, fraction * Math.Max(0, _bar.Bounds.Height - _thumb.Height), 9, 0);

    // A whole list sorted by its sort key has letters of its own: where each first letter starts (digits and signs as #).
    private IReadOnlyList<BrowseLetter>? OwnLetters()
    {
        if (ItemsSource is not { Count: > 1 } items) return null;
        var letters = new List<BrowseLetter>();
        string? last = null, previous = null;
        for (var i = 0; i < items.Count; i++)
        {
            if (SortKeyOf(items[i]) is not { Length: > 0 } key) return null;
            if (previous is not null && string.Compare(previous, key, StringComparison.CurrentCultureIgnoreCase) > 0) return null;
            previous = key;
            var first = char.ToUpperInvariant(key[0]);
            var letter = char.IsLetter(first) ? first.ToString() : "#";
            if (letter != last) { letters.Add(new BrowseLetter(letter, i)); last = letter; }
        }
        return letters;
    }
}
