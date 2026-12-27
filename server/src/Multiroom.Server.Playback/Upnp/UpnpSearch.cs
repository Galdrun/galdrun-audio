using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Multiroom.Server.Playback.Upnp;

// A UPnP media renderer on the network. Udn is its identity: address and port change.
public sealed record UpnpRenderer(string Udn, string Name, string? Manufacturer, string? Model, string Address);

// Finds the renderers by SSDP. Everything a device answers is untrusted.
public static class UpnpSearch
{
    private const string MediaRenderer = "urn:schemas-upnp-org:device:MediaRenderer:1";
    private const int MaxDevices = 64;
    private const int MaxDescriptionBytes = 256 * 1024;
    private static readonly TimeSpan AnswersWithin = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DescriptionWithin = TimeSpan.FromSeconds(3);

    public static async Task<IReadOnlyList<Described>> RenderersAsync(CancellationToken ct)
    {
        var locations = await LocationsAsync(ct).ConfigureAwait(false);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = DescriptionWithin,
            MaxResponseContentBufferSize = MaxDescriptionBytes,
        };
        var described = await Task.WhenAll(locations.Take(MaxDevices).Select(async location =>
        {
            // Twice: one broken connection must not hide a speaker.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    return Parse(await http.GetStringAsync(location, ct).ConfigureAwait(false), location.Host);
                }
                catch (Exception e) when (!ct.IsCancellationRequested &&
                    e is HttpRequestException or OperationCanceledException or InvalidOperationException) { }
            }
            return null;
        })).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return [.. described.OfType<Described>()];
    }

    // Virtual: a Raumfeld room, which its host offers beside the devices in it.
    public sealed record Described(UpnpRenderer Renderer, bool Virtual);

    public static Described? Parse(string description, string address)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(description),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var device = XDocument.Load(reader).Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "device" && Text(e, "deviceType") == MediaRenderer);
            if (device is null || Text(device, "UDN") is not { } udn || !IsUdn(udn))
                return null;
            return new Described(new UpnpRenderer(udn, Text(device, "friendlyName") ?? udn, Text(device, "manufacturer"),
                Text(device, "modelName"), address), Text(device, "modelDescription") == "Virtual Media Player");
        }
        catch (XmlException)
        {
            return null;
        }
    }

    // One entry per place to play: where a Raumfeld system offers its rooms, its devices are left out. They are the
    // same speakers, and one played on directly drops out of its room.
    public static IReadOnlyList<UpnpRenderer> Choices(IEnumerable<Described> found)
    {
        var all = found.DistinctBy(d => d.Renderer.Udn, StringComparer.OrdinalIgnoreCase).ToList();
        var systems = all.Where(d => d.Virtual).Select(d => d.Renderer.Manufacturer).ToHashSet(StringComparer.Ordinal);
        return [.. all.Where(d => d.Virtual || !systems.Contains(d.Renderer.Manufacturer)).Select(d => d.Renderer)
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    // The rule of the client's `upnpRenderer`, which takes it.
    public static bool IsUdn(string text) => text.Length is >= 9 and <= 128 &&
        text.StartsWith("uuid:", StringComparison.Ordinal) && text.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_' or '.');

    // On every network this machine is on: the default interface may be a virtual one, on which nothing answers.
    private static async Task<IReadOnlyCollection<Uri>> LocationsAsync(CancellationToken ct)
    {
        var query = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\n" +
            $"MAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {MediaRenderer}\r\n\r\n");
        var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork).Distinct();
        var answers = await Task.WhenAll(addresses.Select(async address =>
        {
            var found = new HashSet<Uri>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(AnswersWithin);
            try
            {
                using var udp = new UdpClient(new IPEndPoint(address, 0));
                for (var i = 0; i < 2; i++) // a datagram can be lost
                    await udp.SendAsync(query, target, timeout.Token).ConfigureAwait(false);
                while (found.Count < MaxDevices)
                {
                    var answer = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                    var line = Encoding.ASCII.GetString(answer.Buffer).Split("\r\n")
                        .FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                    // Only the device's own description: an answer must not send this server elsewhere.
                    if (line is not null && Uri.TryCreate(line[9..].Trim(), UriKind.Absolute, out var uri) &&
                        uri.Scheme == Uri.UriSchemeHttp && uri.Host == answer.RemoteEndPoint.Address.ToString())
                        found.Add(uri);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException) { }
            return found;
        })).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return answers.SelectMany(a => a).ToHashSet();
    }

    private static string? Text(XElement e, string name) =>
        e.Elements().FirstOrDefault(c => c.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } text ? text : null;
}
