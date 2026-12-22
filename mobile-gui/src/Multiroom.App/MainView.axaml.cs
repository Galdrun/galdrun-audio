using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Multiroom.App;

public partial class MainView : UserControl
{
    private readonly ShellViewModel _model;
    /// <summary>Now Playing rises from the bottom zone bar it was opened from (a tap or a swipe up on it).</summary>
    public void SlideInNowPlaying() => _nowPlaying.SlideIn();

    // Now Playing and Zone Setup rise from the bottom and slide back down when they close, however they are
    // closed; a swipe down closes them. The queue drops from the top instead and goes back up (no swipe: its
    // list scrolls). Now Playing rises only when opened from the zone bar (SlideInNowPlaying),
    // Zone Setup always. Zone Setup covers Now Playing: opening it from there leaves Now Playing in place
    // beneath it until it has risen, and closing it back to Now Playing uncovers it.
    private readonly SlidingPage _nowPlaying, _zoneSetup, _queue;
    private sealed class SlidingPage
    {
        private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(260);
        private readonly MainView _view;
        private readonly Control _page;
        private readonly Func<bool> _isOpen;
        private readonly bool _fromTop;
        private int _generation;
        public SlidingPage(MainView view, Control page, Func<bool> isOpen, bool fromTop = false)
        {
            _view = view; _page = page; _isOpen = isOpen; _fromTop = fromTop;
            page.IsVisible = isOpen();
            if (!fromTop) AttachSwipeDown();
        }
        // Where it is while closed: below the view, or above it.
        private double Away => (_fromTop ? -1 : 1) * Math.Max(_view.Bounds.Height, 1);
        public void SlideIn() => Slide(Away, 0);
        // Its page was opened or left; covered: another page rises over it, so it stays until that has.
        public void Changed(bool covered = false)
        {
            var generation = ++_generation;
            if (_isOpen()) { Unpin(); _page.IsVisible = true; _page.IsHitTestVisible = true; return; }
            if (!_page.IsVisible) return;
            _page.IsHitTestVisible = false;
            if (!covered) Slide((_page.RenderTransform as Avalonia.Media.TranslateTransform)?.Y ?? 0, Away);
            // Covered, it keeps its height: the zone bar beneath changes with the page, and its content must not move.
            else { _page.Height = _page.Bounds.Height; _page.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top; }
            Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (generation != _generation) return;
                _page.IsVisible = false; _page.RenderTransform = null; Unpin();
            }, Duration + TimeSpan.FromMilliseconds(20));
        }
        private void Unpin()
        {
            _page.Height = double.NaN; _page.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        }
        private void Slide(double from, double to)
        {
            var shift = new Avalonia.Media.TranslateTransform(0, from);
            _page.RenderTransform = shift;
            shift.Transitions = new Avalonia.Animation.Transitions { new Avalonia.Animation.DoubleTransition
                { Property = Avalonia.Media.TranslateTransform.YProperty, Duration = Duration, Easing = new Avalonia.Animation.Easings.CubicEaseOut() } };
            shift.Y = to;
        }

        // A swipe down closes it: not one that starts on a slider (it drags its value) or in a list scrolled
        // down (it scrolls back up).
        private void AttachSwipeDown()
        {
            Point? press = null; IPointer? pointer = null;
            _page.AddHandler(PointerPressedEvent, (_, e) =>
            {
                var source = e.Source as Visual;
                if (pointer is null && e.GetCurrentPoint(_page).Properties.IsLeftButtonPressed
                    && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Slider>(source, includeSelf: true) is null
                    && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<ScrollViewer>(source, includeSelf: true) is not { Offset.Y: > 0 })
                { press = e.GetPosition(_page); pointer = e.Pointer; }
            }, RoutingStrategies.Tunnel);
            // On the whole view: over text nothing captures the pointer, so the release goes to wherever it ends,
            // which may be past the page (the zone bar).
            _view.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (press is not { } start || pointer != e.Pointer) return;
                press = null; pointer = null;
                var delta = e.GetPosition(_page) - start;
                if (delta.Y < 60 || delta.Y <= Math.Abs(delta.X) * 1.5 || !_isOpen()) return;
                e.Handled = true;
                e.Pointer.Capture(null); // Not also a tap on the button it started on.
                if (!_view._model.GoBack()) _view._model.SelectedPage = "Home";
            }, RoutingStrategies.Tunnel);
            _page.PointerCaptureLost += (_, e) => { if (e.Pointer == pointer) { press = null; pointer = null; } };
        }
    }

    public MainView() : this(true) { }
    public MainView(bool loadPreferences) : this(new ShellViewModel(), loadPreferences) { }
    public MainView(ShellViewModel model, bool loadPreferences = true)
    {
        InitializeComponent();
        _model = model;
        DataContext = _model;
        _nowPlaying = new SlidingPage(this, NowPlayingPage, () => _model.IsNowPlaying);
        _zoneSetup = new SlidingPage(this, ZoneSetupPage, () => _model.IsZoneSetup);
        _queue = new SlidingPage(this, QueueSheet, () => _model.IsQueue, fromTop: true);
        if (loadPreferences) AttachedToVisualTree += async (_, _) => await _model.InitializeAsync();
        SizeChanged += (_, _) =>
        {
            var compact = Bounds.Width < 700;
            Navigation.IsVisible = !compact;
            Body.ColumnDefinitions[0].Width = new GridLength(compact ? 0 : 190);
            _model.SetWidth(Bounds.Width);
        };
        DetachedFromVisualTree += async (_, _) => await _model.DisconnectAsync();
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.HasInfo) && !_model.HasInfo) InfoButton.Flyout?.Hide();
            if (e.PropertyName == nameof(ShellViewModel.IsNowPlaying)) _nowPlaying.Changed(covered: _model.IsZoneSetup);
            if (e.PropertyName == nameof(ShellViewModel.IsZoneSetup))
            {
                _zoneSetup.Changed();
                if (_model.IsZoneSetup) _zoneSetup.SlideIn();
            }
            if (e.PropertyName == nameof(ShellViewModel.IsQueue) && !_model.IsQueue) _model.Playback.IsEditing = false;
            if (e.PropertyName == nameof(ShellViewModel.IsQueue))
            {
                _queue.Changed();
                if (!_model.IsQueue) return;
                _queue.SlideIn();
                // The queue opens on the playing track, once it is laid out.
                Avalonia.Threading.Dispatcher.UIThread.Post(QueuePage.ScrollToCurrent, Avalonia.Threading.DispatcherPriority.Loaded);
            }
        };
        _model.Playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackViewModel.IsSavingQueue) && _model.Playback.IsSavingQueue)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => SaveName.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
        };
        AttachedToVisualTree += (_, _) => { if (TopLevel.GetTopLevel(this) is { } top) top.BackRequested += SystemBack; };
        Func<int, bool> volumeKey = _model.StepZoneVolume;
        AttachedToVisualTree += (_, _) => App.VolumeKey = volumeKey;
        DetachedFromVisualTree += (_, _) => { if (App.VolumeKey == volumeKey) App.VolumeKey = null; };
        DetachedFromVisualTree += (_, _) => { if (TopLevel.GetTopLevel(this) is { } top) top.BackRequested -= SystemBack; };
        // A right click (or the mouse's back button) is the desktop's system back, wherever it lands, unless it
        // opened something there (a Home cover's sheet). Lists and buttons mark pointer events handled, so look past that.
        var contextTaken = false;
        AddHandler(PointerPressedEvent, (_, _) => contextTaken = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(ContextRequestedEvent, (_, e) => contextTaken = e.Handled, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        { if (e.InitialPressMouseButton is MouseButton.Right or MouseButton.XButton1 && !contextTaken && _model.GoBack()) e.Handled = true; },
            RoutingStrategies.Bubble, handledEventsToo: true);
        // A slider's knob pressed: the drag is the slider's. Without this a finger drifting up or down handed it to
        // the page's scroll viewer, and the knob stopped (the sliders felt hard to move).
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<Avalonia.Controls.Primitives.Thumb>(includeSelf: true) is { } thumb
                && thumb.FindAncestorOfType<Slider>() is not null)
                e.PreventGestureRecognition();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Menu swipes, decided while the finger moves (MenuSwipe below).
        AddHandler(PointerPressedEvent, SwipePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, SwipeMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, SwipeReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, e) => { if (e.Pointer == _swipePointer) { _swipePointer = null; if (_dragging) Settle(); } }, RoutingStrategies.Bubble, handledEventsToo: true);
    }
    // The menu by swipes (touch and pen; a mouse has its buttons), following the finger: from the left edge
    // rightwards the rail slides out, then the pages' names beside it, as far as the finger goes; leftwards anywhere
    // with it open, back in. Let go: drawn leftwards it closes whole (a short swipe too, never springing back open);
    // drawn rightwards it settles on the rail or, past a third of the names, rail and names. Not where a
    // swipe or drag of its own is: a slider, a text box, a grip, the volume dial, the zone swipes (class ownswipe).
    // Once it moves, the press is the menu's: what it began on gets no tap.
    private const double SwipeEdge = 28, SwipeStart = 12, RailWidth = 56, NamesWidth = 224;
    private Point _swipeStart;
    private IPointer? _swipePointer;
    private bool _dragging;
    private double _from, _open; // How far the menu was out at the start, and is now (0 closed, 56 rail, 280 names).
    private void SwipePressed(object? sender, PointerPressedEventArgs e)
    {
        _swipePointer = null;
        if (e.Pointer.Type == PointerType.Mouse || _model.IsSetup || OwnGesture(e.Source)) return;
        _swipeStart = e.GetPosition(this); _swipePointer = e.Pointer; _dragging = false;
        _from = _model.IsMenuExpanded ? RailWidth + NamesWidth : _model.IsMenuOpen ? RailWidth : 0;
    }
    private void SwipeMoved(object? sender, PointerEventArgs e)
    {
        if (_swipePointer != e.Pointer) return;
        var delta = e.GetPosition(this) - _swipeStart;
        if (!_dragging)
        {
            if (Math.Abs(delta.X) < SwipeStart) return;
            // Mostly sideways, and closed only from the edge rightwards.
            if (Math.Abs(delta.X) < Math.Abs(delta.Y) * 1.5 || _from == 0 && (delta.X < 0 || _swipeStart.X > SwipeEdge)) { _swipePointer = null; return; }
            _dragging = true;
            _model.MenuDragging = true;
            foreach (var part in new Visual[] { MenuRail, MenuPanel, MenuScrim }) part.Transitions = null; // It follows, no slide.
            e.Pointer.Capture(this); // What it began on gets no release: the swipe is the menu's.
        }
        e.Handled = true;
        _open = Math.Clamp(_from + delta.X, 0, RailWidth + NamesWidth);
        var rail = Math.Min(_open, RailWidth);
        var names = Math.Clamp(_open - RailWidth, 0, NamesWidth);
        MenuRail.RenderTransform = new TranslateTransform(rail * 64 / RailWidth - 64, 0);
        MenuPanel.RenderTransform = new TranslateTransform(names - NamesWidth, 0);
        MenuScrim.Opacity = names / NamesWidth;
    }
    private void SwipeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_swipePointer != e.Pointer) return;
        _swipePointer = null;
        if (!_dragging) return;
        e.Handled = true; e.Pointer.Capture(null);
        Settle(e.GetPosition(this).X < _swipeStart.X);
    }
    // Leftwards: closed. Rightwards: closed below half the rail, the rail below a third of the names, else both. It
    // slides there from where it is.
    private void Settle(bool leftwards = false)
    {
        _dragging = false;
        var open = !leftwards && _open >= RailWidth / 2;
        var expanded = open && _open >= RailWidth + NamesWidth / 3;
        foreach (var part in new Visual[] { MenuRail, MenuPanel, MenuScrim }) part.ClearValue(Visual.TransitionsProperty);
        MenuRail.ClearValue(Visual.RenderTransformProperty);
        MenuPanel.ClearValue(Visual.RenderTransformProperty);
        MenuScrim.ClearValue(Visual.OpacityProperty);
        _model.IsMenuOpen = open;
        _model.IsMenuExpanded = expanded;
        _model.MenuDragging = false;
    }
    private static bool OwnGesture(object? source) => source is Visual visual && visual.GetSelfAndVisualAncestors().Any(v =>
        v is Slider or TextBox or VolumeDial || v is StyledElement { Classes: var classes } && (classes.Contains("ownswipe") || classes.Contains("grip")));
    private void SystemBack(object? sender, RoutedEventArgs e) { if (_model.GoBack()) e.Handled = true; }
    // The menus show the page, never set it on their own: Browse is not among them (OneWay selection).
    private void PagePicked(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems is not [string page]) return;
        // Browse from the menu starts at its providers.
        if (page == "Browse") _model.Browser.ShowSources();
        _model.SelectedPage = page;
        // Settings → App: a page picked closes the menu.
        if (_model.CloseMenuOnPick) _model.IsMenuOpen = false;
    }
    // On the queue already, its button brings the playing track back to the middle, as opening the queue does.
    private void QueueTapped(object? sender, RoutedEventArgs e) { if (_model.IsQueue) QueuePage.ScrollToCurrent(); }
    private void ClearScrimTapped(object? sender, TappedEventArgs e) => _model.Playback.IsConfirmingClear = false;
    private void SaveScrimTapped(object? sender, TappedEventArgs e) => _model.Playback.IsSavingQueue = false;
    private void MenuScrimTapped(object? sender, TappedEventArgs e) => _model.IsMenuExpanded = false;
    private void SheetScrimTapped(object? sender, Avalonia.Input.TappedEventArgs e) => _model.Home.CloseSheet();
    private void DeleteSheetScrimTapped(object? sender, Avalonia.Input.TappedEventArgs e) => _model.CloseDeleteSheet();
}
