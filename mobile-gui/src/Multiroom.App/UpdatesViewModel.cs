using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// The server, a client or an appliance's kernel on the Updates page: what it runs, whether a newer release is there,
// and its Update (greyed without one; asks once more, as the web interface does).
public sealed partial class UpdateRow(UpdatesViewModel owner, string? client, string title, string icon, bool kernel = false) : ObservableObject
{
    public string? Client { get; } = client;
    // The device's kernel (a Buildroot appliance), not its client.
    public bool Kernel { get; } = kernel;
    // Its room's name, set again with every read: the first read (on connect) can come before the rooms are known.
    [ObservableProperty] private string _title = title;
    // Its line's label in its device's group (and on a client's page).
    public string Kind => Loc.T(Client is null ? "Updates.Server" : Kernel ? "Updates.Kernel" : "Updates.Client");
    public string Icon { get; } = icon;
    [ObservableProperty] private string _detail = "";
    // A client's device name and IP address.
    [ObservableProperty] private string _place = "";
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private IBrush _stateBrush = ClientRow.Muted;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UpdateLabel))] private string? _latest;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPress))] private bool _canUpdate;
    // In deep sleep: its Update wakes it first (the server can), then updates it once it answers.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPress))] private bool _wakeFirst;
    // The button: an update to install, or a sleeping device to wake for it. The menu's count is CanUpdate only.
    public bool CanPress => (CanUpdate || WakeFirst) && !Updating;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPress))] private bool _updating;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UpdateLabel))] private bool _confirm;
    public string UpdateLabel => Loc.T(Confirm ? "Common.Sure" : "Updates.UpdateButton");
    internal void Apply(JsonElement u, string? coreVersion = null)
    {
        WakeFirst = false;
        var version = (ClientRow.Text(u, "version") ?? "").Split('+')[0];
        // Only what it runs, not its build target.
        Detail = string.Join(" · ", new[] { version.Length > 0 ? $"v{version.TrimStart('v')}" : null,
            coreVersion is { Length: > 0 } core ? $"core v{core.TrimStart('v')}" : null }.Where(x => !string.IsNullOrEmpty(x)));
        Latest = ClientRow.Text(u, "latest");
        Updating = ClientRow.Flag(u, "updating") == true;
        var available = ClientRow.Flag(u, "available") == true;
        var supported = ClientRow.Flag(u, "supported") != false;
        CanUpdate = available && supported && !Updating;
        if (!CanUpdate) Confirm = false;
        (State, StateBrush) = Updating ? (Loc.T("Updates.Updating"), ClientRow.Warn)
            : ClientRow.Flag(u, "trial") == true ? (Loc.T("Updates.TrialClient"), ClientRow.Warn)
            : available && !supported ? (Loc.T("Updates.ByHand", Latest, ClientRow.Text(u, "reason")), ClientRow.Warn)
            : available ? (Loc.T("Updates.Available", Latest), ClientRow.Good)
            : !supported && ClientRow.Text(u, "reason") is { Length: > 0 } reason ? (reason, ClientRow.Muted)
            : (Loc.T("Updates.UpToDate"), ClientRow.Muted);
    }
    // The client view's "kernel": the appliance's own kernel; the client's "updating" covers it too.
    internal void ApplyKernel(JsonElement client)
    {
        if (client.ValueKind != JsonValueKind.Object || !client.TryGetProperty("kernel", out var k) || k.ValueKind != JsonValueKind.Object) return;
        Detail = ClientRow.Text(k, "version") ?? ""; // Its line says Kernel; not its build target.
        Latest = ClientRow.Text(k, "latest");
        Updating = ClientRow.Flag(client, "updating") == true;
        var available = ClientRow.Flag(k, "available") == true;
        var supported = ClientRow.Flag(k, "supported") != false;
        CanUpdate = available && supported && !Updating;
        if (!CanUpdate) Confirm = false;
        (State, StateBrush) = Updating ? (Loc.T("Updates.Updating"), ClientRow.Warn)
            : ClientRow.Flag(k, "trial") == true ? (Loc.T("Updates.TrialKernel"), ClientRow.Warn)
            : !supported && ClientRow.Text(k, "reason") is { Length: > 0 } reason ? (reason, ClientRow.Muted)
            : ClientRow.Text(k, "error") is { Length: > 0 } error ? (Loc.T("Updates.KernelFailed", error), ClientRow.Warn)
            : available ? (Loc.T("Updates.Available", Latest), ClientRow.Good)
            : (Loc.T("Updates.UpToDate"), ClientRow.Muted);
    }
    // A room here that did not answer (in deep sleep, offline): what it last said it runs, nothing to update. One
    // updating stays so (restarting into it) and is read again until it answers.
    internal void ApplyUnreachable(string? version, bool asleep)
    {
        if (Updating) return;
        Detail = version is { Length: > 0 } v ? $"v{v.TrimStart('v')}" : "";
        Latest = null; CanUpdate = false; WakeFirst = asleep;
        if (!asleep) Confirm = false;
        (State, StateBrush) = (Loc.T(asleep ? "Updates.Asleep" : "Updates.Unreachable"), ClientRow.Muted);
    }
    [RelayCommand] private Task UpdateAsync()
    {
        if (!CanPress) return Task.CompletedTask;
        if (!Confirm) { Confirm = true; return Task.CompletedTask; }
        Confirm = false;
        return owner.UpdateAsync(this);
    }
}

// One device on the Updates page: its client's line and, on an appliance, its kernel's (the server: its own line).
public sealed record UpdateGroup(UpdateRow Main, IReadOnlyList<UpdateRow> Lines);

// The Updates page: the server and every client in one list, a group per device with each update's state and button;
// rooms that do not answer (deep sleep) with what is known. Read when the page opens; while one updates, read again
// every few seconds while the page shows.
public sealed partial class UpdatesViewModel : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _execute;
    private readonly Func<MultiroomClient?> _client;
    private readonly Func<string, string> _nameOf;
    private readonly UiTimer _poll;
    private readonly Func<string, string> _placeOf;
    // The Clients page's rows: the rooms here, and what the core last heard from each (its version).
    private readonly ClientsViewModel? _rooms;
    public UpdatesViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Func<MultiroomClient?> client, Func<string, string> nameOf,
        Func<string, string>? placeOf = null, ClientsViewModel? rooms = null)
    {
        _placeOf = placeOf ?? (_ => "");
        _rooms = rooms;
        _execute = execute; _client = client; _nameOf = nameOf;
        _poll = new UiTimer(() => _ = ReadAsync());
    }
    // How many have an update to install: the menu's badge on Updates.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAvailable))] private int _available;
    public bool HasAvailable => Available > 0;
    private long _readAt = long.MinValue / 2;
    // The badge's count, read now and then (a connect, the menu opened): at most once a minute unless forced.
    public Task RefreshCountAsync(bool force = false) =>
        force || Environment.TickCount64 - _readAt > 60_000 ? ReadAsync() : Task.CompletedTask;
    public static string ServerIcon => "M 4,4 L 20,4 L 20,10 L 4,10 Z M 4,14 L 20,14 L 20,20 L 4,20 Z M 7.5,7 L 8,7 M 7.5,17 L 8,17";
    public static string KernelIcon => "M 7,7 L 17,7 L 17,17 L 7,17 Z M 10,3 L 10,7 M 14,3 L 14,7 M 10,17 L 10,21 M 14,17 L 14,21 M 3,10 L 7,10 M 3,14 L 7,14 M 17,10 L 21,10 M 17,14 L 21,14";
    public static string ClientIcon => "M 6,3 L 18,3 L 18,21 L 6,21 Z M 12,8 m -1.5,0 a 1.5,1.5 0 1,0 3,0 a 1.5,1.5 0 1,0 -3,0 M 12,15 m -3,0 a 3,3 0 1,0 6,0 a 3,3 0 1,0 -6,0";
    public ObservableCollection<UpdateRow> Rows { get; } = [];
    // Rows by device, as the page shows them.
    [ObservableProperty] private IReadOnlyList<UpdateGroup> _groups = [];
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _note = "";
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);
    private bool _shown;

    // The rooms as the session's snapshots have them: one connecting, dropping or waking (or sent to sleep) reads the
    // updates again while the page shows, so a device back from deep sleep shows its own at once.
    private string? _roomStates;
    public void ApplyRooms(IReadOnlyList<RoomView> rooms)
    {
        var states = string.Join("|", rooms.Select(r => $"{r.Client}:{r.Actual?.Connected}:{r.Actual?.PowerState}"));
        var changed = _roomStates is not null && states != _roomStates;
        _roomStates = states;
        if (changed && _shown) _ = ReadAsync();
    }
    public void SetShown(bool shown)
    {
        _shown = shown;
        if (!shown) _poll.Stop();
    }
    // Check for updates: the server lists the releases again (POST updates/check; it keeps them an hour otherwise),
    // then the page reads everything anew. A server without that route is read as it is. Rooms in deep sleep are
    // woken first so the server can ask them too: the check lasts until they answer (WakeWait at most).
    [ObservableProperty] private bool _isChecking;
    [RelayCommand] private async Task CheckAsync()
    {
        if (IsChecking || _client() is not { } api) return;
        IsChecking = true;
        try
        {
            try { await api.SendJsonAsync(HttpMethod.Post, "updates/check", null, CancellationToken.None); }
            catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException) { }
            while (_reading) await Task.Delay(100); // A read already under way began before the check.
            await ReadAsync();
            await WakeAsync([.. Rows.Where(r => r.WakeFirst && !r.Updating)]);
        }
        finally { IsChecking = false; }
    }
    public async Task LoadAsync()
    {
        IsLoading = Rows.Count == 0;
        try { await ReadAsync(); }
        finally { IsLoading = false; }
    }
    // The server's and the clients' each on its own: an answer missing leaves the rest. Each client is asked by the
    // server (5 s at most each); silent ones are not listed. Read quietly: a refusal is the page's note, no toast.
    private bool _reading;
    private async Task ReadAsync()
    {
        if (_reading || _client() is not { } api) return;
        _reading = true; _readAt = Environment.TickCount64;
        try { await ReadAsync(api, CancellationToken.None); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException) { Note = e.Message; }
        finally { _reading = false; }
    }
    private async Task ReadAsync(MultiroomClient api, CancellationToken ct)
    {
        JsonElement? server = null, clients = null;
        var notes = new List<string>();
        try { server = await api.JsonAsync("server/update", ct); } catch (ApiException e) { notes.Add(Loc.T("Updates.ServerNote", e.Message)); }
        string? serverName = null;
        try { serverName = ClientRow.Text(await api.JsonAsync("server", ct), "name"); } catch (ApiException) { }
        try { clients = await api.JsonAsync("clients/updates", ct); } catch (ApiException e) { notes.Add(Loc.T("Updates.ClientsNote", e.Message)); }
        Note = string.Join("\n", notes);
        var rows = new List<UpdateRow>();
        if (server is { } s)
        {
            var row = Rows.FirstOrDefault(r => r.Client is null) ?? new UpdateRow(this, null, Loc.T("Updates.GaldrunServer"), ServerIcon);
            row.Apply(s, ClientRow.Text(s, "coreVersion"));
            // Its name and the address this app reaches it at.
            row.Place = string.Join(" · ", new[] { serverName, api.BaseUri.Host }.Where(x => !string.IsNullOrEmpty(x)));
            rows.Add(row);
        }
        // UPnP devices are not listed: their client is updated with the server that runs it.
        if (clients is { ValueKind: JsonValueKind.Array } && _rooms is not null) await _rooms.ReadUpnpAsync();
        if (clients is { ValueKind: JsonValueKind.Array } list)
            foreach (var c in list.EnumerateArray().Where(c => _rooms?.PlaysUpnp(ClientRow.Text(c, "client") ?? "") != true).OrderBy(c => _nameOf(ClientRow.Text(c, "client") ?? ""), StringComparer.CurrentCultureIgnoreCase))
            {
                var id = ClientRow.Text(c, "client") ?? "";
                var row = Rows.FirstOrDefault(r => r.Client == id && !r.Kernel) ?? new UpdateRow(this, id, _nameOf(id), ClientIcon);
                row.Apply(c);
                row.Title = _nameOf(id); row.Place = _placeOf(id);
                rows.Add(row);
                if (c.TryGetProperty("kernel", out var k) && k.ValueKind == JsonValueKind.Object)
                {
                    var kernel = Rows.FirstOrDefault(r => r.Client == id && r.Kernel) ?? new UpdateRow(this, id, $"{_nameOf(id)} kernel", KernelIcon, kernel: true);
                    kernel.ApplyKernel(c);
                    kernel.Title = Loc.T("Updates.KernelOf", row.Title); kernel.Place = row.Place;
                    rows.Add(kernel);
                }
            }
        // The rooms here the server could not ask: only beside an answered list (a refused one would list them all).
        if (clients is { ValueKind: JsonValueKind.Array } && _rooms is not null)
            await _rooms.ReadDiscoveredAsync();
        if (clients is { ValueKind: JsonValueKind.Array } && _rooms is not null)
            foreach (var room in _rooms.Clients.Where(r => r.HasRoom && !r.PlaysUpnp && rows.All(row => row.Client != r.Id)).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var row = Rows.FirstOrDefault(r => r.Client == room.Id && !r.Kernel) ?? new UpdateRow(this, room.Id, room.Name, ClientIcon);
                row.ApplyUnreachable(room.Version, room.Asleep);
                row.Title = room.Name; row.Place = room.Place;
                rows.Add(row);
            }
        if (!rows.SequenceEqual(Rows))
        {
            Rows.Clear(); foreach (var row in rows) Rows.Add(row);
            Groups = [.. rows.GroupBy(r => r.Client).Select(g => new UpdateGroup(g.First(), [.. g]))];
        }
        Available = Rows.Count(r => r.CanUpdate);
        if (_shown && Rows.Any(r => r.Updating)) _poll.Start(PollInterval); else _poll.Stop();
    }
    // The server updates itself and the core and restarts (the app reconnects, staying here); a client gets its
    // package uploaded by the server and restarts into it; an appliance gets its kernel, writes it and reboots.
    internal Task UpdateAsync(UpdateRow row) => row.WakeFirst ? WakeAndUpdateAsync(row) : SendUpdateAsync(row);
    // A device in deep sleep: woken, then updated when it has one; else its line shows it up to date as read.
    private async Task WakeAndUpdateAsync(UpdateRow row)
    {
        await WakeAsync([row]);
        if (!row.WakeFirst && row.CanUpdate) await SendUpdateAsync(row);
    }
    // Devices in deep sleep: woken by the server, read again until each answers (WakeWait at most, whether or not the
    // page shows). One that does not keeps WakeFirst and says so.
    public TimeSpan WakePoll { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan WakeWait { get; set; } = TimeSpan.FromMinutes(3);
    private async Task WakeAsync(IReadOnlyList<UpdateRow> rows)
    {
        var woken = new List<UpdateRow>();
        foreach (var row in rows)
            if (row.Client is { } client) await _execute(async (api, ct) => { await api.WakeRoomAsync(client, ct); woken.Add(row); });
        foreach (var row in woken) { row.Updating = true; row.State = Loc.T("Updates.Waking"); row.StateBrush = ClientRow.Warn; }
        for (var until = DateTime.UtcNow + WakeWait; woken.Any(r => r.WakeFirst) && DateTime.UtcNow < until;)
        {
            await Task.Delay(WakePoll);
            foreach (var row in woken.Where(r => r.WakeFirst)) row.Updating = true; // Kept through a read that finds it still asleep.
            await ReadAsync();
        }
        foreach (var row in woken.Where(r => r.WakeFirst)) { row.Updating = false; row.State = Loc.T("Updates.DidNotWake"); row.StateBrush = ClientRow.Warn; }
    }
    private Task SendUpdateAsync(UpdateRow row) => _execute(async (api, ct) =>
    {
        var path = row.Client is null ? "server/update"
            : $"rooms/{Uri.EscapeDataString(row.Client)}/{(row.Kernel ? "kernel-update" : "update")}";
        if (await api.SendJsonAsync(HttpMethod.Post, path, null, ct) is { } answer)
        {
            if (row.Kernel) row.ApplyKernel(answer.Clone()); else row.Apply(answer.Clone());
        }
        row.Updating = true; row.CanUpdate = false; row.State = Loc.T("Updates.Updating"); row.StateBrush = ClientRow.Warn;
        Available = Rows.Count(r => r.CanUpdate);
        if (_shown) _poll.Start(PollInterval);
    });
}
