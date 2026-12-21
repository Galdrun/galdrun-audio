using System.Globalization;
using System.Runtime.CompilerServices;

namespace Multiroom.App.Tests;

// The tests read the app's English texts: the app follows the phone's language (Loc.SystemLanguage), so the machine's
// own must not decide.
internal static class EnglishTexts
{
    [ModuleInitializer]
    internal static void Use() => CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
}
