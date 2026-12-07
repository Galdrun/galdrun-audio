using Multiroom.Server.Web.Api;

namespace Multiroom.Server.Tests;

public sealed class QuickCommandsTests
{
    // Plain commands, said either way and politely, need no AI; anything more does.
    [Theory]
    [InlineData("pause", QuickKind.Pause, false)]
    [InlineData("Pause bitte!", QuickKind.Pause, true)]
    [InlineData("weiterspielen", QuickKind.Resume, true)]
    [InlineData("Galdrun, spiel weiter.", QuickKind.Resume, true)]
    [InlineData("resume", QuickKind.Resume, false)]
    [InlineData("stopp", QuickKind.Stop, true)]
    [InlineData("nächstes Lied", QuickKind.Next, true)]
    [InlineData("skip", QuickKind.Next, false)]
    [InlineData("zurück", QuickKind.Previous, true)]
    [InlineData("lauter", QuickKind.Louder, true)]
    [InlineData("volume down", QuickKind.Quieter, false)]
    [InlineData("stumm", QuickKind.Mute, true)]
    public void Plain_commands_are_recognised(string text, QuickKind kind, bool german)
    {
        var quick = QuickCommands.Parse(text);
        Assert.NotNull(quick);
        Assert.Equal((kind, german), (quick.Kind, quick.German));
    }

    [Theory]
    [InlineData("Lautstärke auf 30 Prozent", 0.3, true)]
    [InlineData("volume 75%", 0.75, false)]
    public void A_volume_is_read_with_its_number(string text, double volume, bool german)
    {
        var quick = QuickCommands.Parse(text);
        Assert.Equal((QuickKind.Volume, volume, german), (quick!.Kind, quick.Value!.Value, quick.German));
        Assert.Equal(german ? "Lautstärke 30 %." : "Volume 75 %.", QuickCommands.Reply(quick, quick.Value));
    }

    [Theory]
    [InlineData("play some jazz")]
    [InlineData("pause in the kitchen")]
    [InlineData("volume 300")]
    [InlineData("")]
    public void Anything_more_goes_to_the_ai(string text) => Assert.Null(QuickCommands.Parse(text));
}
