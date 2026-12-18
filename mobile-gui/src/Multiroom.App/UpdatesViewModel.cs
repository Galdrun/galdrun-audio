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
    public string Title { get; } = title;
    public string Icon { get; } = icon;
    [ObservableProperty] private string _detail = "";
    // A client's device name and IP address.
    [ObservableProperty] private string _place = "";
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private IBrush _stateBrush = ClientRow.Muted;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UpdateLabel))] private string? _latest;
    [ObservableProperty] private bool _canUpdate;
    [ObservableProperty] private bool _updating;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UpdateLabel))] private bool _confirm;
    public string UpdateLabel => Confirm ? "Sure?" : "Update";
    internal void Apply(JsonElement u, string? coreVersion = null)
    {
        var version = (ClientRow.Text(u, "version") ?? "").Split('+')[0];
        Detail = string.Join(" · ", new[] { ClientRow.Text(u, "target"), version.Length > 0 ? $"v{version.TrimStart('v')}" : null,
            coreVersion is { Length: > 0 } core ? $"core v{core.TrimStart('v')}" : null }.Where(x => !string.IsNullOrEmpty(x)));
        Latest = ClientRow.Text(u, "latest");
        Updating = ClientRow.Flag(u, "updating") == true;
        var available = ClientRow.Flag(u, "available") == true;
        var supported = ClientRow.Flag(u, "supported") != false;
        CanUpdate = available && supported && !Updating;
        if (!CanUpdate) Confirm = false;
        (State, StateBrush) = Updating ? ("Updating…", ClientRow.Warn)
            : ClientRow.Flag(u, "trial") == true ? ("On trial: kept once it has run a while", ClientRow.Warn)
            : available && !supported ? ($"{Latest} available, to install by hand: {ClientRow.Text(u, "reason")}", ClientRow.Warn)
            : available ? ($"{Latest} available", ClientRow.Good)
            : !supported && ClientRow.Text(u, "reason") is { Length: > 0 } reason ? (reason, ClientRow.Muted)
            : ("Up to date", ClientRow.Muted);
    }
    // The client view's "kernel": the appliance's own kernel; the client's "updating" covers it too.
    internal void ApplyKernel(JsonElement client)
    {
        if (client.ValueKind != JsonValueKind.Object || !client.TryGetProperty("kernel", out var k) || k.ValueKind != JsonValueKind.Object) return;
        Detail = string.Join(" · ", new[] { ClientRow.Text(k, "target"), ClientRow.Text(k, "version") is { Length: > 0 } v ? $"kernel {v}" : null }
            .Where(x => !string.IsNullOrEmpty(x)));
        Latest = ClientRow.Text(k, "latest");
        Updating = ClientRow.Flag(client, "updating") == true;
        var available = ClientRow.Flag(k, "available") == true;
        var supported = ClientRow.Flag(k, "supported") != false;
        CanUpdate = available && supported && !Updating;
        if (!CanUpdate) Confirm = false;
        (State, StateBrush) = Updating ? ("Updating…", ClientRow.Warn)
            : ClientRow.Flag(k, "trial") == true ? ("On trial: kept once the client reaches the server", ClientRow.Warn)
            : !supported && ClientRow.Text(k, "reason") is { Length: > 0 } reason ? (reason, ClientRow.Muted)
            : ClientRow.Text(k, "error") is { Length: > 0 } error ? ($"The last kernel update failed: {error}", ClientRow.Warn)
            : available ? ($"{Latest} available", ClientRow.Good)
            : ("Up to date", ClientRow.Muted);
    }
    [RelayCommand] private Task UpdateAsync()
    {
        if (!CanUpdate) return Task.CompletedTask;
        if (!Confirm) { Confirm = true; return Task.CompletedTask; }
        Confirm = false;
        return owner.UpdateAsync(this);
    }
}

// The Updates page: the server and every online client in one list, each with its update state and button. Read when
// the page opens; while one updates, read again every few seconds while the page shows.
public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _execute;
    private readonly Func<MultiroomClient?> _client;
    private readonly Func<string, string> _nameOf;
    private readonly UiTimer _poll;
    private readonly Func<string, string> _placeOf;
    public UpdatesViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Func<MultiroomClient?> client, Func<string, string> nameOf,
        Func<string, string>? placeOf = null)
    {
        _placeOf = placeOf ?? (_ => "");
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
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _note = "";
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);
    private bool _shown;

    public void SetShown(bool shown)
    {
        _shown = shown;
        if (!shown) _poll.Stop();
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
        try { server = await api.JsonAsync("server/update", ct); } catch (ApiException e) { notes.Add($"Server: {e.Message}"); }
        string? serverName = null;
        try { serverName = ClientRow.Text(await api.JsonAsync("server", ct), "name"); } catch (ApiException) { }
        try { clients = await api.JsonAsync("clients/updates", ct); } catch (ApiException e) { notes.Add($"Clients: {e.Message}"); }
        Note = string.Join("\n", notes);
        var rows = new List<UpdateRow>();
        if (server is { } s)
        {
            var row = Rows.FirstOrDefault(r => r.Client is null) ?? new UpdateRow(this, null, "Galdrun server", ServerIcon);
            row.Apply(s, ClientRow.Text(s, "coreVersion"));
            // Its name and the address this app reaches it at.
            row.Place = string.Join(" · ", new[] { serverName, api.BaseUri.Host }.Where(x => !string.IsNullOrEmpty(x)));
            rows.Add(row);
        }
        if (clients is { ValueKind: JsonValueKind.Array } list)
            foreach (var c in list.EnumerateArray().OrderBy(c => _nameOf(ClientRow.Text(c, "client") ?? ""), StringComparer.CurrentCultureIgnoreCase))
            {
                var id = ClientRow.Text(c, "client") ?? "";
                var row = Rows.FirstOrDefault(r => r.Client == id && !r.Kernel) ?? new UpdateRow(this, id, _nameOf(id), ClientIcon);
                row.Apply(c);
                row.Place = _placeOf(id);
                rows.Add(row);
                if (c.TryGetProperty("kernel", out var k) && k.ValueKind == JsonValueKind.Object)
                {
                    var kernel = Rows.FirstOrDefault(r => r.Client == id && r.Kernel) ?? new UpdateRow(this, id, $"{_nameOf(id)} kernel", KernelIcon, kernel: true);
                    kernel.ApplyKernel(c);
                    kernel.Place = row.Place;
                    rows.Add(kernel);
                }
            }
        if (!rows.SequenceEqual(Rows)) { Rows.Clear(); foreach (var row in rows) Rows.Add(row); }
        Available = Rows.Count(r => r.CanUpdate);
        if (_shown && Rows.Any(r => r.Updating)) _poll.Start(PollInterval); else _poll.Stop();
    }
    // The server updates itself and the core and restarts (the app reconnects, staying here); a client gets its
    // package uploaded by the server and restarts into it; an appliance gets its kernel, writes it and reboots.
    internal Task UpdateAsync(UpdateRow row) => _execute(async (api, ct) =>
    {
        var path = row.Client is null ? "server/update"
            : $"rooms/{Uri.EscapeDataString(row.Client)}/{(row.Kernel ? "kernel-update" : "update")}";
        if (await api.SendJsonAsync(HttpMethod.Post, path, null, ct) is { } answer)
        {
            if (row.Kernel) row.ApplyKernel(answer.Clone()); else row.Apply(answer.Clone());
        }
        row.Updating = true; row.CanUpdate = false; row.State = "Updating…"; row.StateBrush = ClientRow.Warn;
        Available = Rows.Count(r => r.CanUpdate);
        if (_shown) _poll.Start(PollInterval);
    });
}
