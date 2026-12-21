using System.Globalization;
using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Multiroom.App;

// A gesture of a room's button or encoder (click, double click, long press, a turn) and what it does: its action,
// for volume up/down its step and for set volume its value (in %), and for the volume actions whether the room or
// its zone. A change goes at once (a moment after a slider's last move).
public sealed partial class InputGesture : ObservableObject
{
    public InputGesture(string input, string gesture, JsonElement binding, IReadOnlyList<SettingOption> actions, Action<InputGesture> changed)
    {
        Input = input; Gesture = gesture; Actions = actions; _changed = changed;
        Label = gesture switch { "click" => Loc.T("Inputs.Click"), "doubleClick" => Loc.T("Inputs.DoubleClick"), "longPress" => Loc.T("Inputs.LongPress"),
            "clockwise" => Loc.T("Inputs.TurnRight"), "counterClockwise" => Loc.T("Inputs.TurnLeft"), _ => ClientDetailViewModel.Words(gesture) };
        var action = ClientRow.Text(binding, "action") ?? "none";
        _action = actions.FirstOrDefault(a => a.Value == action) ?? actions[0];
        _amount = Math.Round((ClientRow.Number(binding, "step") ?? ClientRow.Number(binding, "value") ?? (action == "setVolume" ? .3 : .02)) * 100);
        _scope = Scopes.FirstOrDefault(s => s.Value == ClientRow.Text(binding, "scope")) ?? Scopes[0];
        _loaded = true;
    }
    public static IReadOnlyList<SettingOption> Scopes { get; } = [new("room", "Inputs.Room"), new("zone", "Inputs.Zone")];
    private readonly Action<InputGesture> _changed;
    private readonly bool _loaded;
    public string Input { get; }
    public string Gesture { get; }
    public string Label { get; }
    public IReadOnlyList<SettingOption> Actions { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesStep), nameof(UsesValue), nameof(UsesScope), nameof(AmountText))] private SettingOption _action;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AmountText))] private double _amount;
    [ObservableProperty] private SettingOption _scope;
    public bool UsesStep => Action.Value is "volumeUp" or "volumeDown";
    public bool UsesValue => Action.Value == "setVolume";
    public bool UsesScope => UsesStep || UsesValue || Action.Value == "toggleMute";
    public string AmountText => Loc.T(UsesStep ? "Inputs.Step" : "Inputs.Volume", Amount.ToString("0", CultureInfo.CurrentCulture));
    partial void OnActionChanged(SettingOption value)
    {
        if (!_loaded) return;
        if (UsesStep && Amount is < 1 or > 20) Amount = 2;
        _changed(this);
    }
    partial void OnAmountChanged(double value) { if (_loaded) _changed(this); }
    partial void OnScopeChanged(SettingOption value) { if (_loaded) _changed(this); }
    // The binding as the server takes it.
    public object Binding() => new Dictionary<string, object?>
    {
        ["action"] = Action.Value,
        ["step"] = UsesStep ? Amount / 100 : null,
        ["value"] = UsesValue ? Amount / 100 : null,
        ["scope"] = UsesScope ? Scope.Value : null,
    }.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value);
}

// A room's button or encoder (the client reports them, MATP section 57) and its gestures.
public sealed record ClientInput(string Id, string Kind, IReadOnlyList<InputGesture> Gestures)
{
    public string Title => Id;
    public string Detail => Loc.T(Kind == "encoder" ? "Inputs.Encoder" : "Inputs.Button");
}

// Buttons & encoders: shown only for a client that has any.
public sealed partial class ClientDetailViewModel
{
    public const string Buttons = "Buttons & encoders";
    public ObservableCollection<ClientInput> Inputs { get; } = [];
    private string _inputsRead = "";
    public bool HasInputs => _room?.Actual?.Inputs is { ValueKind: JsonValueKind.Array } list && list.GetArrayLength() > 0;
    private static readonly string[] ActionValues = ["none", "play", "pause", "togglePause", "stop", "next", "previous", "volumeUp", "volumeDown",
        "setVolume", "toggleMute", "standbyOn", "standbyOff", "toggleStandby", "deepSleep", "btModeRec", "btModePlay"];
    internal static string Words(string value) => value.Length == 0 ? value
        : char.ToUpperInvariant(value[0]) + System.Text.RegularExpressions.Regex.Replace(value[1..], "([a-z])([A-Z0-9])", "$1 $2").ToLowerInvariant();
    private static string ActionLabel(string value) => value switch
    {
        "none" => "Inputs.Nothing", "togglePause" => "Inputs.PlayPause", "toggleMute" => "Inputs.MuteToggle", "setVolume" => "Inputs.SetVolume",
        "standbyOn" => "Inputs.Standby", "standbyOff" => "Inputs.Wake", "toggleStandby" => "Inputs.StandbyToggle", "btModeRec" => "Inputs.BtPhone",
        "btModePlay" => "Inputs.BtHeadphones", _ when value.StartsWith("action", StringComparison.Ordinal) => Loc.T("Inputs.UserAction", value[6..]),
        _ => Words(value),
    };
    // From the room's snapshot, while none of its own changes is on its way.
    private void ApplyInputs()
    {
        var a = _room?.Actual;
        var raw = a?.Inputs is { ValueKind: JsonValueKind.Array } list ? list.GetRawText() : "";
        if (raw == _inputsRead || PendingAny("input:")) return;
        _inputsRead = raw;
        Inputs.Clear();
        if (a?.Inputs is not { ValueKind: JsonValueKind.Array } inputs) return;
        foreach (var input in inputs.EnumerateArray())
        {
            if (ClientRow.Text(input, "id") is not { } id || ClientRow.Property(input, "bindings") is not { ValueKind: JsonValueKind.Object } bindings) continue;
            var gestures = new List<InputGesture>();
            foreach (var gesture in bindings.EnumerateObject())
            {
                var current = ClientRow.Text(gesture.Value, "action") ?? "none";
                // Deep sleep only where the client has it, or to show a binding it already has. Bluetooth is offered
                // everywhere: a dongle may be added later.
                IReadOnlyList<SettingOption> actions = [.. ActionValues.Concat(Enumerable.Range(1, 10).Select(n => $"action{n}"))
                    .Where(v => v == current || v != "deepSleep" || a.DeepSleep == true)
                    .Select(v => new SettingOption(v, ActionLabel(v)))];
                gestures.Add(new InputGesture(id, gesture.Name, gesture.Value.Clone(), actions, SendInputSoon));
            }
            Inputs.Add(new ClientInput(id, ClientRow.Text(input, "kind") ?? "button", gestures));
        }
    }
    private void SendInputSoon(InputGesture gesture) => SendSoon($"input:{gesture.Input}:{gesture.Gesture}", () => execute(async (api, ct) =>
    {
        if (Client is not { } client) return;
        await api.PatchRoomInputAsync(client, gesture.Input, new Dictionary<string, object> { [gesture.Gesture] = gesture.Binding() }, ct);
    }));
}
