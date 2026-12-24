using System.Globalization;
using System.Text.Json;

namespace Multiroom.App;

// The app's texts in the chosen language. Each language is one file, Lang/<code>.json (embedded): a flat object of
// key → text, "_name" its own name for the language picker. A key missing in a language falls back to English, a key
// missing there to the key itself. A new language is one more file: copy en.json, translate its texts.
// Texts with {0}… are formats (T(key, args)).
public sealed class Loc
{
    public const string English = "en";
    public sealed record Language(string Code, string Name);

    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Files = Load();
    private static IReadOnlyDictionary<string, string> _texts = Files[English];
    // The languages there are files for, English first, then by name.
    public static IReadOnlyList<Language> Languages { get; } = Files
        .Select(f => new Language(f.Key, f.Value.GetValueOrDefault("_name") ?? f.Key))
        .OrderBy(l => l.Code != English).ThenBy(l => l.Name, StringComparer.CurrentCulture).ToArray();
    public static string Current { get; private set; } = English;
    // The language's culture, for names such as the days of the week.
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Current);

    public static string T(string key) => _texts.TryGetValue(key, out var text) || Files[English].TryGetValue(key, out text) ? text : key;
    public static string T(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    // The key's text in every language (what was once saved by its text is found again).
    internal static IEnumerable<string> InAll(string key) => Files.Values.Select(texts => texts.GetValueOrDefault(key)).OfType<string>();

    // The phone's language where there is a file for it, otherwise English.
    public static string SystemLanguage(CultureInfo? culture = null)
    {
        var code = (culture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName;
        return Files.ContainsKey(code) ? code : English;
    }
    public static void Use(string code)
    {
        if (!Files.TryGetValue(code, out var texts)) { code = English; texts = Files[English]; }
        if (code == Current) return;
        Current = code;
        _texts = texts;
        lock (Watchers)
        {
            Watchers.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var watcher in Watchers.ToArray()) if (watcher.TryGetTarget(out var changed)) changed();
        }
    }
    // Called after the language changed: the XAML's texts (Tr) and view models raising their texts again. Held weakly,
    // so a row or a page's model is not kept alive by it: the caller keeps the action as long as it is wanted (a Tr
    // binding in its subscription, a view model in a field).
    private static readonly List<WeakReference<Action>> Watchers = [];
    public static void Watch(Action changed) { lock (Watchers) Watchers.Add(new(changed)); }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> Load()
    {
        var assembly = typeof(Loc).Assembly;
        var files = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Lang/", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var json = JsonDocument.Parse(stream);
            files[name[5..^5]] = json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "");
        }
        return files;
    }
}

// A bound value in a text of the language: ConverterParameter is the text's key, {0} the value (StringFormat's
// localized form).
public sealed class Fmt : Avalonia.Data.Converters.IValueConverter
{
    public static readonly Fmt Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Loc.T((string)parameter!, value);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

// An id shown in the language: ConverterParameter is the keys' prefix (Page., Kind.), the bound id the rest. Empty stays
// empty.
public sealed class LocKey : Avalonia.Data.Converters.IValueConverter
{
    public static readonly LocKey Instance = new();
    public static readonly PageName Page = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } id ? Loc.T((string)parameter! + id) : value ?? "";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

// A page's name in the menu: its id, then the shell's language (only so that it is read again when that changes).
public sealed class PageName : Avalonia.Data.Converters.IMultiValueConverter
{
    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Count > 0 && values[0] is string page ? Loc.T("Page." + page) : "";
}

// {vm:Tr Key} in XAML: the key's text, changing with the language.
public sealed class TrExtension(string key)
{
    public string Key { get; } = key;
    public object ProvideValue(IServiceProvider services) => Avalonia.AvaloniaObjectExtensions.ToBinding(new Text(Key));

    private sealed class Text(string key) : IObservable<string>
    {
        public IDisposable Subscribe(IObserver<string> observer)
        {
            var subscription = new Subscription(observer, key);
            Loc.Watch(subscription.Changed);
            observer.OnNext(Loc.T(key));
            return subscription;
        }
    }
    private sealed class Subscription : IDisposable
    {
        private IObserver<string>? _observer;
        public Action Changed { get; }
        public Subscription(IObserver<string> observer, string key)
        {
            _observer = observer;
            Changed = () => _observer?.OnNext(Loc.T(key));
        }
        public void Dispose() => _observer = null;
    }
}
