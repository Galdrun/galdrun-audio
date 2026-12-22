using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class TimedPlaysTests
{
    private const string Plays = """[{"id":7,"definition":{"name":"Morning","enabled":true,"rooms":["kitchen-1"],"playlist":11,"volume":0.4,"repeat":"all","fadeInSeconds":3,"fadeOutSeconds":3,"blocks":[{"day":"monday","start":420,"end":480},{"day":"tuesday","start":420,"end":480},{"day":"wednesday","start":420,"end":480},{"day":"saturday","start":540,"end":600}]},"run":{"zone":"zone-1"}}]""";

    private static (TimedPlaysViewModel Model, List<string> Sent, MultiroomClient Api) Model()
    {
        var sent = new List<string>();
        var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Get)
                return FakeHttp.Json(path.EndsWith("/timed-plays", StringComparison.Ordinal) ? Plays
                    : path.EndsWith("/playlists", StringComparison.Ordinal) ? """[{"id":11,"name":"Wake up","position":0,"created":"2026-01-01T00:00:00Z","count":3}]""" : "[]");
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            sent.Add($"{r.Method} {path} {body}".Trim());
            return FakeHttp.Json(Plays[1..^1]);
        }));
        var rooms = new[] { new RoomView("kitchen-1", new RoomDesired(), Name: "Kitchen"), new RoomView("bath-1", new RoomDesired(), Name: "Bath") };
        var model = new TimedPlaysViewModel(a => a(api, CancellationToken.None), () => rooms) { SendDelay = TimeSpan.Zero };
        return (model, sent, api);
    }

    [Fact]
    public async Task The_list_says_what_where_and_when_and_a_time_added_saves_the_whole_timed_play()
    {
        var (model, sent, api) = Model(); using var _ = api;
        await model.LoadAsync();
        var row = Assert.Single(model.Rows);
        Assert.Equal("Wake up · 1 room", row.Summary);
        Assert.True(row.Running);
        var days = System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat;
        Assert.Equal($"{days.GetAbbreviatedDayName(DayOfWeek.Monday)}–{days.GetAbbreviatedDayName(DayOfWeek.Wednesday)} 07:00–08:00 · {days.GetAbbreviatedDayName(DayOfWeek.Saturday)} 09:00–10:00", row.Week);

        model.OpenPlayCommand.Execute(row);
        Assert.True(model.IsOpen); Assert.Equal("Morning", model.PageHeading);
        Assert.Equal(["Bath", "Kitchen"], model.Rooms.Select(r => r.Name));
        Assert.True(model.Rooms.Single(r => r.Client == "kitchen-1").IsOn);
        Assert.Empty(sent);

        // Monday's + opens a new time an hour after the day's last; nothing goes until OK.
        model.AddBlockCommand.Execute(model.Days[0]);
        Assert.True(model.BlockDialog); Assert.True(model.IsNewBlock);
        Assert.Equal(("08:00", "09:00"), (model.FromText, model.ToText));
        Assert.True(model.Hours[8].Selected); Assert.True(model.Minutes[0].Selected);
        Assert.Empty(sent);
        // To picked, its hour and minute set from the grids.
        model.EditEndCommand.Execute(null);
        Assert.True(model.Hours[9].Selected);
        model.PickHourCommand.Execute(model.Hours[10]); model.PickMinuteCommand.Execute(model.Minutes[6]);
        Assert.Equal("10:30", model.ToText);
        model.SaveBlockCommand.Execute(null);
        Assert.False(model.BlockDialog);
        Assert.Equal(["07:00–08:00", "08:00–10:30"], model.Days[0].Blocks.Select(b => b.Text));
        var put = Assert.Single(sent);
        Assert.StartsWith("PUT /api/v1/timed-plays/7 ", put);
        Assert.Contains("\"rooms\":[\"kitchen-1\"]", put);
        Assert.Contains("\"playlist\":11", put);
        Assert.Contains("{\"day\":\"monday\",\"start\":480,\"end\":630", put);

        // A time that would overlap another of its day cannot be kept; Cancel leaves the time as it was.
        sent.Clear();
        model.PickBlockCommand.Execute(model.Days[0].Blocks[1]);
        Assert.False(model.IsNewBlock);
        model.PickHourCommand.Execute(model.Hours[7]);
        Assert.False(model.BlockValid); Assert.NotEmpty(model.BlockNote);
        model.CancelBlockCommand.Execute(null);
        Assert.Empty(sent); Assert.Equal("08:00–10:30", model.Days[0].Blocks[1].Text);
        // To at 00:00 is midnight.
        model.PickBlockCommand.Execute(model.Days[0].Blocks[1]);
        model.PickHourCommand.Execute(model.Hours[23]);
        model.EditEndCommand.Execute(null); model.PickHourCommand.Execute(model.Hours[0]); model.PickMinuteCommand.Execute(model.Minutes[0]);
        Assert.True(model.BlockValid);
        model.SaveBlockCommand.Execute(null);
        Assert.Contains("\"start\":1380,\"end\":1440", sent[^1]);
        // Removed from its popup.
        model.PickBlockCommand.Execute(model.Days[0].Blocks[1]);
        model.RemoveBlockCommand.Execute(null);
        Assert.Single(model.Days[0].Blocks);

        // Back closes a popup first, then the timed play.
        model.PickBlockCommand.Execute(model.Days[0].Blocks[0]);
        Assert.True(model.Back()); Assert.False(model.BlockDialog); Assert.True(model.IsOpen);
        Assert.True(model.Back()); Assert.False(model.IsOpen);
    }

    [Fact]
    public async Task A_time_is_copied_to_the_days_picked_except_where_it_overlaps()
    {
        var (model, sent, api) = Model(); using var _ = api;
        await model.LoadAsync();
        model.OpenPlayCommand.Execute(model.Rows[0]);
        model.AskCopyCommand.Execute(model.Days[0].Blocks[0]); // Monday 07:00–08:00
        Assert.True(model.CopyDialog);
        Assert.DoesNotContain(model.CopyDays, d => d.Day == DayOfWeek.Monday);
        model.CopyPickCommand.Execute("all");
        Assert.All(model.CopyDays, d => Assert.True(d.IsOn));
        model.CopyPickCommand.Execute("weekdays");
        Assert.Equal([DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], model.CopyDays.Where(d => d.IsOn).Select(d => d.Day));
        model.CopyCommand.Execute(null);
        Assert.False(model.CopyDialog);
        // Tuesday and Wednesday have it already (it would overlap): left out and named.
        Assert.Equal(["07:00–08:00"], model.Days[3].Blocks.Select(b => b.Text));
        Assert.Equal(["07:00–08:00"], model.Days[4].Blocks.Select(b => b.Text));
        Assert.Single(model.Days[1].Blocks);
        Assert.Contains("Tuesday, Wednesday", model.BlockNote);
        var put = Assert.Single(sent);
        Assert.Contains("{\"day\":\"thursday\",\"start\":420,\"end\":480", put);
        Assert.Contains("{\"day\":\"friday\",\"start\":420,\"end\":480", put);
    }

    [Fact]
    public async Task A_timed_play_is_deleted_after_a_second_tap()
    {
        var (model, sent, api) = Model(); using var _ = api;
        await model.LoadAsync();
        model.OpenPlayCommand.Execute(model.Rows[0]);
        await model.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(sent); Assert.StartsWith("Sure?", model.DeleteLabel);
        await model.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("DELETE /api/v1/timed-plays/7", Assert.Single(sent));
        Assert.False(model.IsOpen); Assert.True(model.IsEmpty);
    }

    [Fact]
    public async Task A_held_row_offers_its_delete_which_deletes_at_once()
    {
        var (model, sent, api) = Model(); using var _ = api;
        await model.LoadAsync();
        Func<Task>? delete = null; string? title = null;
        model.AskDelete = (name, _, action) => { title = name; delete = action; };
        model.HoldRow(model.Rows[0]);
        Assert.Equal(model.Rows[0].Name, title);
        Assert.Empty(sent);
        await delete!();
        Assert.Equal("DELETE /api/v1/timed-plays/7", Assert.Single(sent));
        Assert.True(model.IsEmpty);
    }
}
