using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Multiroom.App;

// My stations. A tap opens a folder or a station's page, a long press a station's play sheet; a file picked for an
// import is read into the import's text.
public partial class StationsView : UserControl
{
    private static readonly FilePickerFileType Playlist = new(Loc.T("Stations.PlaylistFileType"))
    {
        Patterns = ["*.m3u", "*.m3u8", "*.pls"], MimeTypes = ["audio/x-mpegurl", "audio/mpegurl", "audio/x-scpls", "application/vnd.apple.mpegurl", "text/plain"],
    };

    public StationsView()
    {
        InitializeComponent();
        StationRows.ItemTapped += item => { if (item is StationRow row) Model?.OpenRowCommand.Execute(row); };
        StationRows.ItemHeld += item => item is StationRow row && Model?.PlayRow(row) == true;
    }
    private StationsViewModel? Model => DataContext as StationsViewModel;
    // A tap beside a popup closes it.
    private void StationScrimTapped(object? sender, TappedEventArgs e) => Model?.CancelStationCommand.Execute(null);
    private void ImportScrimTapped(object? sender, TappedEventArgs e) => Model?.CancelImportCommand.Execute(null);
    private void NameScrimTapped(object? sender, TappedEventArgs e) => Model?.CancelNameCommand.Execute(null);
    private void MoveScrimTapped(object? sender, TappedEventArgs e) => Model?.CancelMoveCommand.Execute(null);

    private async void ChooseImportFile(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } model || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Loc.T("Stations.PlaylistFileTitle"), AllowMultiple = false, FileTypeFilter = [Playlist, FilePickerFileTypes.All] });
        if (files is not [var file]) return;
        try
        {
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            model.ImportText = await reader.ReadToEndAsync();
        }
        catch (IOException ex) { model.ImportText = ""; await model.ReportError(Loc.T("Common.CouldNotReadFile", ex.Message)); }
    }
}
