using Multiroom.Server.Abstractions;
using Multiroom.Server.Library;

namespace Multiroom.Server.Tests;

// Users in the library's stores (phase 36): what a database from before
// them holds is the household's, and a user's rows are read with it.
public sealed class UserTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly LibraryDatabase _database;

    public UserTests() => _database = new LibraryDatabase(Path.Combine(_dir.Path, "library.db"));

    public void Dispose() => _dir.Dispose();

    // The schema as the last server before users left it, with one like, one
    // favourite and one play.
    private void CreateAtSchema(int version, string rows)
    {
        using var connection = _database.Open();
        var assembly = typeof(LibraryDatabase).Assembly;
        var sql = string.Concat(assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("migrations/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Where(n => int.Parse(n["migrations/".Length..][..4], System.Globalization.CultureInfo.InvariantCulture) <= version)
            .Select(n =>
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(n)!);
                return reader.ReadToEnd() + "\n";
            }));
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = OFF;\n" + sql + $$"""
            CREATE TABLE schema_version (version INTEGER NOT NULL);
            INSERT INTO schema_version VALUES ({{version}});
            {{rows}}
            """;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void A_database_from_before_users_opens_with_every_mark_and_play_the_households()
    {
        CreateAtSchema(17, """
            INSERT INTO liked (kind, provider_id, provider_item_id, snapshot, added)
                VALUES ('track', 'fake', 't1', '{"providerId":"fake","providerItemId":"t1","title":"One"}', 1);
            INSERT INTO liked (kind, provider_id, provider_item_id, snapshot, added)
                VALUES ('album', 'fake', 'a1', '{"providerId":"fake","providerItemId":"a1","title":"Album"}', 2);
            INSERT INTO favorite (kind, provider_id, provider_item_id, title, added) VALUES ('track', 'fake', 't1', 'One', 1);
            INSERT INTO play_history (zone, provider_id, provider_item_id, snapshot, played)
                VALUES ('living', 'fake', 't1', '{"providerId":"fake","providerItemId":"t1","title":"One"}', 1);
            """);

        Assert.True(_database.Migrate().IsSuccess);

        var likes = new LikeStore(_database);
        var like = Assert.Single(likes.Likes(LikeKind.Track).Value);
        Assert.Equal(("One", ""), (like.Track!.Title, like.User));
        // Phase 37: the album like is asked once whether it is a book.
        var album = Assert.Single(likes.UncheckedAlbums().Value);
        Assert.False(likes.Checked(album.Id, null).Value);
        Assert.Empty(likes.UncheckedAlbums().Value);
        Assert.Equal("Album", Assert.Single(likes.Likes(LikeKind.Album).Value).Album!.Title);
        Assert.Equal("", Assert.Single(new PlaylistStore(_database).Favorites().Value).User);
        Assert.Equal("", Assert.Single(new PlayHistoryStore(_database).Page(null, 0, 10).Value.Items).User);
    }

    [Fact]
    public void A_play_is_recorded_as_its_users_and_a_removed_users_as_the_households()
    {
        Assert.True(_database.Migrate().IsSuccess);
        var users = new UserStore(_database);
        var history = new PlayHistoryStore(_database);
        Assert.True(users.Add("Alice").IsSuccess);
        var track = new Track("fake", "t1", "One");

        Assert.Equal("Alice", history.Record("living", track, DateTimeOffset.UtcNow, "alice").Value.User);
        Assert.Equal("", history.Record("living", track, DateTimeOffset.UtcNow, "Bob").Value.User);
        Assert.Equal(1, history.Page(null, 0, 10, "Alice").Value.Items.Count(p => p.User == "Alice"));
        Assert.Equal(2, history.Page(null, 0, 10, UserStore.Everyone).Value.Total);

        Assert.True(users.Remove("Alice").Value);
        Assert.All(history.Page(null, 0, 10).Value.Items, p => Assert.Equal("", p.User));
        Assert.Equal(LibraryError.InvalidArgument, history.Page(null, 0, 10, "Alice").Failure.Code);
    }

    [Fact]
    public void Imported_plays_are_older_than_every_play_and_added_once()
    {
        Assert.True(_database.Migrate().IsSuccess);
        var history = new PlayHistoryStore(_database);
        static Track Song(string id) => new("fake", id, id);
        string[] Titles() => [.. history.Page(null, 0, 10).Value.Items.Select(p => ((Track)p.Item).Title)];

        // Into an empty history, twice, the second time with more.
        Assert.Equal(2, history.Import([Song("a"), Song("b"), Song("a")]).Value);
        Assert.Equal(1, history.Import([Song("a"), Song("b"), Song("c")]).Value);
        history.Record("living", Song("own"), DateTimeOffset.UtcNow);
        Assert.Equal(1, history.Import([Song("own"), Song("d")]).Value);
        Assert.Equal(["own", "a", "b", "c", "d"], Titles());
        var oldest = history.Page(null, 4, 1).Value.Items[0];
        Assert.Equal(("", DateTimeOffset.UnixEpoch, ""), (oldest.Zone, oldest.Played, oldest.User));

        // Cleared, then imported: a new play is still the newest.
        history.Clear(null);
        Assert.Equal(2, history.Import([Song("a"), Song("b")]).Value);
        history.Record("living", Song("own"), DateTimeOffset.UtcNow);
        Assert.Equal(["own", "a", "b"], Titles());

        Assert.Equal(LibraryError.InvalidArgument, history.Import([]).Failure.Code);
        Assert.Equal(LibraryError.InvalidArgument, history.Import([Song("x"), Song("")]).Failure.Code);
        Assert.Equal(["own", "a", "b"], Titles());
    }

    [Fact]
    public void The_history_holds_every_kind_and_answers_it_as_it_was()
    {
        Assert.True(_database.Migrate().IsSuccess);
        var history = new PlayHistoryStore(_database);
        // Alike in their ids: the kind tells them apart.
        MediaItem[] items =
        [
            new Track("fake", "1", "Song"), new Album("fake", "1", "Album", "Band"), new RadioStation("fake", "1", "Radio"),
            new PlaylistRef(1, "Mine"), new MediaNode("fake", "1", "Folder"),
        ];
        Assert.Equal(5, history.Import(items).Value);
        Assert.Equal(0, history.Import(items).Value);
        Assert.Equal(items, history.Page(null, 0, 10).Value.Items.Select(p => p.Item));
        Assert.Equal(new Track("fake", "1", "Song"), Assert.Single(history.RecentTracks(10).Value));
        Assert.Equal(LibraryError.InvalidArgument, history.Import([new Artist("fake", "1", "Band")]).Failure.Code);
    }

    [Fact]
    public void An_import_only_fills_what_room_the_history_has()
    {
        Assert.True(_database.Migrate().IsSuccess);
        var history = new PlayHistoryStore(_database);
        Track[] many = [.. Enumerable.Range(0, PlayHistoryStore.MaxRows + 5).Select(i => new Track("fake", $"t{i}", $"T{i}"))];
        Assert.Equal(PlayHistoryStore.MaxRows, history.Import(many).Value);
        history.Record("living", new Track("fake", "own", "Own"), DateTimeOffset.UtcNow);
        var page = history.Page(null, 0, 2).Value;
        Assert.Equal((PlayHistoryStore.MaxRows, "Own", "T0"), (page.Total, ((Track)page.Items[0].Item).Title, ((Track)page.Items[1].Item).Title));
        Assert.Equal(0, history.Import([new Track("fake", "late", "Late")]).Value);
    }

    [Fact]
    public void Plays_are_deleted_one_by_one_or_by_zone_and_by_whose_own_they_are()
    {
        Assert.True(_database.Migrate().IsSuccess);
        Assert.True(new UserStore(_database).Add("Alice").IsSuccess);
        var history = new PlayHistoryStore(_database);
        var track = new Track("fake", "t1", "One");
        var first = history.Record("living", track, DateTimeOffset.UtcNow).Value;
        history.Record("kitchen", track, DateTimeOffset.UtcNow);
        history.Record("living", track, DateTimeOffset.UtcNow, "Alice");
        history.Record("kitchen", track, DateTimeOffset.UtcNow, "Alice");

        Assert.True(history.Delete(first.Id).Value);
        Assert.Equal(LibraryError.NotFound, history.Delete(first.Id).Failure.Code);
        // Alice's own, not the household's she sees with them.
        Assert.Equal(1, history.Clear("living", "Alice").Value);
        Assert.Equal(0, history.Clear("living", "Alice").Value);
        Assert.Equal(1, history.Clear(null).Value);
        Assert.Equal(LibraryError.InvalidArgument, history.Clear(null, "Bob").Failure.Code);
        Assert.Equal("kitchen", Assert.Single(history.Page(null, 0, 10, UserStore.Everyone).Value.Items).Zone);
        Assert.Equal(1, history.Clear(null, UserStore.Everyone).Value);
    }
}
