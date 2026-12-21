using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Multiroom.App;

public partial class ClientDetailView : UserControl
{
    public ClientDetailView() => InitializeComponent();

    // A tap beside a popup cancels it.
    private void SshScrimTapped(object? sender, Avalonia.Input.TappedEventArgs e) => (DataContext as ClientDetailViewModel)?.CancelSshCommand.Execute(null);
    private void CountryScrimTapped(object? sender, Avalonia.Input.TappedEventArgs e) => (DataContext as ClientDetailViewModel)?.CloseCountriesCommand.Execute(null);

    // The room's picture from a file the system's picker gives (JPEG, PNG, GIF or WebP, as the server takes).
    private async void PickPicture(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ClientDetailViewModel model || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("ClientDetail.RoomPicture"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Loc.T("ClientDetail.Pictures")) { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.gif", "*.webp"], MimeTypes = ["image/jpeg", "image/png", "image/gif", "image/webp"] }],
        });
        if (files is not [var file]) return;
        var type = Path.GetExtension(file.Name).ToLowerInvariant() switch { ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp", _ => "image/jpeg" };
        try
        {
            await using var stream = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            await model.SetPictureAsync(buffer.ToArray(), type);
        }
        catch (IOException) { }
    }
}
