using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Multiroom.App;

public partial class HomeView : UserControl
{
    // A long press opens the sheet, and its release would click the cover too.
    private bool _held;

    public HomeView()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, (_, _) => _held = false, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private HomeViewModel? Home => (DataContext as ShellViewModel)?.Home;

    private void OpenItem(object? sender, RoutedEventArgs e)
    {
        if (_held) { _held = false; return; }
        if (Home is { } home && sender is Button { Tag: HomeItem item })
        {
            if (item.Items.Node is not null) home.OpenCommand.Execute(item);
            else home.OpenSheetCommand.Execute(item);
        }
    }

    // The shade is drawn first and the shelf opened after that frame, so it shows while the covers lay out.
    private void SeeAll(object? sender, RoutedEventArgs e)
    {
        if (Home is not { } home || sender is not Button { Tag: HomeShelf shelf }) return;
        ShelfLoading.IsVisible = true;
        void Open()
        {
            home.SeeAllCommand.Execute(shelf);
            Dispatcher.UIThread.Post(() => ShelfLoading.IsVisible = false, DispatcherPriority.Input);
        }
        if (TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(Open, DispatcherPriority.Input));
        else Open();
    }

    // A long press on the Tracks or Albums tab opens the sheet for all of them.
    private void RequestTabActions(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Button { DataContext: ShelfTab tab } || Home is not { OpenShelf: { } shelf } home || shelf.WholeKind(tab.Kind) is not { } whole) return;
        e.Handled = true;
        home.OpenSheetCommand.Execute(whole);
    }

    private void RequestActions(object? sender, ContextRequestedEventArgs e)
    {
        e.Handled = true; _held = true;
        if (sender is Button { Tag: HomeItem item }) Home?.OpenSheetCommand.Execute(item);
    }
}
