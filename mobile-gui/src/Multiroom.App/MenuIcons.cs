using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Multiroom.App;

// The menu's icon for a page name (MainView's rail, drawer and side navigation), as a 24 x 24 stroke path. A new
// geometry each time: a geometry belongs to the thread that made it.
public static class MenuIcons
{
    // The web interface's settings icon (server-gui icons "setup").
    public const string Gear = "M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z M15 12a3 3 0 1 1-6 0a3 3 0 1 1 6 0z";
    // Talk to Galdrun: a microphone.
    public const string Microphone = "M 9,5 a 3,3 0 0,1 6,0 L 15,11 a 3,3 0 0,1 -6,0 Z M 5.5,11 a 6.5,6.5 0 0,0 13,0 M 12,17.5 L 12,21 M 9,21 L 15,21";
    public const string Expand = "M 5,12 L 19,12 M 13,6 L 19,12 L 13,18";
    public const string Collapse = "M 19,12 L 5,12 M 11,6 L 5,12 L 11,18";
    private static string PathOf(string? page) => page switch
    {
        "Home" => "M 3,11 L 12,4 L 21,11 M 5,9.5 L 5,20 L 19,20 L 19,9.5 M 10,20 L 10,14 L 14,14 L 14,20",
        "Clients" => "M 6,3 L 18,3 L 18,21 L 6,21 Z M 12,8 m -1.5,0 a 1.5,1.5 0 1,0 3,0 a 1.5,1.5 0 1,0 -3,0 M 12,15 m -3,0 a 3,3 0 1,0 6,0 a 3,3 0 1,0 -6,0",
        "Settings" => Gear,
        "Assistant" => Microphone,
        "Browse" => "M 12,21 a 9,9 0 1,1 0.01,0 M 15.5,8.5 L 13.5,13.5 L 8.5,15.5 L 10.5,10.5 Z",
        "Playlists" => "M 4,6 L 15,6 M 4,11 L 15,11 M 4,16 L 11,16 M 18,8 L 18,17 a 2,2 0 1,1 -2,-2 L 18,15",
        "My stations" => "M 3,9 L 21,9 L 21,20 L 3,20 Z M 6,9 L 17,3.5 M 12,14.5 A 2.5,2.5 0 1 0 7,14.5 A 2.5,2.5 0 1 0 12,14.5 M 15,13 L 18,13 M 15,16.5 L 18,16.5",
        "Timed plays" => "M 12,21 a 9,9 0 1,1 0.01,0 M 12,7 L 12,12 L 15.5,14",
        "Updates" => "M 20,12 a 8,8 0 1,1 -2.34,-5.66 M 20,4 L 20,8 L 16,8 M 12,8 L 12,14 M 9,11 L 12,14 L 15,11",
        "Providers" => "M 7,18 a 4,4 0 0,1 0,-8 a 6,6 0 0,1 11,1 a 3.5,3.5 0 0,1 0,7 Z M 10,14 L 14,14",
        "Servers" => "M 4,4 L 20,4 L 20,10 L 4,10 Z M 4,14 L 20,14 L 20,20 L 4,20 Z M 7.5,7 L 8,7 M 7.5,17 L 8,17",
        _ => "M 5,5 L 19,5 L 19,19 L 5,19 Z",
    };
    // The Updates entry carries a badge with the count of updates available.
    public static readonly IValueConverter IsUpdates = new FuncValueConverter<string?, bool>(page => page == "Updates");
    public static readonly IValueConverter ForPage = new FuncValueConverter<string?, Geometry>(page => Geometry.Parse(PathOf(page)));
}
