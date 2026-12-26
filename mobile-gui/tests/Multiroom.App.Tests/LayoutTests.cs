using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Multiroom.App.Api;

[assembly: AvaloniaTestApplication(typeof(Multiroom.App.Tests.TestApp))]

namespace Multiroom.App.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class LayoutTests
{
    [AvaloniaFact]
    public async Task Errors_show_as_a_toast_that_never_moves_the_page_and_hides_by_itself()
    {
        var view = new MainView(loadPreferences: false);
        var model = (ShellViewModel)view.DataContext!;
        model.ErrorShown = TimeSpan.FromMilliseconds(50); model.BusyDelay = TimeSpan.Zero;
        var window = new Window { Width = 390, Height = 844, Content = view };
        try
        {
            window.Show(); model.SelectedPage = "Home"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var home = Assert.Single(view.GetVisualDescendants().OfType<HomeView>());
            var top = home.TranslatePoint(new Point(), view)!.Value.Y;
            // A quick request shows nothing; one taking a moment pulses a dot after the title without moving the page.
            var dot = view.FindControl<Avalonia.Controls.Shapes.Ellipse>("BusyDot")!;
            model.BusyDelay = TimeSpan.FromMilliseconds(40);
            model.IsBusy = true; Dispatcher.UIThread.RunJobs(); Assert.False(dot.IsVisible);
            model.IsBusy = false; await Task.Delay(80); Dispatcher.UIThread.RunJobs(); Assert.False(dot.IsVisible);
            model.IsBusy = true;
            for (var i = 0; i < 100 && !dot.IsVisible; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(dot.IsVisible);
            model.IsBusy = false; Dispatcher.UIThread.RunJobs(); Assert.False(dot.IsVisible);
            model.BusyDelay = TimeSpan.Zero;
            model.IsBusy = true; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var progress = view.FindControl<Avalonia.Controls.Shapes.Ellipse>("BusyDot")!;
            Assert.True(progress.IsEffectivelyVisible); Assert.False(progress.IsHitTestVisible);
            Assert.Equal(top, home.TranslatePoint(new Point(), view)!.Value.Y);
            model.Error = "The server could not complete the request.";
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            model.IsBusy = false; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var toast = view.FindControl<Border>("ErrorToast")!;
            Assert.True(model.ShowError); Assert.Contains("shown", toast.Classes); Assert.False(toast.IsHitTestVisible);
            Assert.Equal(model.Error, view.FindControl<TextBlock>("ErrorText")!.Text);
            Assert.Equal(top, home.TranslatePoint(new Point(), view)!.Value.Y);
            for (var i = 0; i < 100 && model.ShowError; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.False(model.ShowError); Assert.DoesNotContain("shown", toast.Classes);
            Assert.NotEmpty(model.Error);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Queue_actions_are_header_icons_and_edit_swaps_them()
    {
        var view = new MainView(loadPreferences: false);
        var window = new Window { Width = 390, Height = 844, Content = view };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var model = (ShellViewModel)view.DataContext!;
            model.Playback.Apply(PlaybackTests.Snapshot());
            Button Icon(string name) => view.FindControl<Button>(name)!;
            Assert.False(Icon("EditQueueButton").IsEffectivelyVisible); // Only on the queue.
            model.SelectedPage = "Queue"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            foreach (var name in new[] { "ClearQueueButton", "SaveQueueButton", "EditQueueButton" }) Assert.True(Icon(name).IsEffectivelyVisible, name);
            Assert.False(Icon("DoneEditingButton").IsEffectivelyVisible);
            // The icons leave the header's title in view on a phone.
            var title = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Queue" && t.IsEffectivelyVisible);
            Assert.True(title.Bounds.Width > 30);
            Icon("EditQueueButton").Command!.Execute(null); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.True(model.Playback.IsEditing);
            foreach (var name in new[] { "DeleteMarkedButton", "MarkAllButton", "DoneEditingButton" }) Assert.True(Icon(name).IsEffectivelyVisible, name);
            Assert.False(Icon("EditQueueButton").IsEffectivelyVisible); Assert.False(Icon("AutoFillButton").IsEffectivelyVisible);
            Assert.False(Icon("DeleteMarkedButton").IsEnabled); // Nothing marked yet.
            Assert.True(model.GoBack()); Assert.False(model.Playback.IsEditing); Assert.Equal("Queue", model.SelectedPage);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_servers_page_keeps_the_menu_once_connected()
    {
        var view = new MainView(loadPreferences: false);
        var window = new Window { Width = 390, Height = 844, Content = view };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var model = (ShellViewModel)view.DataContext!;
            model.SelectedPage = "Servers"; Dispatcher.UIThread.RunJobs();
            Assert.True(model.IsSetup); // Not connected: the plain chrome.
            model.HasSession = true; model.IsMenuOpen = true; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.False(model.IsSetup); Assert.True(view.FindControl<Button>("HamburgerButton")!.IsEffectivelyVisible);
            Assert.True(view.FindControl<Border>("MenuRail")!.IsEffectivelyVisible);
            Assert.Equal(56, view.FindControl<Grid>("ChooserHost")!.Bounds.X, 0.5);
            Assert.False(view.FindControl<Grid>("BodyHost")!.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Volume_keys_step_the_zones_volume_and_say_so()
    {
        var model = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        Assert.False(model.StepZoneVolume(1)); // No zone: the phone's own volume.
        model.Playback.Apply(PlaybackTests.Snapshot() with { Zones = [.. PlaybackTests.Snapshot().Zones.Select(z => z with { Desired = new(Volume: 0.5) })] });
        Assert.True(model.StepZoneVolume(0)); Assert.Equal(50, model.Playback.ZoneVolume);
        Assert.True(model.StepZoneVolume(1));
        Assert.True(model.ShowNotice); Assert.EndsWith("52%", model.Notice, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Back_returns_to_the_previous_page_until_home()
    {
        var model = (ShellViewModel)new MainView(loadPreferences: false).DataContext!;
        foreach (var page in new[] { "Home", "Queue", "Clients", "Now Playing" }) model.SelectedPage = page;
        Assert.True(model.GoBack()); Assert.Equal("Clients", model.SelectedPage);
        model.SelectedPage = "Queue"; // opening a page on the way back returns to it
        Assert.True(model.GoBack()); Assert.Equal("Home", model.SelectedPage);
        Assert.False(model.GoBack()); // Home: the system's back leaves the app
    }

    [AvaloniaTheory]
    [InlineData(390, 844)] [InlineData(900, 850)] [InlineData(1440, 950)]
    public void Collection_room_and_diagnostics_pages_render_at_all_shell_sizes(int width, int height)
    {
        var view = new MainView(loadPreferences: false);
        var window = new Window { Width = width, Height = height, Content = view };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var model = (ShellViewModel)view.DataContext!;
            model.Playback.Apply(PlaybackTests.Snapshot());
            model.Clients.Apply(new([], [ClientsTests.Room()]));
            model.Collections.Recommendations = [new(new("fourth", "t:1", "Recommended song"), 1, [new("library", 1, "same artist")])];
            foreach (var page in new[] { "Playlists", "My stations", "Favourites", "Recommendations", "Clients" })
            {
                model.SelectedPage = page; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                var content = view.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible).ToArray();
                Assert.Contains(content.OfType<TextBlock>(), t => t.Text == page);
                if (page == "Playlists") Assert.Single(content.OfType<PlaylistsView>());
                if (page == "My stations") Assert.Single(content.OfType<StationsView>());
                if (page is "Favourites" or "Recommendations")
                {
                    var collection = Assert.Single(content.OfType<CollectionsView>());
                    Assert.True(collection.Bounds.Height > 200);
                    Assert.Contains(content.OfType<BrowseList>(), l => l.Bounds.Height > 100);
                    // A recommendation is a row (a tap gives its play choices).
                    if (page == "Recommendations")
                        Assert.Contains(content, c => c.DataContext is MediaRow { Title: "Recommended song" } && c.Parent is VirtualListPanel);
                }
                if (page == "Clients") Assert.Contains(content.OfType<TextBlock>(), t => t.Text == "not bit-perfect");
            }
            // The shell has no padding; every page keeps 16 px from the window's sides itself (16 from the navigation when shown).
            // Now Playing does inside, so its cover can run edge to edge (NowPlayingTests). The queue runs to the right
            // edge, where its scrollbar is, its rows keeping their own space there.
            var pages = view.FindControl<Grid>("Pages")!;
            var left = width < 700 ? 16 : view.FindControl<ListBox>("Navigation")!.TranslatePoint(new Point(view.FindControl<ListBox>("Navigation")!.Bounds.Width + 4 + 16, 0), window)!.Value.X;
            foreach (var page in new[] { "Home", "Queue", "Playlists", "Clients", "Updates" })
            {
                model.SelectedPage = page; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                // The queue's sheet fills its clipping host and keeps the page's space inside (16 px at the left); it
                // stays shown while it slides back up.
                var queue = view.FindControl<QueueView>("QueuePage")!;
                Control shown = page == "Queue" ? queue : pages.Children.Single(c => c.IsVisible && c.Name != "QueueHost");
                // Home and Playlists keep their 16 px inside, so their lists run to the right edge, where their scroll bars are.
                var inside = page is "Home" or "Playlists" ? 16 : 0;
                Assert.Equal(left - inside, shown.TranslatePoint(new Point(), window)!.Value.X, 0.5);
                var side = view.FindControl<Border>("SideQueue")!;
                var right = side.IsVisible ? side.TranslatePoint(new Point(), window)!.Value.X - 20 : window.Bounds.Width - (page == "Queue" ? 0 : 16);
                Assert.Equal(right + inside, shown.TranslatePoint(new Point(shown.Bounds.Width, 0), window)!.Value.X, 0.5);
                if (page == "Playlists")
                {
                    var list = view.GetVisualDescendants().OfType<PlaylistList>().Single();
                    Assert.Equal(right + 16, list.TranslatePoint(new Point(list.Bounds.Width, 0), window)!.Value.X, 0.5);
                    Assert.True(list.Rows.TranslatePoint(new Point(list.Rows.Bounds.Width, 0), window)!.Value.X <= right + 0.5);
                    Assert.True(list.Rows.Bounds.Width <= 760);
                }
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Phone_browser_keeps_content_space_with_album_header_and_filter_options()
    {
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((_, _) => Task.FromResult(BrowserTests.Reply(
            new BrowsePage([new("local", "album:1", "Album")], BrowserTests.Empty,
                Node: new("local", "albums", "Albums", Playable: true), Sorts: ["title"], Filterable: true, Letters: [new("A", 0)])))));
        var browser = BrowserTests.Browser(api); await browser.OpenProviderAsync(BrowserTests.Provider());
        var control = new BrowserView { DataContext = browser };
        // Available content height in the compact shell, after navigation and mini-player.
        var window = new Window { Width = 358, Height = 450, Content = control };
        try
        {
            window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.True(browser.IsCompact); Assert.False(browser.OptionsExpanded);
            Assert.True(control.FindControl<BrowseList>("MediaList")!.Bounds.Height > 100,
                string.Join("; ", ((Grid)control.Content!).Children.Select(c => $"{c.GetType().Name}: {c.Bounds}, visible={c.IsVisible}")));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Library_updates_show_as_a_header_icon_until_the_indexer_is_done()
    {
        var view = new MainView(loadPreferences: false);
        var window = new Window { Width = 390, Height = 844, Content = view };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var model = (ShellViewModel)view.DataContext!; model.SelectedPage = "Home"; var info = view.FindControl<Button>("InfoButton")!;
            // The first status is the starting point; a rescan finding nothing new shows nothing.
            model.LibraryProgress(new(Scanned: 100, Indexed: 40, Failed: 1, QueueDepth: 0, Passes: 3));
            model.LibraryProgress(new(200, 40, 1, 0, 4));
            Assert.False(info.IsVisible);
            // New music: the icon, its text and no button; nothing in the pages.
            model.LibraryProgress(new(210, 45, 1, 0, 4)); window.UpdateLayout();
            Assert.True(info.IsEffectivelyVisible); Assert.Equal(ShellViewModel.LibraryUpdating, model.Info); Assert.Equal("", model.Browser.Notice);
            Assert.IsType<TextBlock>(((Flyout)info.Flyout!).Content);
            // Still scanning, or a pass ended with folders waiting: it stays.
            model.LibraryProgress(new(220, 50, 1, 0, 4)); model.LibraryProgress(new(230, 50, 1, 1, 5));
            Assert.True(model.HasInfo);
            // The pass after that ends with nothing waiting: the icon goes (and Home is read again).
            model.LibraryProgress(new(240, 50, 1, 0, 6));
            Assert.False(model.HasInfo); Assert.False(info.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Artist_page_looks_like_an_album_page_with_rows()
    {
        var artist = new BrowseNode("tidal", "artist:5", "Aurora", "artist:5", BrowseKind.Artist, Playable: true);
        var page = new BrowsePage([], BrowserTests.Empty, Node: artist, Sections:
        [
            new("Top tracks", [], BrowserTests.Empty with { Tracks = [new Track("tidal", "track:1", "One", "Aurora")] }),
            // Covers in a list page; rows on the artist's page.
            new("Albums", [new("tidal", "album:1", "Days", "album:1", BrowseKind.Album, "Aurora", Playable: true)], BrowserTests.Empty, Layout: BrowseLayout.Grid),
        ]);
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((_, _) => Task.FromResult(BrowserTests.Reply(page))));
        var browser = BrowserTests.Browser(api); await browser.OpenNodeAsync(new NodeReference("tidal", "artist:5"), "Aurora");
        var control = new BrowserView { DataContext = browser };
        var window = new Window { Width = 390, Height = 800, Content = control };
        try
        {
            window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.True(control.FindControl<BrowseList>("ArtistPage")!.IsEffectivelyVisible);
            Assert.False(control.FindControl<BrowseList>("AlbumPage")!.IsEffectivelyVisible);
            Assert.False(control.FindControl<BrowseList>("MediaList")!.IsEffectivelyVisible);
            var cover = control.FindControl<Grid>("ArtistHeader")!;
            Assert.Equal(control.Bounds.Width, cover.Bounds.Width, 1); Assert.Equal(cover.Bounds.Width, cover.Bounds.Height, 1);
            Assert.Equal(default, control.FindControl<ArtworkView>("ArtistCover")!.CornerRadius);
            Assert.True(control.FindControl<Button>("ArtistPlay")!.IsEffectivelyVisible);
            // The albums, each as a row; the top tracks are left out.
            var shown = control.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Classes.Contains("section")).Select(t => t.Text ?? "").ToArray();
            Assert.Equal(["Albums"], shown);
            var rows = control.FindControl<BrowseList>("ArtistPage")!.Rows.Children.Where(r => r.IsVisible).ToArray();
            Assert.Contains(rows, r => r.DataContext is MediaRow { Title: "Days", IsRow: true });
            Assert.DoesNotContain(rows, r => r.DataContext is MediaRow { Title: "One" });
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Album_cover_fills_the_width_with_centred_marks_and_no_back_button()
    {
        var node = new BrowseNode("local", "album:7", "Days", "album:days", BrowseKind.Album, "Aurora", Playable: true);
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(r.Method == HttpMethod.Get
            ? BrowserTests.Reply(new BrowsePage([], new([new Track("local", "track:1", "One")], [], [], []), Node: node, Total: 1))
            : BrowserTests.Reply(new[] { new ItemStatus(LikeKind.Album, "local", "album:7", false, false) }))));
        var browser = BrowserTests.Browser(api); await browser.OpenNodeAsync(new NodeReference("local", "album:7"), "Days");
        var control = new BrowserView { DataContext = browser };
        var window = new Window { Width = 390, Height = 800, Content = control };
        try
        {
            window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.True(browser.CanMarkAlbum);
            var cover = control.FindControl<Grid>("AlbumHeader")!;
            // Outside the shell's phone layout (here: no shell) it fills the page up to 480, centred.
            Assert.Equal(control.Bounds.Width, cover.Bounds.Width, 1); Assert.Equal(cover.Bounds.Width, cover.Bounds.Height, 1);
            window.Width = 900; window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Equal(480, cover.Bounds.Width, 1);
            Assert.Equal((control.Bounds.Width - 480) / 2, cover.TranslatePoint(new Point(), control)!.Value.X, 1);
            window.Width = 390; window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.DoesNotContain(control.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible &&
                (Equals(b.Content, "Back") || Avalonia.Automation.AutomationProperties.GetName(b) == "Back"));
            Assert.Equal(default, control.FindControl<ArtworkView>("AlbumCover")!.CornerRadius); // square, at any width
            // Each visible icon's drawn shape sits in the middle of its button.
            foreach (var name in new[] { "AlbumFavorite", "AlbumPlay", "AlbumLike" })
            {
                var button = control.FindControl<Button>(name)!;
                var path = button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First(p => p.IsEffectivelyVisible);
                var drawn = path.RenderedGeometry!.Bounds.Center;
                var at = path.TranslatePoint(drawn, button)!.Value;
                var tolerance = name == "AlbumPlay" ? 1.1 : 0.5; // the triangle sits 1 px right, to look centred
                Assert.Equal(button.Bounds.Width / 2, at.X, tolerance: tolerance); Assert.Equal(button.Bounds.Height / 2, at.Y, tolerance: 0.5);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(390, 844, true)] [InlineData(900, 850, false)] [InlineData(1440, 950, false)]
    public void Shell_resizes_navigation_and_keeps_player_visible(int width, int height, bool compact)
    {
        var view = new MainView(loadPreferences: false); var window = new Window { Width = width, Height = height, Content = view };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var model = (ShellViewModel)view.DataContext!; model.Playback.Apply(PlaybackTests.Snapshot());
            model.SelectedPage = "Queue"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(compact, model.IsCompact);
            // A sub-page (the queue) has the back arrow instead of the hamburger.
            Assert.True(view.FindControl<Button>("BackButton")!.IsVisible); Assert.False(view.FindControl<Button>("HamburgerButton")!.IsVisible);
            Assert.Equal(!compact, view.FindControl<ListBox>("Navigation")!.IsVisible);
            Assert.True(view.FindControl<Grid>("ContentArea")!.Bounds.Height > 200);
            Assert.True(model.Playback.HasZone);
            foreach (var child in view.GetVisualDescendants().OfType<QueueView>().Where(c => c.IsEffectivelyVisible))
                Assert.True(child.Bounds.Height > 150);
            // A top page has the hamburger.
            model.SelectedPage = "Updates"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var hamburger = view.FindControl<Button>("HamburgerButton")!;
            Assert.True(hamburger.IsVisible); Assert.False(view.FindControl<Button>("BackButton")!.IsVisible);
            var menu = hamburger.TranslatePoint(new Point(24, 24), window)!.Value;
            window.MouseDown(menu, MouseButton.Left); window.MouseUp(menu, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            // A rail of icons at the left beneath the header; the page moves aside by its width and stays usable.
            Assert.True(model.IsMenuOpen); Assert.False(model.IsMenuExpanded);
            var rail = view.FindControl<Border>("MenuRail")!;
            Assert.True(rail.IsEffectivelyVisible); Assert.Equal(56, rail.Bounds.Width); Assert.Equal(0, rail.Bounds.X);
            // The page is laid out narrower, not moved off the right edge.
            var body = view.FindControl<Grid>("BodyHost")!;
            Assert.Equal(56, body.Bounds.X, 0.5); Assert.Equal(window.Bounds.Width, body.Bounds.Right, 0.5);
            Assert.False(view.FindControl<Border>("MenuScrim")!.IsHitTestVisible);
            Assert.False(view.FindControl<Border>("MenuPanel")!.IsEnabled); // Its names wait under the rail.
            var railPicker = view.FindControl<ListBox>("RailPicker")!;
            Assert.Equal(model.MenuPages.Count, railPicker.GetRealizedContainers().Count());
            // Unfolded (a swipe on it), the pages' names come out over the page beside the icons.
            model.ExpandMenuCommand.Execute(null); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.True(model.IsMenuExpanded);
            // The names slide out beside the rail, row beside row.
            var drawer = view.FindControl<Border>("MenuPanel")!;
            Assert.Equal(224, drawer.Bounds.Width); Assert.True(drawer.IsEffectivelyVisible);
            Assert.Equal(56, view.FindControl<Border>("MenuNamesHost")!.Bounds.X, 0.5); // Beside the rail (both may still be sliding).
            Assert.True(view.FindControl<Border>("MenuScrim")!.IsHitTestVisible);
            var picker = view.FindControl<ListBox>("PagePicker")!;
            Assert.Equal(["Home", "Browse", "Playlists", "My stations", "Clients", "Timed plays", "Assistant", "Providers", "Updates", "Servers", "Settings"], picker.Items.OfType<string>());
            // Every entry is realized at once (a virtualizing panel once showed only Home until scrolled), its name centred in its row.
            Assert.Equal(11, picker.GetRealizedContainers().Count());
            var entry = (ListBoxItem)picker.ContainerFromIndex(4)!;
            var name = entry.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Clients");
            var middle = name.TranslatePoint(new Point(0, name.Bounds.Height / 2), entry)!.Value.Y;
            Assert.InRange(middle, entry.Bounds.Height / 2 - 1, entry.Bounds.Height / 2 + 1);
            // Back folds it back to the rail.
            Assert.True(model.GoBack()); Assert.True(model.IsMenuOpen); Assert.False(model.IsMenuExpanded);
            // Back leaves the rail open (it stays from page to page); the hamburger closes it.
            Assert.True(model.IsMenuOpen); model.ToggleMenuCommand.Execute(null); Assert.False(model.IsMenuOpen);
            Assert.DoesNotContain("shifted", view.FindControl<Grid>("BodyHost")!.Classes);
            // A page picked closes the menu (Settings → App, on by default).
            model.IsMenuOpen = true; model.IsMenuExpanded = true; Dispatcher.UIThread.RunJobs();
            picker.SelectedItem = "Clients"; Dispatcher.UIThread.RunJobs();
            Assert.Equal("Clients", model.SelectedPage); Assert.False(model.IsMenuOpen);
            // Off: the rail stays, the names fold away.
            model.CloseMenuOnPick = false;
            model.IsMenuOpen = true; model.IsMenuExpanded = true; Dispatcher.UIThread.RunJobs();
            picker.SelectedItem = "Updates"; Dispatcher.UIThread.RunJobs();
            Assert.Equal("Updates", model.SelectedPage); Assert.True(model.IsMenuOpen); Assert.False(model.IsMenuExpanded);
            Assert.True(view.FindControl<Border>("MenuRail")!.IsVisible);
            // A page not in the menu (Search) leaves the menus unselected; Browse is the menu's own.
            model.SelectedPage = "Search"; Dispatcher.UIThread.RunJobs();
            Assert.Equal("Search", model.SelectedPage); Assert.Null(picker.SelectedItem);
            model.SelectedPage = "Browse"; Dispatcher.UIThread.RunJobs();
            Assert.Equal("Browse", picker.SelectedItem);
            // No Now Playing icon in the top bar.
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible
                && Avalonia.Automation.AutomationProperties.GetName(b) == "Now Playing");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Another_section_opens_at_its_top()
    {
        BrowsePage Section(string id) => new(Enumerable.Range(0, 60).Select(i => new BrowseNode("qobuz", $"{id}:{i}", $"Album {i}", Kind: BrowseKind.Album, Playable: true)).ToArray(),
            BrowserTests.Empty, Node: new BrowseNode("qobuz", id, id, Kind: BrowseKind.Section), Total: 60);
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(BrowserTests.Reply(
            Section(r.RequestUri!.Query.Contains("node=popular", StringComparison.Ordinal) ? "popular" : "new")))));
        var model = BrowserTests.Browser(api);
        var browser = new BrowserView { DataContext = model }; var window = new Window { Width = 460, Height = 800, Content = browser };
        try
        {
            window.Show();
            await model.OpenNodeAsync(new NodeReference("qobuz", "new"), "New releases"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var page = browser.FindControl<BrowseList>("SectionPage")!.Scroll;
            page.Offset = new Vector(0, 2000); window.UpdateLayout();
            Assert.True(page.Offset.Y > 0);
            await model.OpenNodeAsync(new NodeReference("qobuz", "popular"), "Most streamed"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, page.Offset.Y);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Grid_sections_are_rendered_and_large_pages_are_virtualized()
    {
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((_, _) => Task.FromResult(BrowserTests.Reply(
            new BrowsePage(Enumerable.Range(0, 1000).Select(i => new BrowseNode("fourth", $"album:{i}", $"Album {i}", Kind: BrowseKind.Album, Playable: true)).ToArray(),
                BrowserTests.Empty, Layout: BrowseLayout.Grid)))));
        var model = BrowserTests.Browser(api); await model.OpenProviderAsync(BrowserTests.Provider());
        var browser = new BrowserView { DataContext = model }; var window = new Window { Width = 900, Height = 800, Content = browser };
        try
        {
            window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1000, model.Items.Count);
            var list = browser.FindControl<BrowseList>("MediaList")!;
            Assert.True(list.Rows.Columns > 1);
            var realized = list.Rows.Children.Count(row => row.IsVisible);
            Assert.InRange(realized, 1, 60);
            Assert.Contains(browser.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Album 0");
        }
        finally { window.Close(); }
    }
}
