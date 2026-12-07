using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Multiroom.App;

// The Playlists page. An open playlist's rows behave as the queue's (QueueView): a tap opens an entry's sheet, in
// Edit marks it; in Edit the grip drags a row, the others sliding aside to show where it lands.
public partial class PlaylistsView : UserControl
{
    private const double TapSlop = 6;
    private readonly RowReorder _reorder;
    private Point _pressPoint;
    private bool _moved;

    public PlaylistsView()
    {
        InitializeComponent();
        _reorder = new RowReorder(EntryRows, PageScroll, Rows, EntryRows.IndexFromContainer);
        _reorder.Moved += (item, to) => { if (item.DataContext is PlaylistEntryRow row) _ = Model?.MoveEntryAsync(row, to); };
        // Before the scroll viewer: the grip's press must start a drag, not a scroll.
        EntryRows.AddHandler(PointerPressedEvent, Pressed, RoutingStrategies.Tunnel);
        EntryRows.AddHandler(PointerMovedEvent, Moved, RoutingStrategies.Tunnel);
        EntryRows.AddHandler(PointerReleasedEvent, Released, RoutingStrategies.Tunnel);
        EntryRows.PointerCaptureLost += (_, _) => _reorder.Reset();
        EntryRows.Tapped += RowTapped;
        DetachedFromVisualTree += (_, _) => _reorder.Reset();
    }
    private PlaylistsViewModel? Model => DataContext as PlaylistsViewModel;
    // A tap beside a popup closes it.
    private void NameScrimTapped(object? sender, TappedEventArgs e) => Model?.CancelNameCommand.Execute(null);
    private void MoveScrimTapped(object? sender, TappedEventArgs e) => Model?.CancelMoveCommand.Execute(null);

    private ContentPresenter? ContainerOf(object? source) => source is Visual visual
        ? visual.GetSelfAndVisualAncestors().OfType<ContentPresenter>().FirstOrDefault(p => p.GetVisualParent() is Panel panel && panel.GetVisualParent() is ItemsPresenter)
        : null;
    private static bool OnGrip(object? source) =>
        source is Visual visual && visual.GetSelfAndVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("grip"));
    private IEnumerable<(Control Row, int Index)> Rows()
    {
        for (var i = 0; i < EntryRows.ItemCount; i++)
            if (EntryRows.ContainerFromIndex(i) is { } row) yield return (row, i);
    }

    // A tap opens an entry's sheet, or in Edit marks it; not one that moved or was on the grip.
    private void RowTapped(object? sender, TappedEventArgs e)
    {
        if (_moved || OnGrip(e.Source) || ContainerOf(e.Source)?.DataContext is not PlaylistEntryRow row || Model is not { } model) return;
        if (model.IsEditing) { row.Marked = !row.Marked; model.MarkChanged(); return; }
        model.OpenEntryCommand.Execute(row);
    }
    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        _pressPoint = e.GetPosition(EntryRows); _moved = false;
        if (Model?.IsEditing == true && OnGrip(e.Source) && ContainerOf(e.Source) is { } row) _reorder.Press(row, e);
    }
    private void Moved(object? sender, PointerEventArgs e)
    {
        var delta = e.GetPosition(EntryRows) - _pressPoint;
        if (Math.Abs(delta.X) >= TapSlop || Math.Abs(delta.Y) >= TapSlop) _moved = true;
        _reorder.Move(e);
    }
    private void Released(object? sender, PointerReleasedEventArgs e) => _reorder.Release(e);
}
