using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Galdrun.Migration;

public sealed partial class MainWindow : Window
{
    private static readonly FilePickerFileType Json = new("Raumfeld export") { Patterns = ["*.json"] };
    private readonly MainViewModel _model = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _model;
        Opened += (_, _) => _model.ConnectCommand.Execute(null);
        // A playlist is added whole: not to be cut off in the middle.
        Closing += (_, e) => e.Cancel = _model.Copying;
        Closed += (_, _) => _model.Stop();
    }

    private async void OpenFile(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [Json] });
        if (picked is [var file])
            await _model.OpenAsync(file.Name, file.OpenReadAsync);
    }

    private async void SaveFile(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "raumfeld-export.json", DefaultExtension = "json", FileTypeChoices = [Json],
        });
        if (file is not null)
            await _model.SaveAsync(file.Name, file.OpenWriteAsync);
    }
}
