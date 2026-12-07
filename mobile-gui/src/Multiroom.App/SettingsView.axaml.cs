using Avalonia.Controls;
namespace Multiroom.App;
public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();
    // A tap beside the default model's popup closes it.
    private void ModelScrimTapped(object? sender, Avalonia.Input.TappedEventArgs e) =>
        (DataContext as SettingsViewModel)?.Shell.ProviderSettings.CloseModelsCommand.Execute(null);
}
