using Microsoft.Extensions.Logging.Abstractions;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Providers.Qobuz;
using Multiroom.Server.Providers.Streaming;

namespace Multiroom.Server.Tests;

// The Qobuz provider against FakeQobuz: sign-in on Qobuz's page, the
// catalog normalized into the domain model, signed file URLs streamed through
// the provider's StreamWindow, and cover art. Nothing here touches the network.
public sealed class QobuzTests : IAsyncDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly List<QobuzProvider> _providers = [];
    private FakeQobuz? _qobuz;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Directory => Path.Combine(_dir.Path, "qobuz");

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers)
            provider.Dispose();
        if (_qobuz is not null)
            await _qobuz.DisposeAsync();
        _dir.Dispose();
    }

    [Fact]
    public async Task Sign_in_keeps_only_the_token_and_a_new_provider_reads_it()
    {
        var qobuz = await QobuzAsync();
        var provider = Provider();
        Assert.Equal(ProviderState.AuthRequired, (await provider.GetStatusAsync(Ct)).State);
        var refused = await provider.SearchAsync("miles", SearchKinds.All, 0, 10, Ct);
        Assert.Equal(ProviderError.Unavailable, refused.Failure.Code);

        // Qobuz's page, returning to the redirect with our state added.
        var start = provider.StartLogin(new Uri("http://house.test:4725/back?x=1")).Value;
        var query = System.Web.HttpUtility.ParseQueryString(start.AuthorizeUrl.Query);
        Assert.Equal(new Uri(qobuz.BaseUri, "signin/oauth").AbsoluteUri, start.AuthorizeUrl.GetLeftPart(UriPartial.Path));
        Assert.Equal(FakeQobuz.AppId, query["ext_app_id"]);
        var back = new Uri(query["redirect_url"]!);
        var state = System.Web.HttpUtility.ParseQueryString(back.Query)["state"]!;
        Assert.StartsWith("http://house.test:4725/back?x=1&state=", back.AbsoluteUri, StringComparison.Ordinal);

        // A wrong state is refused and uses the sign-in up.
        Assert.Equal(ProviderError.InvalidArgument, (await provider.CompleteLoginAsync("other", FakeQobuz.Code, Ct)).Failure.Code);
        Assert.Equal(ProviderError.InvalidArgument, (await provider.CompleteLoginAsync(state, FakeQobuz.Code, Ct)).Failure.Code);
        Assert.Empty(qobuz.Logins);

        state = System.Web.HttpUtility.ParseQueryString(new Uri(System.Web.HttpUtility.ParseQueryString(
            provider.StartLogin(new Uri("http://house.test/cb")).Value.AuthorizeUrl.Query)["redirect_url"]!).Query)["state"]!;
        var wrong = await provider.CompleteLoginAsync(state, "bad-code", Ct);
        Assert.Equal(ProviderError.InvalidArgument, wrong.Failure.Code);
        Assert.Contains("Invalid code", wrong.Failure.Detail, StringComparison.Ordinal);

        // A pasted code needs no state.
        var ready = await provider.CompleteLoginAsync(null, FakeQobuz.Code, Ct);
        Assert.Equal(ProviderState.Ready, ready.Value.State);
        Assert.StartsWith("user 4711 (DE, Studio), quality Lossless;", ready.Value.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(qobuz.Token!, ready.Value.Detail, StringComparison.Ordinal);
        Assert.Equal(FakeQobuz.PrivateKey, qobuz.Logins.Last()["private_key"]);
        var kept = await File.ReadAllTextAsync(Path.Combine(Directory, "token.json"), Ct);
        Assert.Contains(qobuz.Token!, kept, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeQobuz.Code, kept, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeQobuz.PrivateKey, kept, StringComparison.Ordinal);

        Assert.Equal(ProviderState.Ready, (await Provider().GetStatusAsync(Ct)).State);
    }

    [Theory]
    [InlineData("http://house.test/back?state=s&code_autorisation=ab%2Bc", "ab+c")]
    [InlineData("  sign-in-code ", "sign-in-code")]
    [InlineData("https://play.qobuz.com/discover", null)]
    [InlineData("two words", null)]
    [InlineData("", null)]
    public void A_pasted_address_or_code_gives_the_code(string text, string? code) =>
        Assert.Equal(code, QobuzProvider.CodeIn(text));

    [Fact]
    public async Task Without_the_private_key_no_sign_in_starts()
    {
        var qobuz = await QobuzAsync();
        using var provider = new QobuzProvider(new QobuzSettings(FakeQobuz.AppId, FakeQobuz.AppSecret, QobuzQuality.Lossless, 1024 * 1024),
            new StreamingSettings(TrackBuffer.Memory, StreamingSettings.DefaultWindowBytes, Path.Combine(_dir.Path, "streams")),
            Directory, NullLogger.Instance, qobuz.Endpoints);
        Assert.Contains("providers.qobuz.privateKey", provider.StartLogin(new Uri("http://house.test/")).Failure.Detail, StringComparison.Ordinal);
        Assert.Equal(ProviderError.InvalidArgument, (await provider.CompleteLoginAsync(null, FakeQobuz.Code, Ct)).Failure.Code);
    }

    [Fact]
    public async Task An_artists_albums_are_those_it_is_a_main_artist_of()
    {
        await SignedInAsync();
        var provider = Provider();
        var page = (await provider.BrowseAsync(new BrowseRequest("artist:55", 0, 10), Ct)).Value;
        var albums = Assert.Single(page.Sections!);
        Assert.Equal(["Kind of Blue", "Shared", "Uncredited"], albums.Nodes.Select(n => n.Title));
        Assert.Equal(3, albums.Total);

        var second = (await provider.BrowseAsync(new BrowseRequest("artist:55/albums", 1, 1), Ct)).Value;
        Assert.Equal(("Shared", 3), (Assert.Single(second.Nodes).Title, second.Total));
    }

    [Fact]
    public async Task A_refused_token_is_forgotten()
    {
        var qobuz = await SignedInAsync();
        var provider = Provider();
        qobuz.Revoke();
        var failed = await provider.SearchAsync("miles", SearchKinds.All, 0, 10, Ct);
        Assert.Equal(ProviderError.Unavailable, failed.Failure.Code);
        var status = await provider.GetStatusAsync(Ct);
        Assert.Equal(ProviderState.AuthRequired, status.State);
        Assert.StartsWith("Qobuz ended the sign-in", status.Detail, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Directory, "token.json")));
    }

    [Fact]
    public async Task Search_and_browse_answer_the_domain_model()
    {
        await SignedInAsync();
        var provider = Provider();

        var found = (await provider.SearchAsync("miles", SearchKinds.All, 0, 10, Ct)).Value;
        var track = Assert.Single(found.Tracks);
        Assert.Equal(("track:1001", "Track 1001", "Miles", "Kind of Blue"), (track.ProviderItemId, track.Title, track.Artist, track.Album));
        Assert.Equal(TimeSpan.FromMinutes(5), (await provider.GetTrackDurationAsync(track.ProviderItemId, Ct)).Value);
        Assert.Equal(new AudioFormat("FLAC", 96000, 24, 2), track.Format);
        Assert.Equal(new ArtworkRef("qobuz", FakeQobuz.Cover), track.Artwork);
        var album = Assert.Single(found.Albums);
        Assert.Equal(("album:a1", "Kind of Blue", "Miles", 1959), (album.ProviderItemId, album.Title, album.Artist, album.Year));
        Assert.Equal("artist:55", Assert.Single(found.Artists).ProviderItemId);
        var playlist = Assert.Single(found.Playlists);
        Assert.Equal(("playlist:77", true), (playlist.NodeId, playlist.Playable));
        Assert.Empty((await provider.SearchAsync("miles", SearchKinds.Stations, 0, 10, Ct)).Value.Tracks);

        var page = (await provider.BrowseAsync(new BrowseRequest("album:a1", 0, 2), Ct)).Value;
        Assert.Equal("Kind of Blue", page.Node!.Title);
        Assert.Equal(FakeQobuz.AlbumTracks, page.Total);
        Assert.Equal(["Track 1001", "Track 1002"], page.Items.Tracks.Select(t => t.Title));
        Assert.All(page.Items.Tracks, t => Assert.Equal("Kind of Blue", t.Album));

        var root = (await provider.BrowseAsync(new BrowseRequest(null), Ct)).Value;
        Assert.Contains(root.Nodes, n => n.NodeId == "collection");
        Assert.Equal(ProviderError.NotFound, (await provider.BrowseAsync(new BrowseRequest("album:../x"), Ct)).Failure.Code);
        Assert.Equal(ProviderError.InvalidArgument, (await provider.BrowseAsync(new BrowseRequest("collection", Sort: "name"), Ct)).Failure.Code);
    }

    [Fact]
    public async Task An_album_expands_page_by_page_and_leaves_out_what_does_not_stream()
    {
        await SignedInAsync();
        var provider = Provider();
        var expanded = (await provider.ExpandAsync("album:a1", 100, Ct)).Value;
        Assert.Equal(["track:1001", "track:1002"], expanded.Tracks.Select(t => t.ProviderItemId));
        Assert.Equal("track:1003", Assert.Single(expanded.Refused).Track.ProviderItemId);
        Assert.False(expanded.Truncated);
        Assert.True((await provider.ExpandAsync("album:a1", 1, Ct)).Value.Truncated);
        Assert.Single((await provider.ExpandAsync("collection/tracks", 100, Ct)).Value.Tracks);
        Assert.Equal(ProviderError.InvalidArgument, (await provider.ExpandAsync("artist:55", 100, Ct)).Failure.Code);
    }

    [Fact]
    public async Task A_track_streams_through_a_signed_file_url_and_a_preview_is_refused()
    {
        var qobuz = await SignedInAsync();
        var provider = Provider();
        var resolved = await provider.ResolveAsync(new Track("qobuz", "track:1001", "Track 1001"), Ct);
        Assert.True(resolved.IsSuccess, resolved.IsSuccess ? null : resolved.Failure.Detail);
        var stream = resolved.Value;
        Assert.Equal(FakeQobuz.TrackBytes.Length, stream.Length);
        Assert.Equal(new AudioFormat("FLAC", 44100, 16, 2), stream.Format);
        await using (var reader = stream.Open().Value)
        {
            using var copy = new MemoryStream();
            await reader.CopyToAsync(copy, Ct);
            Assert.Equal(FakeQobuz.TrackBytes, copy.ToArray());
        }
        stream.Release();
        var asked = Assert.Single(qobuz.FileUrls);
        Assert.Equal(("1001", "6", "stream"), (asked["track_id"], asked["format_id"], asked["intent"]));

        var preview = await provider.ResolveAsync(new Track("qobuz", "track:1002", "Track 1002"), Ct);
        Assert.Equal(ProviderError.Unavailable, preview.Failure.Code);
        Assert.Contains("preview", preview.Failure.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Artwork_is_fetched_once_from_the_image_server_and_other_paths_are_refused()
    {
        var qobuz = await SignedInAsync();
        var provider = Provider();
        var art = await provider.GetArtworkAsync(new ArtworkRef("qobuz", FakeQobuz.Cover), Ct);
        Assert.Equal("image/jpeg", art.Value.ContentType);
        Assert.True((await provider.GetArtworkAsync(new ArtworkRef("qobuz", FakeQobuz.Cover), Ct)).IsSuccess);
        Assert.Equal(1, qobuz.ImageFetches);
        foreach (var bad in (string[])["../secret.jpg", "https://evil.test/x.jpg", "covers//x.jpg", "covers/x.txt"])
            Assert.Equal(ProviderError.NotFound, (await provider.GetArtworkAsync(new ArtworkRef("qobuz", bad), Ct)).Failure.Code);
    }

    private async Task<FakeQobuz> QobuzAsync() => _qobuz ??= await FakeQobuz.StartAsync();

    private async Task<FakeQobuz> SignedInAsync()
    {
        var qobuz = await QobuzAsync();
        Assert.True((await Provider().CompleteLoginAsync(null, FakeQobuz.Code, Ct)).IsSuccess);
        return qobuz;
    }

    private QobuzProvider Provider()
    {
        var provider = new QobuzProvider(new QobuzSettings(FakeQobuz.AppId, FakeQobuz.AppSecret, QobuzQuality.Lossless, 1024 * 1024,
            FakeQobuz.PrivateKey),
            new StreamingSettings(TrackBuffer.Memory, StreamingSettings.DefaultWindowBytes, Path.Combine(_dir.Path, "streams")),
            Directory, NullLogger.Instance, _qobuz!.Endpoints);
        provider.Start();
        _providers.Add(provider);
        return provider;
    }
}
