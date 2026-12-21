using System.Net;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class StationsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (MultiroomClient Api, List<string> Sent) Server()
    {
        var sent = new List<string>();
        var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var path = r.RequestUri!.AbsolutePath["/api/v1/".Length..];
            if (r.Method != HttpMethod.Get)
            {
                sent.Add($"{r.Method} {Uri.UnescapeDataString(path)} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}".Trim());
                return path == "stations/import" ? FakeHttp.Json("""[{"providerId":"webradio","providerItemId":"station:5","name":"A"}]""") : FakeHttp.Json("{}");
            }
            return path switch
            {
                "stations" => FakeHttp.Json("""
                    [{"station":{"kind":"station","providerId":"webradio","providerItemId":"station:1","name":"FIP","genre":"Eclectic","homepage":"https://fip.fr/"},"streamUrl":"https://icecast.radiofrance.fr/fip-midfi.mp3"},
                     {"station":{"kind":"station","providerId":"webradio","providerItemId":"station:2","name":"Jazz Radio"},"folder":7}]
                    """),
                "station-folders" => FakeHttp.Json("""[{"id":7,"name":"Jazz"}]"""),
                _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
            };
        }));
        return (api, sent);
    }

    // Folders first, then stations; a folder opens in place, a tapped station its page, a long press its play sheet,
    // and back climbs out.
    [Fact]
    public async Task Folders_and_stations_open_in_place_and_back_climbs_out()
    {
        var (api, _) = Server();
        using var _api = api;
        var stations = new StationsViewModel(a => a(api, Ct));
        await stations.LoadAsync();
        Assert.Equal([("Jazz", true), ("FIP", false)], stations.Rows.Select(r => (r.Name, r.IsFolder)));

        stations.OpenRowCommand.Execute(stations.Rows[0]);
        Assert.Equal("Jazz", stations.Heading);
        HomeItem? sheet = null;
        stations.PlayRequested += item => sheet = item;
        Assert.True(stations.PlayRow(Assert.Single(stations.Rows)));
        Assert.False(stations.IsOpen); Assert.Equal("station:2", sheet?.Items.Station?.ProviderItemId);
        sheet = null;
        stations.OpenRowCommand.Execute(Assert.Single(stations.Rows));
        Assert.True(stations.IsOpen); Assert.Equal("Jazz Radio", stations.Heading); Assert.Equal("Jazz", stations.OpenDetail);
        stations.PlayCommand.Execute(null);
        Assert.Equal("station:2", sheet?.Items.Station?.ProviderItemId);
        Assert.True(stations.Back()); Assert.Equal("Jazz", stations.Heading);
        Assert.True(stations.Back()); Assert.Equal(StationsViewModel.Title, stations.Heading);
        Assert.False(stations.Back());
    }

    // The stream URL is shown; saving sends only what changed.
    [Fact]
    public async Task Save_sends_only_the_changed_fields()
    {
        var (api, sent) = Server();
        using var _api = api;
        var stations = new StationsViewModel(a => a(api, Ct));
        await stations.LoadAsync();
        stations.OpenRowCommand.Execute(stations.Rows.Single(r => r.Name == "FIP"));
        Assert.Equal(("FIP", "Eclectic", "https://fip.fr/", "https://icecast.radiofrance.fr/fip-midfi.mp3"),
            (stations.EditName, stations.EditGenre, stations.EditHomepage, stations.EditStreamUrl));

        await stations.SaveCommand.ExecuteAsync(null);
        Assert.Empty(sent);
        stations.EditGenre = "";
        stations.EditStreamUrl = " https://icecast.radiofrance.fr/fip-hifi.aac ";
        await stations.SaveCommand.ExecuteAsync(null);
        Assert.Equal("""PATCH stations/station:1 {"streamUrl":"https://icecast.radiofrance.fr/fip-hifi.aac","genre":""}""", Assert.Single(sent));
    }

    // A station added or imported goes into the folder shown.
    [Fact]
    public async Task Added_and_imported_stations_go_into_the_folder_shown()
    {
        var (api, sent) = Server();
        using var _api = api;
        var stations = new StationsViewModel(a => a(api, Ct));
        await stations.LoadAsync();
        stations.OpenRowCommand.Execute(stations.Rows[0]);

        stations.AskStationCommand.Execute(null);
        (stations.NewName, stations.NewStreamUrl) = ("Radio Swiss Jazz", "https://stream.srg-ssr.ch/rsj/mp3_128.m3u");
        await stations.AddStationCommand.ExecuteAsync(null);
        Assert.False(stations.StationDialog);

        stations.AskImportCommand.Execute(null);
        stations.ImportText = "#EXTM3U\n#EXTINF:-1,A\nhttp://a/stream\n";
        await stations.ImportCommand.ExecuteAsync(null);
        Assert.False(stations.ImportDialog);

        Assert.Equal(
        [
            """POST stations {"name":"Radio Swiss Jazz","streamUrl":"https://stream.srg-ssr.ch/rsj/mp3_128.m3u","folder":7}""",
            """POST stations/import {"playlist":"#EXTM3U\n#EXTINF:-1,A\nhttp://a/stream\n","folder":7}""",
        ], sent);
    }
}
