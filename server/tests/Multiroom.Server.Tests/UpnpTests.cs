using Multiroom.Server.Playback.Upnp;
using Xunit;

namespace Multiroom.Server.Tests;

public sealed class UpnpTests
{
    private static string Device(string udn, string name, string manufacturer = "Lautsprecher Teufel GmbH",
        string kind = "Digital Media Player", string type = "MediaRenderer") => $"""
        <?xml version="1.0"?><root xmlns="urn:schemas-upnp-org:device-1-0"><device>
        <deviceType>urn:schemas-upnp-org:device:{type}:1</deviceType><friendlyName>{name}</friendlyName>
        <manufacturer>{manufacturer}</manufacturer><modelName>Raumfeld Connector</modelName>
        <modelDescription>{kind}</modelDescription><UDN>{udn}</UDN></device></root>
        """;

    [Fact]
    public void A_description_names_its_renderer_and_anything_else_is_dropped()
    {
        Assert.Equal(new UpnpRenderer("uuid:1234", "Küche", "Lautsprecher Teufel GmbH", "Raumfeld Connector", "10.0.0.9"),
            UpnpSearch.Parse(Device("uuid:1234", "Küche"), "10.0.0.9")!.Renderer);
        Assert.Null(UpnpSearch.Parse(Device("uuid:1234", "Server", type: "MediaServer"), "10.0.0.9"));
        Assert.Null(UpnpSearch.Parse(Device("1234", "No UDN"), "10.0.0.9"));
        Assert.Null(UpnpSearch.Parse("<root><device>", "10.0.0.9"));
        Assert.Null(UpnpSearch.Parse("<!DOCTYPE r [<!ENTITY a \"b\">]><r>&a;</r>", "10.0.0.9"));
    }

    // A Raumfeld system offers each room and the devices in it: one entry per room. Other makes, and Raumfeld devices
    // without their system, stay.
    [Fact]
    public void Raumfeld_rooms_stand_for_the_devices_in_them()
    {
        UpnpSearch.Described Found(string udn, string name, string manufacturer = "Lautsprecher Teufel GmbH",
            string kind = "Digital Media Player") => UpnpSearch.Parse(Device(udn, name, manufacturer, kind), "10.0.0.9")!;
        var device = Found("uuid:0001", "Connector Küche #2");
        var room = Found("uuid:0002", "Küche", kind: "Virtual Media Player");
        var radio = Found("uuid:0003", "IRD30", "Other");
        Assert.Equal(["IRD30", "Küche"], UpnpSearch.Choices([device, room, radio, room]).Select(r => r.Name));
        Assert.Equal(["Connector Küche #2", "IRD30"], UpnpSearch.Choices([device, radio]).Select(r => r.Name));
    }
}
