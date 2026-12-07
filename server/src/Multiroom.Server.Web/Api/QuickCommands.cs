using System.Globalization;
using System.Text.RegularExpressions;

namespace Multiroom.Server.Web.Api;

public enum QuickKind
{
    Pause,
    Resume,
    Stop,
    Next,
    Previous,
    Louder,
    Quieter,
    Volume,
    Mute,
    Unmute,
}

// A command so plain it needs no AI: pause, go on, stop, next, back, louder, quieter, a volume, mute. German says
// whether it was said in German (the answer is then German too). Value is a volume from 0 to 1.
public sealed record QuickCommand(QuickKind Kind, bool German, double? Value = null);

// The agent's shortcut (ApiEndpoint.CommandAsync): a command of one of these words, in English or German, runs at once
// on the command's zone instead of asking the AI, which takes seconds a round. Anything more goes to the AI.
public static partial class QuickCommands
{
    public const double Step = 0.1;

    private static readonly Dictionary<string, (QuickKind Kind, bool German)> Words = new(StringComparer.Ordinal)
    {
        ["pause"] = (QuickKind.Pause, false), ["pausieren"] = (QuickKind.Pause, true), ["pausiere"] = (QuickKind.Pause, true),
        ["anhalten"] = (QuickKind.Pause, true), ["halt"] = (QuickKind.Pause, true), ["pause machen"] = (QuickKind.Pause, true),
        ["resume"] = (QuickKind.Resume, false), ["continue"] = (QuickKind.Resume, false), ["play"] = (QuickKind.Resume, false),
        ["keep playing"] = (QuickKind.Resume, false), ["go on"] = (QuickKind.Resume, false),
        ["weiter"] = (QuickKind.Resume, true), ["weiterspielen"] = (QuickKind.Resume, true), ["weiter spielen"] = (QuickKind.Resume, true),
        ["spiel weiter"] = (QuickKind.Resume, true), ["fortsetzen"] = (QuickKind.Resume, true), ["fortfahren"] = (QuickKind.Resume, true),
        ["abspielen"] = (QuickKind.Resume, true), ["spielen"] = (QuickKind.Resume, true), ["los"] = (QuickKind.Resume, true),
        ["stop"] = (QuickKind.Stop, false), ["stopp"] = (QuickKind.Stop, true), ["stoppen"] = (QuickKind.Stop, true),
        ["aufhören"] = (QuickKind.Stop, true), ["beenden"] = (QuickKind.Stop, true),
        ["next"] = (QuickKind.Next, false), ["skip"] = (QuickKind.Next, false), ["next song"] = (QuickKind.Next, false),
        ["next track"] = (QuickKind.Next, false), ["nächster"] = (QuickKind.Next, true), ["nächstes"] = (QuickKind.Next, true),
        ["nächstes lied"] = (QuickKind.Next, true), ["nächster titel"] = (QuickKind.Next, true), ["nächster song"] = (QuickKind.Next, true),
        ["nächstes kapitel"] = (QuickKind.Next, true), ["überspringen"] = (QuickKind.Next, true),
        ["previous"] = (QuickKind.Previous, false), ["back"] = (QuickKind.Previous, false), ["previous song"] = (QuickKind.Previous, false),
        ["zurück"] = (QuickKind.Previous, true), ["vorheriger"] = (QuickKind.Previous, true), ["vorheriges"] = (QuickKind.Previous, true),
        ["voriges lied"] = (QuickKind.Previous, true), ["vorheriges lied"] = (QuickKind.Previous, true), ["vorheriger titel"] = (QuickKind.Previous, true),
        ["louder"] = (QuickKind.Louder, false), ["volume up"] = (QuickKind.Louder, false), ["turn it up"] = (QuickKind.Louder, false),
        ["lauter"] = (QuickKind.Louder, true), ["lauter machen"] = (QuickKind.Louder, true), ["mach lauter"] = (QuickKind.Louder, true),
        ["quieter"] = (QuickKind.Quieter, false), ["softer"] = (QuickKind.Quieter, false), ["volume down"] = (QuickKind.Quieter, false),
        ["turn it down"] = (QuickKind.Quieter, false), ["leiser"] = (QuickKind.Quieter, true), ["leiser machen"] = (QuickKind.Quieter, true),
        ["mach leiser"] = (QuickKind.Quieter, true),
        ["mute"] = (QuickKind.Mute, false), ["stumm"] = (QuickKind.Mute, true), ["stummschalten"] = (QuickKind.Mute, true),
        ["ton aus"] = (QuickKind.Mute, true),
        ["unmute"] = (QuickKind.Unmute, false), ["ton an"] = (QuickKind.Unmute, true), ["stummschaltung aus"] = (QuickKind.Unmute, true),
    };

    // Politeness and the system's name around a command change nothing.
    private static readonly string[] Filler = ["bitte", "please", "galdrun", "hey", "ok", "okay", "mal", "jetzt", "now"];
    // A word that is German, so a word both languages share ("pause", "stop") is answered in German.
    private static readonly string[] GermanFiller = ["bitte", "mal", "jetzt"];

    public static QuickCommand? Parse(string text)
    {
        var words = Normalize(text, out var german);
        if (words.Length == 0)
            return null;
        if (Words.TryGetValue(words, out var found))
            return new QuickCommand(found.Kind, found.German || german);
        if (VolumeTo().Match(words) is { Success: true } volume &&
            int.TryParse(volume.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) && percent <= 100)
            return new QuickCommand(QuickKind.Volume, volume.Groups["de"].Success || german, percent / 100.0);
        return null;
    }

    private static string Normalize(string text, out bool german)
    {
        var lowered = text.Trim().ToLowerInvariant();
        var all = Punctuation().Replace(lowered, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        german = all.Any(GermanFiller.Contains);
        return string.Join(' ', all.Where(w => !Filler.Contains(w)));
    }

    // What the answer says: short, in the command's language.
    public static string Reply(QuickCommand command, double? volume) => (command.Kind, command.German) switch
    {
        (QuickKind.Pause, true) => "Pausiert.",
        (QuickKind.Pause, false) => "Paused.",
        (QuickKind.Resume, true) => "Spielt weiter.",
        (QuickKind.Resume, false) => "Playing.",
        (QuickKind.Stop, true) => "Gestoppt.",
        (QuickKind.Stop, false) => "Stopped.",
        (QuickKind.Next, true) => "Nächstes.",
        (QuickKind.Next, false) => "Next.",
        (QuickKind.Previous, true) => "Zurück.",
        (QuickKind.Previous, false) => "Back.",
        (QuickKind.Mute, true) => "Stumm.",
        (QuickKind.Mute, false) => "Muted.",
        (QuickKind.Unmute, true) => "Ton an.",
        (QuickKind.Unmute, false) => "Unmuted.",
        (_, true) => $"Lautstärke {Math.Round((volume ?? 0) * 100):0} %.",
        _ => $"Volume {Math.Round((volume ?? 0) * 100):0} %.",
    };

    [GeneratedRegex(@"[^\p{L}\p{N}%]+")]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"^(?:(?<de>lautstärke)|volume|vol)(?: (?:auf|to|at))? (?<n>\d{1,3})(?: ?%| prozent| percent)?$")]
    private static partial Regex VolumeTo();
}
