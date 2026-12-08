using System.Net;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class QueueEditTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static PlaybackSnapshot Three() => new([new("living", Queue: new("living", [
        new(1, new Track("local", "track:1", "First")), new(2, new Track("local", "track:2", "Second")), new(3, new Track("local", "track:3", "Third"))],
        RepeatMode.Off, false, QueueTransport.Playing, Current: 2))], []);

    private static (PlaybackViewModel Model, List<string> Sent, MultiroomClient Api) Model(Func<HttpRequestMessage, string, HttpResponseMessage>? answer = null)
    {
        var sent = new List<string>();
        var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            sent.Add($"{r.Method} {r.RequestUri!.AbsolutePath} {body}".Trim());
            return answer?.Invoke(r, body) ?? FakeHttp.Json("{}");
        }));
        var model = new PlaybackViewModel(action => action(api, Ct)); model.Apply(Three());
        return (model, sent, api);
    }

    [Fact]
    public async Task Clear_asks_first_and_keeps_the_playing_track()
    {
        var (model, sent, api) = Model(); using var _ = api;
        Assert.True(model.CanClear);
        model.AskClearCommand.Execute(null);
        Assert.True(model.IsConfirmingClear); Assert.Empty(sent);
        Assert.Equal("2 tracks will be removed from the queue. The playing track stays.", model.ClearQuestion);
        model.CancelClearCommand.Execute(null); Assert.False(model.IsConfirmingClear); Assert.Empty(sent);
        model.AskClearCommand.Execute(null);
        await model.ClearCommand.ExecuteAsync(null);
        Assert.False(model.IsConfirmingClear);
        Assert.Equal(["POST /api/v1/zones/living/queue/clear {\"keepCurrent\":true}"], sent);
    }

    [Fact]
    public async Task Clear_with_the_setting_removes_the_playing_track_too()
    {
        var (model, sent, api) = Model(); using var _ = api;
        model.ClearStopsPlaying = true;
        model.AskClearCommand.Execute(null);
        Assert.Equal("3 tracks will be removed from the queue. The music stops.", model.ClearQuestion);
        await model.ClearCommand.ExecuteAsync(null);
        Assert.Equal(["POST /api/v1/zones/living/queue/clear {\"keepCurrent\":false}"], sent);
    }

    [Fact]
    public async Task Save_names_the_playlist_and_offers_to_replace_one_in_use()
    {
        var taken = true;
        var (model, sent, api) = Model((r, body) => taken && !body.Contains("\"overwrite\":true", StringComparison.Ordinal)
            ? FakeHttp.Json("{\"error\":\"alreadyExists\",\"message\":\"exists\"}", HttpStatusCode.Conflict)
            : FakeHttp.Json("{\"playlist\":{\"id\":7,\"name\":\"Party\",\"position\":0,\"created\":\"2026-12-05T00:00:00Z\",\"count\":3},\"skipped\":0}"));
        using var _ = api;
        Playlist? saved = null; model.QueueSaved += p => saved = p;
        model.AskSaveCommand.Execute(null); Assert.True(model.IsSavingQueue);
        await model.SaveQueueCommand.ExecuteAsync(null);
        Assert.Empty(sent); Assert.Equal("Enter a name for the playlist.", model.SaveError);
        model.SaveName = " Party ";
        await model.SaveQueueCommand.ExecuteAsync(null);
        Assert.True(model.IsSavingQueue); Assert.True(model.CanReplacePlaylist);
        Assert.Equal("A playlist named \"Party\" already exists.", model.SaveError);
        await model.ReplacePlaylistCommand.ExecuteAsync(null);
        Assert.False(model.IsSavingQueue); Assert.Equal(7, saved?.Id);
        Assert.Equal(["POST /api/v1/zones/living/queue/save {\"name\":\"Party\",\"overwrite\":false}",
            "POST /api/v1/zones/living/queue/save {\"name\":\"Party\",\"overwrite\":true}"], sent);
    }

    [Fact]
    public async Task Edit_marks_rows_and_deletes_the_marked_ones()
    {
        var (model, sent, api) = Model(); using var _ = api;
        model.ToggleEditCommand.Execute(null);
        Assert.True(model.IsEditing); Assert.Equal("Done", model.EditLabel); Assert.False(model.HasMarked);
        model.ToggleMark(model.Items[0]); model.ToggleMark(model.Items[2]);
        Assert.Equal("Delete (2)", model.DeleteMarkedLabel); Assert.True(model.IsMarked(model.Items[2]));
        model.MarkAllCommand.Execute(null); Assert.Equal("None", model.MarkAllLabel);
        model.MarkAllCommand.Execute(null); Assert.False(model.HasMarked);
        model.ToggleMark(model.Items[0]); model.ToggleMark(model.Items[2]);
        await model.DeleteMarkedCommand.ExecuteAsync(null);
        Assert.Equal(["POST /api/v1/zones/living/queue/clear {\"items\":[1,3]}"], sent);
        Assert.False(model.HasMarked);
        // Leaving Edit forgets the marks.
        model.ToggleMark(model.Items[1]); model.ToggleEditCommand.Execute(null);
        Assert.False(model.IsEditing); Assert.False(model.HasMarked);
    }
}
