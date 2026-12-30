using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace Galdrun.Migration;

// The Raumfeld host's UPnP media server, read by ContentDirectory Browse.
public sealed class Raumfeld : IDisposable
{
    private const string ContentDirectory = "urn:schemas-upnp-org:service:ContentDirectory:1";
    private const string MediaServer = "urn:schemas-upnp-org:device:MediaServer:1";
    private const int PageSize = 200;

    private readonly HttpClient _http;
    private readonly Uri _control;

    private Raumfeld(HttpClient http, Uri description, Uri control) => (_http, Address, _control) = (http, description, control);

    public Uri Address { get; }

    public void Dispose() => _http.Dispose();

    public static async Task<Raumfeld> FindAsync(string? description, CancellationToken ct)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (description is not null)
        {
            return await OpenAsync(http, new Uri(description), anyModel: true, ct)
                ?? throw new MigrationException($"{description} describes no media server");
        }
        foreach (var location in await DiscoverAsync(ct))
        {
            try
            {
                if (await OpenAsync(http, location, anyModel: false, ct) is { } found)
                    return found;
            }
            catch (Exception e) when (!ct.IsCancellationRequested &&
                e is (HttpRequestException or OperationCanceledException or System.Xml.XmlException)) { } // another device's
        }
        throw new MigrationException("no Raumfeld media server answered; is the host on, and this PC on the same network?");
    }

    private static async Task<Raumfeld?> OpenAsync(HttpClient http, Uri description, bool anyModel, CancellationToken ct)
    {
        var device = XDocument.Parse(await http.GetStringAsync(description, ct));
        if (!anyModel && !device.Descendants().Any(e => e.Name.LocalName is "modelName" or "friendlyName" or "manufacturer" &&
            e.Value.Contains("Raumfeld", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }
        var control = device.Descendants().Where(e => e.Name.LocalName == "service")
            .Where(s => Text(s, "serviceType") == ContentDirectory).Select(s => Text(s, "controlURL")).FirstOrDefault();
        return control is null ? null : new Raumfeld(http, description, new Uri(description, control));
    }

    // SSDP on every network this PC is on: the default interface may be a virtual one.
    private static async Task<List<Uri>> DiscoverAsync(CancellationToken ct)
    {
        var query = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\n" +
            $"MAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {MediaServer}\r\n\r\n");
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork);
        var answers = await Task.WhenAll(addresses.Select(async address =>
        {
            var found = new List<Uri>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                using var udp = new UdpClient(new IPEndPoint(address, 0));
                for (var i = 0; i < 2; i++) // a datagram can be lost
                    await udp.SendAsync(query, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), timeout.Token);
                while (true)
                {
                    var answer = Encoding.ASCII.GetString((await udp.ReceiveAsync(timeout.Token)).Buffer);
                    var location = answer.Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                    if (location is not null && Uri.TryCreate(location[9..].Trim(), UriKind.Absolute, out var uri))
                        found.Add(uri);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException) { }
            return found;
        }));
        ct.ThrowIfCancellationRequested();
        return [.. answers.SelectMany(a => a).Distinct()];
    }

    public async Task<Export> ExportAsync(CancellationToken ct)
    {
        var playlists = new List<ExportedPlaylist>();
        foreach (var (node, imported) in new[] { ("0/Playlists/MyPlaylists", false), ("0/Playlists/Imported", true) })
        {
            foreach (var list in await ChildrenAsync(node, ct))
            {
                var items = (await ChildrenAsync(list.Attribute("id")!.Value, ct)).Select(ToItem).ToList();
                var count = int.TryParse(list.Attribute("childCount")?.Value, CultureInfo.InvariantCulture, out var said) ? said : items.Count;
                playlists.Add(new ExportedPlaylist(Text(list, "title") ?? "Unnamed", count, items, imported));
            }
        }
        // Newest first, without when; Raumfeld keeps 200.
        return new Export(playlists, [.. (await ChildrenAsync("0/Favorites/MyFavorites", ct)).Select(ToItem)],
            await LastPlayedAsync(ct));
    }

    private async Task<IReadOnlyList<Item>> LastPlayedAsync(CancellationToken ct)
    {
        const string Folders = "0/My Music/ByFolder";
        var played = await ChildrenAsync("0/Favorites/RecentlyPlayed", ct);
        Dictionary<string, string>? shares = null; // "uuid%3A..." to "Artists"
        var items = new List<Item>();
        foreach (var one in played)
        {
            var item = ToItem(one);
            // refID="0/My Music/ByFolder/uuid%3A.../A/Any%20Maniacs": which share, and the path below it, if any.
            if (item.Kind == ItemKind.Folder && one.Attribute("refID")?.Value is { } id && id.StartsWith(Folders + "/", StringComparison.Ordinal))
            {
                shares ??= (await ChildrenAsync(Folders, ct)).ToDictionary(s => s.Attribute("id")!.Value.Split('/')[^1], s => ShareName(Text(s, "title"))!);
                var below = id[(Folders.Length + 1)..].Split('/', 2);
                if (shares.TryGetValue(below[0], out var share))
                    item = item with { Title = below.Length == 1 ? share : item.Title, Share = share, Path = below.Length == 1 ? null : Uri.UnescapeDataString(below[1]) };
            }
            items.Add(item);
        }
        return items;
    }

    // "Artists on 10.0.0.112"
    private static string? ShareName(string? name) => name?.LastIndexOf(" on ", StringComparison.Ordinal) is > 0 and var on ? name[..on] : name;

    private async Task<List<XElement>> ChildrenAsync(string id, CancellationToken ct)
    {
        var children = new List<XElement>();
        for (var start = 0; ;)
        {
            XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/", service = ContentDirectory;
            var body = new XElement(soap + "Envelope", new XAttribute(soap + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
                new XElement(soap + "Body", new XElement(service + "Browse",
                    new XElement("ObjectID", id), new XElement("BrowseFlag", "BrowseDirectChildren"), new XElement("Filter", "*"),
                    new XElement("StartingIndex", start), new XElement("RequestedCount", PageSize), new XElement("SortCriteria"))));
            using var request = new HttpRequestMessage(HttpMethod.Post, _control)
            {
                Content = new StringContent(body.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml"),
            };
            request.Headers.Add("SOAPACTION", $"\"{ContentDirectory}#Browse\"");
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new MigrationException($"Raumfeld refused to list {id} ({(int)response.StatusCode})");
            var answer = XDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var page = XDocument.Parse(answer.Descendants("Result").First().Value).Root!.Elements().ToList();
            children.AddRange(page);
            // By what it says it returned: items it no longer finds are counted, but not in the page.
            var returned = (int)answer.Descendants("NumberReturned").First();
            start += returned;
            if (returned == 0 || start >= (int)answer.Descendants("TotalMatches").First())
                return children;
        }
    }

    private static Item ToItem(XElement e)
    {
        var type = Text(e, "class") ?? "";
        var kind = type.Contains("audioBroadcast", StringComparison.Ordinal) ? ItemKind.Station
            : type.Contains("musicAlbum", StringComparison.Ordinal) ? ItemKind.Album
            : type.Contains("storageFolder", StringComparison.Ordinal) ? ItemKind.Folder
            : type.StartsWith("object.container", StringComparison.Ordinal) ? ItemKind.Playlist
            : ItemKind.Track;
        var source = Text(e, "section") ?? "";
        var last = (e.Attribute("refID") ?? e.Attribute("id"))?.Value.Split('/')[^1];
        var id = source switch
        {
            "Tidal" => last,
            "RadioTime" => last?.Split('-')[^1], // "s-s25217"
            _ => null,
        };
        var (share, path) = LocalFile(e.Elements().FirstOrDefault(c => c.Name.LocalName == "res"));
        return new Item(kind, source, Text(e, "title") ?? "", Text(e, "artist"), Text(e, "album"),
            double.TryParse(Text(e, "duration"), CultureInfo.InvariantCulture, out var seconds) ? seconds : null, id, share, path);
    }

    // <res sourceName="Artists on 10.0.0.112">.../redirect?uri=file:///run/mnt/meta-server:uuid:<uuid>/M/Song.mp3</res>,
    // the file's URI escaped once more as the query's value.
    private static (string? Share, string? Path) LocalFile(XElement? res)
    {
        const string Mount = "/meta-server:uuid:";
        var at = res?.Value.IndexOf("?uri=", StringComparison.Ordinal) ?? -1;
        if (at < 0)
            return (null, null);
        var uri = Uri.UnescapeDataString(Uri.UnescapeDataString(res!.Value[(at + 5)..]));
        var mount = uri.IndexOf(Mount, StringComparison.Ordinal);
        var slash = mount < 0 ? -1 : uri.IndexOf('/', mount + Mount.Length);
        if (slash < 0)
            return (null, null);
        return (ShareName(res.Attribute("sourceName")?.Value), uri[(slash + 1)..]);
    }

    private static string? Text(XElement e, string name) =>
        e.Elements().FirstOrDefault(c => c.Name.LocalName == name)?.Value is { Length: > 0 } text ? text : null;
}
