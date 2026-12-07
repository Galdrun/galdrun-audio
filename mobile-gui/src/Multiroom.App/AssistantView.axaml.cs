using Avalonia.Controls;
using Avalonia.Input;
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
    }
    private void ChatsScrimTapped(object? sender, TappedEventArgs e) => (DataContext as AssistantViewModel)?.CloseChatsCommand.Execute(null);
}
