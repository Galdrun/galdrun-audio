using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class AssistantTests
{
    // What is typed goes to the agent with the zone and the talk's id; its answer follows; a refusal is shown, not thrown.
    [Fact]
    public async Task A_typed_question_goes_to_the_agent_and_its_answer_is_shown()
    {
        var sent = new List<string>();
        var answers = new Queue<HttpResponseMessage>([FakeHttp.Json("""{"reply":"Playing jazz in the kitchen."}"""),
            FakeHttp.Json("""{"error":"unavailable","message":"No AI provider is set up."}""", System.Net.HttpStatusCode.ServiceUnavailable)]);
        using var api = new MultiroomClient("http://server/", handler: new FakeHttp((r, _) => { sent.Add(r.Content!.ReadAsStringAsync().Result); return Task.FromResult(answers.Dequeue()); }));
        var assistant = new AssistantViewModel(() => api, () => "kitchen");

        assistant.Input = "Play jazz";
        await assistant.SendCommand.ExecuteAsync(null);
        assistant.Input = "And now?";
        await assistant.SendCommand.ExecuteAsync(null);

        var first = System.Text.Json.JsonDocument.Parse(sent[0]).RootElement;
        Assert.Equal(("Play jazz", "kitchen"), (first.GetProperty("text").GetString(), first.GetProperty("zone").GetString()));
        Assert.Equal(first.GetProperty("conversationId").GetString(), System.Text.Json.JsonDocument.Parse(sent[1]).RootElement.GetProperty("conversationId").GetString());
        Assert.Equal(["Play jazz", "Playing jazz in the kitchen.", "And now?"], assistant.Lines.Take(3).Select(l => l.Text));
        Assert.Equal(4, assistant.Lines.Count);
        Assert.True(assistant.Lines[3].Failed); Assert.Equal("", assistant.Input); Assert.False(assistant.Busy);
    }

    // A header command's steps: what was said, the AI's tools as the server announces them (only its own command's),
    // and the answer; it is sent with its command id.
    [Fact]
    public async Task A_spoken_command_shows_its_steps_as_they_come()
    {
        var sent = new List<string>();
        AssistantViewModel? assistant = null;
        using var api = new MultiroomClient("http://server/", handler: new FakeHttp((r, _) =>
        {
            var body = r.Content!.ReadAsStringAsync().Result;
            sent.Add(body);
            var id = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("commandId").GetString();
            // The server's events arrive while the command runs.
            assistant!.OnCommandEvent("ai.commandAction", "{\"commandId\":\"someone-else\",\"tool\":\"stop\",\"ok\":true,\"summary\":\"{}\"}");
            assistant.OnCommandEvent("ai.commandAction", "{\"commandId\":\"" + id + "\",\"tool\":\"list_zones\",\"ok\":true,\"summary\":\"{}\"}");
            assistant.OnCommandEvent("ai.commandAction", "{\"commandId\":\"" + id + "\",\"tool\":\"replace_queue\",\"ok\":false,\"summary\":\"failed\"}");
            return Task.FromResult(FakeHttp.Json("""{"reply":"Playing."}"""));
        }));
        var listen = App.Listen;
        App.Listen = () => Task.FromResult<string?>("play jazz");
        AssistantViewModel.StepsShown = TimeSpan.Zero;
        try
        {
            assistant = new AssistantViewModel(() => api, () => "kitchen");
            await assistant.CommandAsync();
        }
        finally { App.Listen = listen; }
        Assert.Equal([("“play jazz”", "said"), ("list_zones", "ok"), ("replace_queue", "failed"), ("Playing.", "answer")],
            assistant.Steps.Select(s => (s.Title, s.Kind)));
        Assert.Equal(["replace_queue", "Playing."], assistant.RecentSteps.Skip(1).Select(s => s.Title)); Assert.Equal(3, assistant.RecentSteps.Count);
        Assert.False(assistant.StepsOpen); Assert.False(assistant.CommandRunning); // Gone by itself after the answer.
        Assert.Contains("\"commandId\"", Assert.Single(sent));
    }

    // A tap while a command runs stops it (here and on the server, by its id) and hears a new one.
    [Fact]
    public async Task A_new_command_stops_the_running_one()
    {
        var sent = new List<string>();
        var first = new TaskCompletionSource<HttpResponseMessage>();
        using var api = new MultiroomClient("http://server/", handler: new FakeHttp(async (r, ct) =>
        {
            var path = r.RequestUri!.AbsolutePath;
            sent.Add(path);
            if (path.EndsWith("/cancel", StringComparison.Ordinal)) return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
            if (sent.Count(p => p.EndsWith("/ai/commands", StringComparison.Ordinal)) == 1)
            {
                using var _ = ct.Register(() => first.TrySetCanceled(ct));
                return await first.Task;
            }
            return FakeHttp.Json("""{"reply":"Paused."}""");
        }));
        var said = new Queue<string>(["add more songs", "pause"]);
        var listen = App.Listen;
        App.Listen = () => Task.FromResult<string?>(said.Dequeue());
        AssistantViewModel.StepsShown = TimeSpan.Zero;
        try
        {
            var assistant = new AssistantViewModel(() => api, () => "kitchen");
            var running = assistant.CommandAsync();
            Assert.True(assistant.CommandRunning);
            await assistant.CommandAsync();
            await running;
            Assert.Equal(["“pause”", "Paused."], assistant.Steps.Select(s => s.Title));
            Assert.False(assistant.CommandRunning);
            Assert.Contains(sent, p => p.StartsWith("/api/v1/ai/commands/", StringComparison.Ordinal) && p.EndsWith("/cancel", StringComparison.Ordinal));
        }
        finally { App.Listen = listen; }
    }
}
