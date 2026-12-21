using Avalonia.Controls;

namespace Multiroom.App;

public partial class BrowserView : UserControl
{
    public BrowserView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => { if (DataContext is BrowserViewModel model) model.SetWidth(Bounds.Width); };
        foreach (var list in Pages)
        {
            list.ItemTapped += Tap;
            list.ItemHeld += item => item is MediaRow row && Model is { } model && model.RequestActions(row);
        }
        // A whole list reads the parts it shows; a list without a total reads on near its end.
        MediaList.Realized += index => Model?.Show(index);
        MediaList.NearEnd += More;
        SectionPage.NearEnd += More;
        DataContextChanged += (_, _) =>
        {
            if (_model is { } old) old.PropertyChanged -= ModelChanged;
            _model = DataContext as BrowserViewModel;
            if (_model is { } now) { now.PropertyChanged += ModelChanged; now.ScrollOffset = () => PageOf(now).Scroll.Offset.Y; }
        };
    }

    private BrowseList[] Pages => [MediaList, AlbumPage, ArtistPage, SectionPage];
    // The page a model shows (from its state: the pages' visibility follows it only by binding).
    private BrowseList PageOf(BrowserViewModel model) =>
        model.IsAlbum ? AlbumPage : model.IsArtist ? ArtistPage : model.IsSectionList ? SectionPage : MediaList;
    private BrowserViewModel? Model => DataContext as BrowserViewModel;

    // A list, album or artist opens; a track or station gives its play choices; an album's track plays the album from it.
    private void Tap(object item)
    {
        if (Model is not { } model) return;
        if (item is AlbumTrack track) model.PlayTrackCommand.Execute(track);
        else if (item is MediaRow row) model.Tap(row);
    }

    private void More() { if (Model is { HasMore: true, IsLoading: false } model) model.MoreCommand.Execute(null); }

    // Another page opens at its top, not where the last one of its kind was left (not on a refresh or more rows);
    // back, a page returns to where its list was scrolled when it was left, once it has loaded (its rows not read yet
    // are read as they show).
    private BrowserViewModel? _model;
    private void ModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BrowserViewModel.IsOpening) || _model is not { } model) return;
        if (model.IsOpening) { foreach (var page in Pages) page.ScrollToTop(); return; }
        if (model.TakeRestoreOffset() is { } offset) PageOf(model).ScrollTo(offset);
    }
}
