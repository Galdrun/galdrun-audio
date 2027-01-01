using Avalonia.Headless.XUnit;
using System.Net;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

// A tapped control never shows its old value again before the new one, however late a snapshot read before arrives.
public sealed class HeldChoiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Expired = TimeSpan.FromSeconds(3.5); // Longer than any value is held.

    // Requests wait for the gate; its result says whether the server takes them.
    private static MultiroomClient Api(Task<bool> gate, Func<HttpRequestMessage, string, HttpResponseMessage>? answer = null) =>
        new("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            if (!await gate) return new(HttpStatusCode.Conflict) { Content = new StringContent("{}") };
            return answer?.Invoke(r, body) ?? FakeHttp.Json("{}");
        }));
    private static PlaybackSnapshot Zone(bool shuffle = false, RepeatMode repeat = RepeatMode.Off) => new([new("living",
        Desired: new(Volume: 0.5, Muted: false), Queue: new("living", [new(1, new Track("local", "t", "First"))], repeat, shuffle, QueueTransport.Playing, Current: 1),
        AutoFill: new(false))], []);

    [AvaloniaFact] // On the UI thread, as in the app: the four values are released at the same moment.
    public async Task Zone_buttons_keep_the_new_value_over_an_old_snapshot()
    {
        var gate = new TaskCompletionSource<bool>();
        using var api = Api(gate.Task, (_, body) => body.Contains("autoFill") || body.Contains("muted")
            ? BrowserTests.Reply(Zone().Zones[0] with { AutoFill = new(true), Desired = new(Volume: 0.5, Muted: true) }) : FakeHttp.Json("{}"));
        var model = new PlaybackViewModel(a => a(api, Ct));
        model.Apply(Zone());
        Task[] sends = [model.ShuffleCommand.ExecuteAsync(null), model.RepeatCommand.ExecuteAsync(null), model.MuteZoneCommand.ExecuteAsync(null), model.ToggleAutoFillCommand.ExecuteAsync(null)];
        void New() { Assert.True(model.Shuffle); Assert.Equal("All", model.Repeat); Assert.True(model.ZoneMuted); Assert.True(model.IsAutoFillOn); }
        New();
        model.Apply(Zone()); New();
        gate.SetResult(true); await Task.WhenAll(sends); New();
        model.Apply(Zone()); New();
        // What the server says holds in the end.
        await Task.Delay(Expired, Ct);
        Assert.False(model.Shuffle); Assert.Equal("Off", model.Repeat); Assert.False(model.ZoneMuted); Assert.False(model.IsAutoFillOn);
    }

    [Fact]
    public async Task Pause_does_not_flip_back_with_an_old_snapshot()
    {
        using var api = Api(Task.FromResult(true), (_, _) => BrowserTests.Reply(Zone().Zones[0].Queue! with { Transport = QueueTransport.Paused }));
        var model = new PlaybackViewModel(a => a(api, Ct));
        model.Apply(Zone());
        await model.PlayPauseCommand.ExecuteAsync(null); Assert.False(model.IsPlaying);
        model.Apply(Zone()); Assert.False(model.IsPlaying);
    }

    [Fact]
    public async Task A_refused_zone_button_goes_back_at_once()
    {
        using var api = Api(Task.FromResult(false));
        var model = new PlaybackViewModel(async a => { try { await a(api, Ct); } catch (ApiException) { } });
        model.Apply(Zone());
        await model.ShuffleCommand.ExecuteAsync(null);
        Assert.False(model.Shuffle);
    }

    [AvaloniaFact]
    public async Task Client_settings_keep_the_new_value_over_an_old_snapshot()
    {
        using var api = Api(Task.FromResult(true));
        var clients = new ClientsViewModel(a => a(api, Ct), () => null);
        var old = new PlaybackSnapshot([], [ClientDetailTests.Room()]);
        clients.Apply(old); clients.DetailShown = true; clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        detail.SelectedAudioDevice = detail.AudioDevices[1];
        detail.SelectedVolumeControl = ClientDetailViewModel.VolumeControls[2];
        detail.Normalization = true;
        detail.SelectedDriftCorrection = ClientDetailViewModel.DriftCorrections[1];
        detail.SelectedAudioControl = ClientDetailViewModel.AudioControls[1];
        clients.Apply(old);
        Assert.Equal("hw:0", detail.SelectedAudioDevice?.Value); Assert.Equal("software", detail.SelectedVolumeControl?.Value); Assert.True(detail.Normalization);
        Assert.Equal("resampling", detail.SelectedDriftCorrection?.Value); Assert.Equal("bitPerfect", detail.SelectedAudioControl?.Value);
        await Task.Delay(Expired, Ct);
        Assert.Equal("", detail.SelectedAudioDevice?.Value); Assert.False(detail.Normalization); Assert.Equal("auto", detail.SelectedAudioControl?.Value);
    }

    [Fact]
    public async Task A_refused_client_setting_goes_back_at_once()
    {
        using var api = Api(Task.FromResult(false));
        var clients = new ClientsViewModel(async a => { try { await a(api, Ct); } catch (ApiException) { } }, () => null);
        clients.Apply(new([], [ClientDetailTests.Room()])); clients.DetailShown = true; clients.OpenDetail("kitchen-1");
        clients.Detail.Normalization = true;
        for (var i = 0; i < 100 && clients.Detail.Normalization; i++) await Task.Delay(10, Ct);
        Assert.False(clients.Detail.Normalization);
    }
}
