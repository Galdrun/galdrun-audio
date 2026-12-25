using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
namespace Multiroom.App;
public partial class SettingsView : UserControl
{
    private static readonly FilePickerFileType Zip = new(Loc.T("Settings.BackupFileType")) { Patterns = ["*.zip"], MimeTypes = ["application/zip"] };

    public SettingsView() => InitializeComponent();
    // A tap beside the default model's popup closes it.
    private void ModelScrimTapped(object? sender, Avalonia.Input.TappedEventArgs e) =>
        (DataContext as SettingsViewModel)?.Shell.ProviderSettings.CloseModelsCommand.Execute(null);

    // Backup → Export: the zip made first, then saved where the system's picker says (nothing is left behind when
    // the server refuses).
    private async void ExportBackup(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel model || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage) return;
        if (await model.ExportBackupAsync() is { } zip)
            await SaveZipAsync(storage, zip, "Settings.SaveBackupTitle", "galdrun-backup", model.BackupSaved, note => model.BackupNote = note);
    }

    // Logging → Save diagnostics: as a backup.
    private async void ExportDiagnostics(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel model || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage) return;
        if (await model.ExportDiagnosticsAsync() is { } zip)
            await SaveZipAsync(storage, zip, "Settings.SaveDiagnosticsTitle", "galdrun-diagnostics", model.DiagnosticsSaved, note => model.DiagnosticsNote = note);
    }

    private static async Task SaveZipAsync(IStorageProvider storage, byte[] zip, string title, string name, Action<string> saved, Action<string> failed)
    {
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T(title), SuggestedFileName = $"{name}-{DateTime.Now:yyyyMMdd-HHmm}.zip", DefaultExtension = "zip",
            FileTypeChoices = [Zip], ShowOverwritePrompt = true,
        });
        if (file is null) return;
        try
        {
            await using (var stream = await file.OpenWriteAsync())
                await stream.WriteAsync(zip);
            saved(file.Name);
        }
        catch (IOException ex) { failed(Loc.T("Common.CouldNotSaveFile", ex.Message)); }
    }

    // Backup → Import: the file picked is read whole and shown to the server, which says what it holds.
    private async void PickBackup(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel model || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Loc.T("Settings.BackupFileTitle"), AllowMultiple = false, FileTypeFilter = [Zip] });
        if (files is not [var file]) return;
        byte[] zip;
        try
        {
            await using var stream = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            zip = buffer.ToArray();
        }
        catch (IOException ex) { model.BackupNote = Loc.T("Common.CouldNotReadFile", ex.Message); return; }
        await model.InspectBackupAsync(zip, file.Name);
    }
}
