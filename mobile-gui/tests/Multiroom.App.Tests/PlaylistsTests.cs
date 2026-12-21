using System.Net;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class PlaylistsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Folders first, then playlists, here; a folder opens in place and back leaves it; a track waiting from Browse goes
    // to the playlist tapped instead of opening it.
    [Fact]
    public async Task Folders_open_in_place_and_a_waiting_track_goes_to_the_playlist_tapped()
    {
        var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var path = r.RequestUri!.AbsolutePath["/api/v1/".Length..];
            if (r.Method != HttpMethod.Get) { sent.Add($"{r.Method} {path} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}".Trim()); return FakeHttp.Json("{}"); }
            return path switch
            {
                "playlists" => FakeHttp.Json("""[{"id":1,"name":"Road","position":0,"created":"2026-01-01T00:00:00Z","count":3},{"id":2,"name":"Jazz","position":1,"created":"2026-01-01T00:00:00Z","count":1,"folder":7}]"""),
                "playlist-folders" => FakeHttp.Json("""[{"id":7,"name":"Moods"}]"""),
                "playlists/2/entries" => FakeHttp.Json("""[{"id":9,"item":{"kind":"track","providerId":"local","providerItemId":"track:9","title":"So What","duration":"00:09:22"}}]"""),
                _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
            };
        }));
        var playlists = new PlaylistsViewModel(a => a(api, Ct));
        await playlists.LoadAsync();
        Assert.Equal([("Moods", true), ("Road", false)], playlists.Rows.Select(r => (r.Name, r.IsFolder)));
        // A long press gives a playlist's play sheet; a folder has none.
        HomeItem? sheet = null;
        playlists.PlayRequested += item => sheet = item;
        Assert.False(playlists.PlayRow(playlists.Rows[0]));
        Assert.True(playlists.PlayRow(playlists.Rows[1]));
        Assert.Equal(1, sheet?.Items.Playlist); Assert.False(playlists.IsOpen);


        await playlists.OpenRowCommand.ExecuteAsync(playlists.Rows[0]);
        Assert.Equal("Moods", playlists.Heading); Assert.Equal(["Jazz"], playlists.Rows.Select(r => r.Name));
        await playlists.OpenRowCommand.ExecuteAsync(playlists.Rows[0]);
        Assert.True(playlists.IsOpen); Assert.Equal("Jazz", playlists.Heading);
        Assert.Equal("9:22", Assert.Single(playlists.EntryRows).Length);
        Assert.True(playlists.Back()); Assert.Equal("Moods", playlists.Heading);
        Assert.True(playlists.Back()); Assert.Equal("Playlists", playlists.Heading);
        Assert.False(playlists.Back());

        playlists.PendingMedia = new MediaRow("So What", "Miles Davis", Track: new Track("local", "t:9", "So What"));
        await playlists.OpenRowCommand.ExecuteAsync(playlists.Rows.Single(r => r.Name == "Road"));
        Assert.False(playlists.IsOpen); Assert.Null(playlists.PendingMedia);
        Assert.StartsWith("POST playlists/1/entries", Assert.Single(sent));
    }
}
