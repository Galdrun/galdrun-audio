using Avalonia.Controls;
namespace Multiroom.App;
public partial class ProvidersView : UserControl
{
    public ProvidersView()
    {
        InitializeComponent();
        // A sign-in page (TIDAL's) opens in the system's browser.
        ProvidersViewModel? model = null;
        void Open(Uri url) { if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher) _ = launcher.LaunchUriAsync(url); }
        DataContextChanged += (_, _) =>
        {
            if (model is not null) model.OpenUrl -= Open;
            model = DataContext as ProvidersViewModel;
            if (model is not null) model.OpenUrl += Open;
        };
    }
}
