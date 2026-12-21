using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace Multiroom.App;

// The app's lists, each a MediaList of its own rows (ListRows.axaml).
internal static class ListRow
{
    public static Control Build(Control list, string key) => ((IDataTemplate)list.FindResource(key)!).Build(null)!;
}

// Browse's lists: a list page (rows, covers as many to a line as fit, headings between its parts), an album's or a
// section's tracks, an artist's sections.
public sealed class BrowseList : MediaList
{
    protected override string KindOf(object? item) => item switch
    {
        MediaRow { IsHeading: true } => "heading",
        MediaRow { IsCover: true } => "cover",
        AlbumTrack => "track",
        _ => "row",
    };
    protected override bool IsCell(object? item) => item is MediaRow { IsCover: true };
    protected override int ColumnsFor(double width) => Math.Clamp((int)(width / 190), 1, 5);
    protected override string? SortKeyOf(object? item) => item is MediaRow { IsHeading: false } row ? row.Title : null;
    protected override Control CreateRow(string kind) => ListRow.Build(this, kind switch
    {
        "heading" => "List.Heading", "cover" => "List.Cover", "track" => "List.Track", _ => "List.Row",
    });
}

// Search's results, in the order of their relevance.
public sealed class SearchList : MediaList
{
    protected override Control CreateRow(string kind) => ListRow.Build(this, "List.Result");
}

// Home's "See all": its covers, as many columns as fit (at least 100 wide, 14 apart), each scaled up to fill its column.
public sealed class CoverGrid : MediaList
{
    public const double Cover = 100, Gap = 14;
    protected override bool IsCell(object? item) => true;
    protected override int ColumnsFor(double width) => Math.Max(1, (int)((width + Gap) / (Cover + Gap)));
    protected override string? SortKeyOf(object? item) => (item as HomeItem)?.Title;
    // Home's own cover (HomeView's "Cover"), so a tap and a long press stay Home's.
    protected override Control CreateRow(string kind)
    {
        var cover = new ContentControl { ContentTemplate = (IDataTemplate)this.FindResource("Cover")! };
        var cell = new Viewbox { Stretch = Avalonia.Media.Stretch.Uniform, Margin = new Thickness(0, 0, Gap, 18),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, Child = cover };
        cell.DataContextChanged += (_, _) => cover.Content = cell.DataContext;
        return cell;
    }
}

// The Playlists page's folders and playlists, in the settings pages' style (PlaylistsView's "PlaylistRow").
public sealed class PlaylistList : MediaList
{
    protected override string? SortKeyOf(object? item) => (item as PlaylistRow)?.Name;
    protected override Control CreateRow(string kind) => ListRow.Build(this, "PlaylistRow");
}

// My stations' folders and stations, as the Playlists page's rows (StationsView's "StationRow").
public sealed class StationList : MediaList
{
    protected override string? SortKeyOf(object? item) => (item as StationRow)?.Name;
    protected override Control CreateRow(string kind) => ListRow.Build(this, "StationRow");
}
