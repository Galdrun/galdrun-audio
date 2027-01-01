using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Multiroom.App.Api;

namespace Multiroom.App;

// The demo's music: invented artists, albums, songs and stations (no real ones, no recordings) and their covers, drawn
// here from the item's number.
internal static class DemoMusic
{
    public const string Library = "local", Radio = "webradio";
    public sealed record Record(Album Album, string Genre, IReadOnlyList<Track> Tracks);

    public static IReadOnlyList<Record> Albums { get; } =
    [
        Make(1, "Hafenlichter", "Mira Tollund", 2021, "Pop", "Erste Fähre", "Salz im Haar", "Möwenfunk", "Laternen am Kai", "Bis zur Boje"),
        Make(2, "Paper Weather", "The Folded Maps", 2018, "Indie", "Cloud on a String", "Crease", "Seven Small Umbrellas", "North of the Margin", "Rain Check"),
        Make(3, "Kupfer und Klee", "Quartett Ahornweg", 2015, "Jazz", "Halb acht im Hof", "Kupfer", "Walzer für den Nachbarn", "Klee", "Letzte Runde"),
        Make(4, "Slow Satellites", "Ovel Nine", 2023, "Electronic", "Perigee", "Soft Signal", "Dust Antenna", "Blue Telemetry", "Re-entry"),
        Make(5, "Zimmer mit Garten", "Mira Tollund", 2024, "Pop", "Fenster auf", "Tomaten im September", "Gießkanne", "Unterm Nussbaum", "Gute Nacht, Igel"),
        Make(6, "Nine Quiet Rooms", "Edda Varnholt", 2012, "Classical", "Room I: Dawn", "Room II: Staircase", "Room III: Library", "Room IV: Rain", "Room V: Lamp"),
    ];
    public static IReadOnlyList<Track> Tracks { get; } = [.. Albums.SelectMany(a => a.Tracks)];
    public static IReadOnlyList<Artist> Artists { get; } = [.. Albums.GroupBy(a => a.Album.Artist!).Select((g, i) =>
        new Artist(Library, $"artist:{i + 1}", g.Key) { ArtworkId = g.First().Album.ArtworkId }).OrderBy(a => a.Name, StringComparer.Ordinal)];
    public static IReadOnlyList<RadioStation> Stations { get; } =
    [
        new(Radio, "station:1", "Radio Morgentau", "Pop") { ArtworkId = "demo:7" },
        new(Radio, "station:2", "Nachtzug FM", "Jazz") { ArtworkId = "demo:8" },
        new(Radio, "station:3", "Pixelwelle", "Electronic") { ArtworkId = "demo:9" },
    ];

    private static Record Make(int number, string title, string artist, int year, string genre, params string[] songs)
    {
        var artwork = $"demo:{number}";
        return new(new Album(Library, $"album:{number}", title, artist, year) { ArtworkId = artwork }, genre,
            [.. songs.Select((song, i) => new Track(Library, $"track:{number}-{i + 1}", song, artist, title,
                TimeSpan.FromSeconds(150 + (number * 37 + i * 53) % 130)) { ArtworkId = artwork })]);
    }

    // A cover by its artworkId, as a PNG of that many pixels a side; null for none of these.
    public static byte[]? Cover(string artwork, int size) =>
        artwork.StartsWith("demo:", StringComparison.Ordinal) && int.TryParse(artwork.AsSpan(5), out var number) ? Png(size, (x, y) => Paint(number, x, y)) : null;

    // Background, shape and accent colour.
    private static readonly (int Back, int Shape, int Accent)[] Colours =
    [
        (0x17384A, 0xF2B86B, 0x3E7C8C), (0xD9CDB8, 0x3F5E7A, 0xC4634F), (0x2E4636, 0xC98B4E, 0x86A873), (0x1B1B3A, 0x8E7CC3, 0xE6E1F5),
        (0xF0DFA8, 0x5E8C4A, 0xD96C47), (0x3B3440, 0xCFC3D6, 0x8A6F8F), (0xBFE0D6, 0xF28F6B, 0x2F6F6D), (0x141B2D, 0xE8D27A, 0x4A5D8F), (0x2B2B2B, 0x6BE3C1, 0xE36BA0),
    ];
    // One point (0 to 1 from the top left) of a cover.
    private static int Paint(int number, double x, double y)
    {
        var (back, shape, accent) = Colours[(number - 1) % Colours.Length];
        double From(double cx, double cy) => Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
        switch ((number - 1) % 9)
        {
            case 0: // A sun over water.
                if (y > .62 + .012 * Math.Sin(x * 40)) return (int)(y * 28) % 2 == 0 ? accent : back;
                return From(.5, .5) < .22 ? shape : back;
            case 1: // Folded paper.
                return x + y < .7 ? shape : x - y > .25 ? accent : back;
            case 2: // Leaves.
                return From(.38, .5) < .25 && From(.62, .5) < .25 ? shape : From(.5, .38) < .25 && From(.5, .62) < .25 ? accent : back;
            case 3: // A planet and its orbits.
                var ring = From(.5, .5);
                return ring < .13 || From(.78, .36) < .035 ? shape : Math.Abs(ring - .31) < .006 || Math.Abs(ring - .42) < .006 ? accent : back;
            case 4: // Hills in the sun.
                return y > .72 + .08 * Math.Sin(x * 6) ? shape : From(.7, .3) < .12 ? accent : back;
            case 5: // Nine rooms.
                var (column, row) = ((int)(x * 3), (int)(y * 3));
                return x * 3 % 1 is < .12 or > .88 || y * 3 % 1 is < .12 or > .88 ? back : (column + row) % 2 == 0 ? shape : accent;
            case 6: // Drops.
                return From(.5, .58) < .2 ? shape : From(.28, .3) < .09 || From(.72, .28) < .06 ? accent : back;
            case 7: // A moon over rails.
                return From(.62, .32) < .17 && From(.7, .28) > .15 ? shape : y > .7 && (int)(x * 24) % 3 == 0 ? accent : back;
            default: // A wave of bars.
                var bar = (int)(x * 12);
                return x * 12 % 1 < .7 && Math.Abs(y - .5) < .08 + .26 * Math.Abs(Math.Sin(bar * .8)) ? bar % 3 == 0 ? accent : shape : back;
        }
    }

    // An RGB picture, each pixel the mean of four points.
    private static byte[] Png(int size, Func<double, double, int> paint)
    {
        var rows = new byte[size * (size * 3 + 1)]; // Each row after its filter byte (none).
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                int r = 0, g = 0, b = 0;
                for (var i = 0; i < 4; i++)
                {
                    var colour = paint((x + .25 + i % 2 * .5) / size, (y + .25 + i / 2 * .5) / size);
                    r += colour >> 16; g += colour >> 8 & 255; b += colour & 255;
                }
                var at = y * (size * 3 + 1) + 1 + x * 3;
                (rows[at], rows[at + 1], rows[at + 2]) = ((byte)(r / 4), (byte)(g / 4), (byte)(b / 4));
            }
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(rows);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, size); BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), size);
        header[8] = 8; header[9] = 2; // 8 bits, RGB.
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        Chunk(png, "IHDR", header); Chunk(png, "IDAT", packed.ToArray()); Chunk(png, "IEND", []);
        return png.ToArray();
    }
    private static void Chunk(Stream png, string type, byte[] data)
    {
        byte[] named = [.. Encoding.ASCII.GetBytes(type), .. data];
        var crc = uint.MaxValue;
        foreach (var value in named)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        var number = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length); png.Write(number);
        png.Write(named);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc); png.Write(number);
    }
}
