using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Multiroom.App;

public partial class BrowserView : UserControl
{
    public BrowserView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => { if (DataContext is BrowserViewModel model) model.SetWidth(Bounds.Width); };
        AddHandler(PointerPressedEvent, (_, _) => _held = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(ScrollViewer.ScrollChangedEvent, LoadMoreNearEnd);
        FastScroll.PointerPressed += ScrollerPressed;
        FastScroll.PointerMoved += (_, e) => { if (_scrubbing) Scrub(e.GetPosition(FastScroll).Y); };
        FastScroll.PointerReleased += (_, _) => EndScrub();
        FastScroll.PointerCaptureLost += (_, _) => EndScrub();
        DataContextChanged += (_, _) =>
        {
            if (_model is { } old) old.PropertyChanged -= ModelChanged;
            _model = DataContext as BrowserViewModel;
            if (_model is { } now) now.PropertyChanged += ModelChanged;
        };
    }

    // Another page opens at its top, not where the last one of its kind was left (not on a refresh or more rows).
    private BrowserViewModel? _model;
    private void ModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BrowserViewModel.IsOpening) || _model is not { IsOpening: true }) return;
        foreach (var page in new[] { SectionPage, AlbumPage, ArtistPage, ListScroll }) if (page is not null) page.Offset = default;
    }

    // The fast scroller: pressed, the drag is its own (not the list's scroll, not the menu's swipe).
    private bool _scrubbing;
    private string? _scrubLetter;
    private ScrollViewer? ListScroll => MediaList.Scroll as ScrollViewer;
    // The list scrolls (it is longer than it shows) or has letters to jump to.
    private bool Scrollable => DataContext is BrowserViewModel { CanFastScroll: true }
        || ListScroll is { } scroll && scroll.Extent.Height > scroll.Viewport.Height + 1;
    private void ScrollerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!Scrollable) return;
        e.PreventGestureRecognition(); e.Pointer.Capture(FastScroll); e.Handled = true;
        _scrubbing = true; _scrubLetter = null; Scrub(e.GetPosition(FastScroll).Y);
    }
    private void Scrub(double y)
    {
        if (DataContext is not BrowserViewModel model) return;
        var fraction = Math.Clamp(y / Math.Max(1, FastScroll.Bounds.Height), 0, 1);
        PlaceThumb(fraction);
        if (!model.CanFastScroll)
        {
            // No letters: the loaded list follows the thumb.
            if (ListScroll is { } plain) plain.Offset = new Vector(0, fraction * Math.Max(0, plain.Extent.Height - plain.Viewport.Height));
            return;
        }
        if (model.LetterAt(fraction) is not { } letter) return;
        BubbleLetter.Text = letter.Letter; LetterBubble.IsVisible = true;
        LetterBubble.Margin = new Thickness(0, Math.Clamp(ScrollThumb.Margin.Top + ScrollThumb.Height / 2 - LetterBubble.Height,
            0, Math.Max(0, FastScroll.Bounds.Height - LetterBubble.Height)), 48, 0);
        if (letter.Letter == _scrubLetter) return;
        _scrubLetter = letter.Letter;
        if (ListScroll is not { } scroll) return;
        // Loaded: the list moves to the letter's band; else it loads from the letter and starts at the top.
        scroll.Offset = model.JumpTo(letter) is { } band && model.Bands.Count > 0
            ? new Vector(0, Math.Min(band * scroll.Extent.Height / model.Bands.Count, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)))
            : default;
    }
    private void EndScrub() { _scrubbing = false; LetterBubble.IsVisible = false; }
    private void PlaceThumb(double fraction) =>
        ScrollThumb.Margin = new Thickness(0, fraction * Math.Max(0, FastScroll.Bounds.Height - ScrollThumb.Height), 9, 0);
    // More of a long list loads by itself as the end comes near (a screen or so ahead), no button.
    private void LoadMoreNearEnd(object? sender, ScrollChangedEventArgs e)
    {
        // Not dragged, the thumb follows the list: in the whole list where it has letters, else in what is loaded.
        if (e.Source == ListScroll && ListScroll is { } list && DataContext is BrowserViewModel shown)
        {
            ScrollThumb.IsVisible = Scrollable;
            // As long as the part shown is of the list: of the whole list where it has letters, else of what is loaded.
            var shownPart = list.Extent.Height > 0 ? list.Viewport.Height / list.Extent.Height : 1;
            if (shown.CanFastScroll && shown.Total is > 0 and { } total) shownPart *= (double)shown.Items.Count / total;
            ScrollThumb.Height = Math.Max(32, Math.Min(1, shownPart) * FastScroll.Bounds.Height);
            if (!_scrubbing)
                PlaceThumb(shown.CanFastScroll
                    ? shown.FractionOf(list.Extent.Height > 0 ? (list.Offset.Y + list.Viewport.Height / 2) / list.Extent.Height : 0)
                    : list.Offset.Y / Math.Max(1, list.Extent.Height - list.Viewport.Height));
        }
        if (e.Source is ScrollViewer view && DataContext is BrowserViewModel { HasMore: true, IsLoading: false } model
            && view.Extent.Height - view.Offset.Y - view.Viewport.Height < Math.Max(600, view.Viewport.Height))
            model.MoreCommand.Execute(null);
    }
    // A long press opens the sheet, and its release would click the row too.
    private bool _held;
    private void TapRow(object? sender, RoutedEventArgs e)
    {
        if (_held) { _held = false; return; }
        if (sender is Button { Tag: MediaRow row } && DataContext is BrowserViewModel model) model.Tap(row);
    }
    private void OpenRow(object? sender, RoutedEventArgs e)
    {
        if (_held) { _held = false; return; }
        if (sender is Button { Tag: MediaRow row } && DataContext is BrowserViewModel model)
            model.OpenRowCommand.Execute(row);
    }
    private void RequestRowActions(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Button { Tag: MediaRow row } || DataContext is not BrowserViewModel model || !model.RequestActions(row)) return;
        e.Handled = true; _held = true;
    }
}
