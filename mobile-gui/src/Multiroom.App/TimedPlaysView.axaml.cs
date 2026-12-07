using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Multiroom.App;

public partial class TimedPlaysView : UserControl
{
    public TimedPlaysView()
    {
        InitializeComponent();
        // A new press starts afresh: a hold that ended without a release on its chip leaves no mark behind.
        AddHandler(PointerPressedEvent, (_, _) => _held = null, RoutingStrategies.Tunnel, handledEventsToo: true);
    }
    private TimedPlaysViewModel? Model => DataContext as TimedPlaysViewModel;
    // A tap beside a popup cancels it.
    private void ScrimTapped(object? sender, TappedEventArgs e) => Model?.CancelBlockCommand.Execute(null);
    private void CopyScrimTapped(object? sender, TappedEventArgs e) => Model?.CancelCopyCommand.Execute(null);

    // A chip tapped opens its time; held, the copy popup, and its release is then no tap.
    private TimedBlock? _held;
    private void ChipHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState != HoldingState.Started || sender is not Control { DataContext: TimedBlock block }) return;
        _held = block;
        Model?.AskCopyCommand.Execute(block);
    }
    private void ChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: TimedBlock block }) return;
        if (ReferenceEquals(_held, block)) { _held = null; return; }
        Model?.PickBlockCommand.Execute(block);
    }
}
