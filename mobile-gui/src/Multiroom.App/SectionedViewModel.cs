using System.Globalization;
using Avalonia.Data.Converters;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A settings page made of sections, as a client's page (Settings, Providers): an overview of rows, a section opened as
// a page of its own (back closes it), the page's heading following it. A value moved on a slider goes a moment after
// the last move (SendSoon).
public abstract partial class SectionedViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute,
    Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null) : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    protected Func<Func<MultiroomClient, CancellationToken, Task>, Task> Execute { get; } = execute;
    // What only reads or waits (a page's values, a sign-in, a scan): it ends with the page, and unlike Execute it keeps
    // no other request waiting. A wait inside Execute stopped play and the volume for as long as it took.
    protected Func<Func<MultiroomClient, CancellationToken, Task>, Task> Query { get; } = read ?? execute;
    public abstract string Title { get; }
    public IReadOnlyList<ClientSection> Sections { get; protected init; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsOverview), nameof(Heading), nameof(SectionIcon))] private string? _section;
    public bool IsOverview => Section is null;
    public virtual string Heading => Section is null ? Title : Sections.FirstOrDefault(s => s.Key == Section)?.Title ?? Section;
    public string SectionIcon => Sections.FirstOrDefault(s => s.Key == Section)?.Icon ?? "";
    [RelayCommand] private void OpenSection(string key) { Section = key; OnSectionOpened(key); }
    protected virtual void OnSectionOpened(string key) { }
    // Read what the page shows, when it opens: a spinner over the page meanwhile.
    [ObservableProperty] private bool _isLoading;
    public async Task LoadAsync()
    {
        IsLoading = true;
        try { await ReadAsync(); }
        finally { IsLoading = false; }
    }
    protected abstract Task ReadAsync();

    // A choice sent at once, then the page's values read again: only after the last one of its group under way, as the values read
    // after an earlier one do not have the later choices yet and set them back for a moment.
    private readonly Dictionary<string, int> _choices = [];
    protected async Task ChooseAsync(string group, Func<MultiroomClient, CancellationToken, Task> send, Func<MultiroomClient, CancellationToken, Task> reread)
    {
        _choices[group] = _choices.GetValueOrDefault(group) + 1;
        try
        {
            await Execute(async (api, ct) =>
            {
                try { await send(api, ct); }
                finally { if (_choices[group] == 1) await reread(api, ct); }
            });
        }
        finally { _choices[group]--; }
    }

    public TimeSpan SendDelay { get; set; } = TimeSpan.FromMilliseconds(600);
    private readonly Dictionary<string, IDisposable> _sends = [];
    private readonly Dictionary<string, long> _heldUntil = [];
    // Waiting to go, and a moment after it went: snapshots read before the server took the value carry the old one.
    protected bool Pending(string key) => _sends.ContainsKey(key) || _heldUntil.TryGetValue(key, out var until) && Environment.TickCount64 < until;
    // Sent and answered: what the server reads back may show at once (a refused value goes back to the server's).
    protected void Settled(string key) => _heldUntil.Remove(key);
    protected void SendSoon(string key, Func<Task> send)
    {
        if (SendDelay <= TimeSpan.Zero) { _ = send(); return; }
        _heldUntil[key] = Environment.TickCount64 + (long)(SendDelay + LatestValue.Hold + TimeSpan.FromSeconds(1)).TotalMilliseconds;
        if (_sends.Remove(key, out var waiting)) waiting.Dispose();
        _sends[key] = Avalonia.Threading.DispatcherTimer.RunOnce(() => { _sends.Remove(key); _ = send(); }, SendDelay);
    }
}

// True where the bound section is the parameter: a section's content shows while it is open.
public sealed class SectionIs : IValueConverter
{
    public static readonly SectionIs Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, parameter);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

// A value on a slider with - and + for single steps (a setting with a range): what is set, Step at a time.
public sealed partial class StepValue(string label, double minimum, double maximum, double step, string unit, Action<StepValue>? changed = null, string hint = "") : ObservableObject
{
    public string Label { get; } = label;
    public double Minimum { get; } = minimum;
    public double Maximum { get; } = maximum;
    public double Step { get; } = step;
    public string Unit { get; } = unit;
    public string Hint { get; } = hint;
    public bool HasHint => Hint.Length > 0;
    public string Key { get; init; } = label;
    internal bool Loading { get; set; }
    // Until the server's value is in, nothing is sent: a slider clamps a value outside its range as soon as it is
    // bound, which is no one's change (it sent the defaults of a page never touched over the server's settings).
    private bool _loaded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Text))] private double _value = minimum;
    public string Text => $"{Value.ToString(Step < 1 ? "0.#" : "0", CultureInfo.CurrentCulture)} {Unit}".TrimEnd();
    partial void OnValueChanged(double value) { if (!Loading && _loaded) changed?.Invoke(this); }
    internal void Load(double value) { Loading = true; Value = Math.Clamp(value, Minimum, Maximum); Loading = false; _loaded = true; }
    [RelayCommand] private void Down() => Value = Math.Clamp(Math.Round((Value - Step) / Step) * Step, Minimum, Maximum);
    [RelayCommand] private void Up() => Value = Math.Clamp(Math.Round((Value + Step) / Step) * Step, Minimum, Maximum);
}
