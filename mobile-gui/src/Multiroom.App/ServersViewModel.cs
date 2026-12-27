using System.Collections.ObjectModel;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// The connected server: by its instance id, or by its address when it was entered by hand.
public sealed record ConnectedServer(string? Id, string Address)
{
    public bool Is(DiscoveredServer server) => Id is not null
        ? server.Instance.Equals(Id, StringComparison.OrdinalIgnoreCase)
        : Uri.TryCreate(Address, UriKind.Absolute, out var uri) && uri.Port == server.Port
            && (uri.Host == server.Address.ToString() || uri.Host.Equals(server.Host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase));
}

// True where a row's server (first) is the connected one (second).
public sealed class IsConnectedServer : Avalonia.Data.Converters.IMultiValueConverter
{
    public static readonly IsConnectedServer Instance = new();
    public object Convert(IList<object?> values, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        values is [DiscoveredServer server, ConnectedServer current] && current.Is(server);
}

// The mDNS picker behind the Servers page: one browse fills the list live
// while it listens, a stored server id is looked for by the same browse just
// ending at its match, and picking a server hands it to the shell to connect
// to and remember.
public sealed partial class ServersViewModel(
    Func<DiscoveredServer, Task> connect,
    Func<TimeSpan, CancellationToken, IAsyncEnumerable<DiscoveredServer>>? browse = null) : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private readonly Func<TimeSpan, CancellationToken, IAsyncEnumerable<DiscoveredServer>> _browse =
        browse ?? ServerDiscovery.BrowseAsync;
    private CancellationTokenSource _scan = new();

    public ObservableCollection<DiscoveredServer> Servers { get; } = [];
    // The server connected now (set by the shell, null while there is none): its row says so instead of Connect.
    [ObservableProperty] private ConnectedServer? _current;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _scanState = "";
    [ObservableProperty] private string _warning = "";
    public bool HasServers => Servers.Count > 0;
    public bool ShowEmpty => !IsScanning && Servers.Count == 0;
    public bool HasWarning => Warning.Length > 0;
    partial void OnWarningChanged(string value) => OnPropertyChanged(nameof(HasWarning));
    partial void OnIsScanningChanged(bool value) => OnPropertyChanged(nameof(ShowEmpty));

    [RelayCommand]
    public Task ScanAsync() => BrowseAsync(TimeSpan.FromSeconds(6));

    [RelayCommand]
    private async Task ConnectServerAsync(DiscoveredServer? server)
    {
        if (server is { } chosen) await connect(chosen);
    }

    // The stored-server startup path: the same browse, stopping at the match.
    public async Task<DiscoveredServer?> FindAsync(string serverId, TimeSpan window)
    {
        await BrowseAsync(window, server => !server.Instance.Equals(serverId, StringComparison.OrdinalIgnoreCase));
        return Servers.FirstOrDefault(server => server.Instance.Equals(serverId, StringComparison.OrdinalIgnoreCase));
    }

    public void Cancel() => _scan.Cancel();
    private string FoundText => Servers.Count == 1 ? Loc.T("Servers.OneFound") : Loc.T("Servers.Found", Servers.Count);

    // The servers the shell's search found, shown as a finished scan.
    public void Show(IEnumerable<DiscoveredServer> servers)
    {
        _scan.Cancel();
        Servers.Clear(); Warning = "";
        foreach (var server in servers) Apply(server);
        IsScanning = false;
        ScanState = FoundText;
        OnPropertyChanged(nameof(HasServers)); OnPropertyChanged(nameof(ShowEmpty));
    }

    private async Task BrowseAsync(TimeSpan window, Func<DiscoveredServer, bool>? keepBrowsing = null)
    {
        _scan.Cancel(); _scan.Dispose(); _scan = new();
        var token = _scan.Token;
        // A new scan starts from an empty list and a clean warning; the current
        // connection, if any, is the shell's and is not touched here.
        Servers.Clear();
        Warning = "";
        OnPropertyChanged(nameof(HasServers));
        OnPropertyChanged(nameof(ShowEmpty));
        IsScanning = true;
        ScanState = Loc.T("Servers.Searching");
        try
        {
            await foreach (var server in _browse(window, token))
            {
                Apply(server);
                if (keepBrowsing is not null && !keepBrowsing(server)) break;
            }
            ScanState = Servers.Count == 0
                ? Loc.T("Servers.NoneAnswered")
                : FoundText;
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally { IsScanning = false; }
    }

    // A server that answers again keeps its place in the list with its newest
    // address and port.
    private void Apply(DiscoveredServer server)
    {
        for (var i = 0; i < Servers.Count; i++)
            if (Servers[i].Instance.Equals(server.Instance, StringComparison.OrdinalIgnoreCase))
            {
                Servers[i] = server;
                return;
            }
        Servers.Add(server);
        OnPropertyChanged(nameof(HasServers));
        OnPropertyChanged(nameof(ShowEmpty));
    }
}
