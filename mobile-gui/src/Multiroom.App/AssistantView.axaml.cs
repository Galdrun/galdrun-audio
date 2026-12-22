using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Multiroom.App;

public partial class AssistantView : UserControl
{
    public AssistantView()
    {
        InitializeComponent();
        // The talk shows its newest line.
        AssistantViewModel? model = null;
        void Newest() => Dispatcher.UIThread.Post(() => TalkScroll.ScrollToEnd(), DispatcherPriority.Render);
        DataContextChanged += (_, _) =>
        {
            if (model is not null) model.Added -= Newest;
            model = DataContext as AssistantViewModel;
            if (model is not null) model.Added += Newest;
        };
        // Enter sends.
        AskBox.KeyDown += (_, e) => { if (e.Key == Key.Enter && model?.SendCommand.CanExecute(null) == true) { model.SendCommand.Execute(null); e.Handled = true; } };
        // A new press starts afresh: a hold that ended without a release on its row leaves no mark behind.
        AddHandler(PointerPressedEvent, (_, _) => _held = null, RoutingStrategies.Tunnel, handledEventsToo: true);
    }
    private AssistantViewModel? Model => DataContext as AssistantViewModel;

    // A chat tapped opens it; held (or right-clicked), its delete sheet, and its release is then no tap.
    private AssistantChat? _held;
    private void ChatHeld(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: AssistantChat chat }) return;
        e.Handled = true; _held = chat;
        Model?.HoldChat(chat);
    }
    private void ChatClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AssistantChat chat }) return;
        if (ReferenceEquals(_held, chat)) { _held = null; return; }
        Model?.OpenChatCommand.Execute(chat);
    }
}
