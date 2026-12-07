using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Multiroom.App.Api;

namespace Multiroom.App;

public partial class QueueView : UserControl
{
    private const double DragThreshold = 6;
    private Control? _pressItem;
    // A row's grip drags it (RowReorder, shared with an open playlist).
    private readonly RowReorder _reorder;
    private IPointer? _pointer;
    private Point _pressPoint;
    // The press moved: its release is a swipe or a drag, not a tap.
    private bool _moved;

    public QueueView()
    {
        InitializeComponent();
        _reorder = new RowReorder(QueueList, QueueScroll, () => QueueList.Rows, QueueList.IndexOf);
        _reorder.Moved += (item, to) =>
        { if (item.DataContext is QueueRow row && DataContext is PlaybackViewModel model) model.MoveToCommand.Execute(new QueueRowMove(row, to)); };
        QueueList.AddHandler(PointerPressedEvent, Pressed, RoutingStrategies.Tunnel);
        QueueList.AddHandler(PointerMovedEvent, Moved, RoutingStrategies.Tunnel);
        QueueList.AddHandler(PointerReleasedEvent, Released, RoutingStrategies.Tunnel);
        QueueList.PointerCaptureLost += (_, _) => ResetDrag();
        QueueList.CreateRow = () => new QueueRowView(_model!);
        // A row given another item shows nothing of the last one: no delete slid in, no drag shift, and it is lit
        // as selected only for its own item.
        QueueList.RowRebound += row =>
        {
            if (!_reorder.IsDragging) row.ClearValue(RenderTransformProperty);
            MarkSelected(row); ShowMark(row);
        };
        QueueList.Tapped += RowTapped;
        // A fling still gliding ends when the list jumps to the playing track. The gesture event only bubbles and
        // the list's presenter scrolls on it first, so its next step is taken back here and the gesture ended.
        // A new touch starts afresh.
        QueueScroll.AddHandler(InputElement.ScrollGestureEvent, (_, e) =>
        { if (_stopGlide is { } at) { e.ShouldEndScrollGesture = true; QueueScroll.Offset = at; } }, RoutingStrategies.Bubble, handledEventsToo: true);
        QueueScroll.AddHandler(InputElement.ScrollGestureEndedEvent, (_, _) => _stopGlide = null, RoutingStrategies.Bubble, handledEventsToo: true);
        QueueScroll.AddHandler(PointerPressedEvent, (_, _) => _stopGlide = null, RoutingStrategies.Tunnel, handledEventsToo: true);
        DetachedFromVisualTree += (_, _) => ResetDrag();
        AttachedToVisualTree += (_, _) => PrefetchArtwork();
        DataContextChanged += (_, _) =>
        {
            if (_model is { } old) { old.Items.CollectionChanged -= ItemsChanged; old.PropertyChanged -= ModelChanged; old.MarksChanged -= ShowMarks; }
            _model = DataContext as PlaybackViewModel;
            if (_model is { } now) { now.Items.CollectionChanged += ItemsChanged; now.PropertyChanged += ModelChanged; now.MarksChanged += ShowMarks; }
            ShowEditing();
            PrefetchArtwork();
        };
    }

    // The queue's pictures are fetched ahead, from the playing track on, at the rows' size: scrolling then
    // finds them in memory. Once per batch of changes, after them.
    private const double RowArtwork = 44;
    private PlaybackViewModel? _model;
    private bool _prefetchQueued;
    private void ItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => PrefetchArtwork();
    private void ModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackViewModel.Artwork)) PrefetchArtwork();
        if (e.PropertyName == nameof(PlaybackViewModel.SelectedItem)) foreach (var row in QueueList.Children) MarkSelected(row);
        if (e.PropertyName == nameof(PlaybackViewModel.IsEditing)) ShowEditing();
    }
    // Edit shows each row's check box and grip (class editing on the list); a marked row is ticked.
    private void ShowEditing()
    {
        QueueList.Classes.Set("editing", _model?.IsEditing == true);
        ShowMarks();
    }
    private void ShowMarks() { foreach (var row in QueueList.Children) ShowMark(row); }
    private void ShowMark(Control row) =>
        row.Classes.Set("marked", _model?.IsEditing == true && row.DataContext is QueueRow item && _model.IsMarked(item));
    private void MarkSelected(Control row) =>
        row.Classes.Set("selected", row.DataContext is QueueRow item && ReferenceEquals(item, _model?.SelectedItem));
    private void PrefetchArtwork()
    {
        if (_prefetchQueued) return;
        _prefetchQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _prefetchQueued = false;
            if (_model is not { Artwork: { } cache } model || TopLevel.GetTopLevel(this) is not { } top) return;
            var rows = model.Items;
            var current = Math.Max(0, rows.ToList().FindIndex(row => row.IsCurrent));
            cache.Prefetch(rows.Skip(current).Concat(rows.Take(current)).Select(row => row.Artwork),
                ArtworkCache.SizeFor(RowArtwork * top.RenderScaling));
        }, DispatcherPriority.Input);
    }

    private static QueueRowView? ContainerOf(object? source) =>
        source is Visual visual ? visual.GetSelfAndVisualAncestors().OfType<QueueRowView>().FirstOrDefault() : null;
    private static bool OnGrip(object? source) =>
        source is Visual visual && visual.GetSelfAndVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("grip"));

    // While a fling may still glide after ScrollToCurrent: the offset it set.
    private Vector? _stopGlide;
    // The playing row in the middle of the list, or as near as the list's ends allow; a fling's glide stops.
    public void ScrollToCurrent()
    {
        if (DataContext is not PlaybackViewModel model || model.Items.FirstOrDefault(r => r.IsCurrent) is not { } row) return;
        var index = model.Items.IndexOf(row);
        QueueScroll.UpdateLayout();
        var height = QueueList.RowHeight;
        if (height <= 0) return;
        var top = Math.Max(0, index * height - (QueueScroll.Viewport.Height - height) / 2);
        QueueScroll.Offset = new Vector(QueueScroll.Offset.X, Math.Min(top, Math.Max(0, QueueScroll.Extent.Height - QueueScroll.Viewport.Height)));
        _stopGlide = QueueScroll.Offset;
        QueueScroll.UpdateLayout();
    }

    // A tap plays its row, or in Edit marks it; not one on the row's grip or buttons.
    private void RowTapped(object? sender, TappedEventArgs e)
    {
        if (_moved || OnGrip(e.Source) || e.Source is Visual visual && visual.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
        if (ContainerOf(e.Source)?.DataContext is not QueueRow row || DataContext is not PlaybackViewModel model) return;
        if (model.IsEditing) { model.ToggleMark(row); return; }
        model.SelectedItem = row; model.StartItemCommand.Execute(null);
    }

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        _pressItem = ContainerOf(e.Source);
        _pointer = e.Pointer;
        _pressPoint = e.GetPosition(QueueList);
        _moved = false;
        // Grabbing the grip starts a drag, never a selection, and the list must not scroll along with it.
        if (OnGrip(e.Source) && _pressItem is not null) _reorder.Press(_pressItem, e);
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (_pointer != e.Pointer || _pressItem is null) return;
        var delta = e.GetPosition(QueueList) - _pressPoint;
        if (Math.Abs(delta.X) >= DragThreshold || Math.Abs(delta.Y) >= DragThreshold) _moved = true;
        _reorder.Move(e);
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        _reorder.Release(e);
        _pressItem = null;
        _pointer = null;
    }


    private void ResetDrag() => _reorder.Reset();
}
