using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A Wi-Fi network the client found (scanNetworks): its name, band and signal.
public sealed record WifiNetwork(string Ssid, string Detail);
// A Bluetooth device the client found (scanBluetooth); a tap connects it as the room's headphones.
public sealed record BluetoothDevice(string Address, string Name, string Detail);

// One of the DAC's mixer controls (getDac), a value per channel: a switch, a choice or a number; read only or set by the
// room's own volume where the client says so.
public sealed partial class DacControl : ObservableObject
{
    public DacControl(JsonElement c, int channel, bool roomOwned, Action<DacControl> changed)
    {
        Name = ClientRow.Text(c, "name") ?? "";
        Channel = channel;
        var count = ClientRow.Property(c, "values") is { ValueKind: JsonValueKind.Array } v ? v.GetArrayLength() : 1;
        Label = Name + (count == 2 ? channel == 0 ? " — left" : " — right" : "");
        var type = ClientRow.Text(c, "type");
        IsSwitch = type == "boolean"; IsChoice = type == "enum"; IsNumber = !IsSwitch && !IsChoice;
        Items = ClientRow.Property(c, "items") is { ValueKind: JsonValueKind.Array } items ? [.. items.EnumerateArray().Select(x => x.GetString() ?? "")] : [];
        Minimum = ClientRow.Number(c, "min") ?? 0; Maximum = ClientRow.Number(c, "max") ?? 100; Step = Math.Max(ClientRow.Number(c, "step") ?? 1, 1);
        Locked = ClientRow.Flag(c, "readOnly") == true || roomOwned;
        Note = ClientRow.Flag(c, "readOnly") == true ? "Read only" : roomOwned ? "Set by the room's volume" : "";
        var value = ClientRow.Property(c, "values") is { ValueKind: JsonValueKind.Array } values && values.GetArrayLength() > channel ? values[channel].GetDouble() : 0;
        _value = value; _on = value != 0; _choice = (int)value;
        _changed = changed;
    }
    private readonly Action<DacControl> _changed;
    public string Name { get; }
    public int Channel { get; }
    public string Label { get; }
    public bool IsSwitch { get; }
    public bool IsChoice { get; }
    public bool IsNumber { get; }
    public IReadOnlyList<string> Items { get; }
    public double Minimum { get; }
    public double Maximum { get; }
    public double Step { get; }
    public bool Locked { get; }
    public bool Editable => !Locked;
    public string Note { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ValueText))] private double _value;
    [ObservableProperty] private bool _on;
    [ObservableProperty] private int _choice;
    public string ValueText => $"{Value:0}";
    public double Sent => IsSwitch ? (On ? 1 : 0) : IsChoice ? Choice : Math.Round(Value);
    partial void OnValueChanged(double value) => _changed(this);
    partial void OnOnChanged(bool value) => _changed(this);
    partial void OnChoiceChanged(int value) => _changed(this);
}

// The settings only the client's own web page had (client.control, relayed whole by the server and the core):
// network and Wi-Fi, Bluetooth headphones, CPU speed, SSH, the DAC and audio profile, on or off, restart.
public sealed partial class ClientDetailViewModel
{
    public const string Network = "Network", Bluetooth = "Bluetooth";
    private readonly Dictionary<string, JsonElement> _firmware = [];
    private JsonElement? FirmwareOf(string command) => _firmware.TryGetValue(command, out var value) ? value : null;
    [ObservableProperty] private string _firmwareNote = "";

    // Each read on its own: one the client does not know or refuses leaves its part out.
    private async Task ReadFirmwareAsync(MultiroomClient api, CancellationToken ct, params string[] commands)
    {
        if (Client is not { } client) return;
        var refused = new List<string>();
        foreach (var command in commands)
            try { _firmware[command] = await api.ClientControlAsync(client, command, null, ct); }
            catch (ApiException e) { _firmware.Remove(command); if (e.Status != System.Net.HttpStatusCode.ServiceUnavailable) refused.Add(e.Message); }
        FirmwareNote = string.Join("\n", refused);
        FirmwareChanged();
    }
    private Task FirmwareAsync(string command, object? parameters, params string[] reread) => execute(async (api, ct) =>
    {
        if (Client is not { } client) return;
        var answer = await api.ClientControlAsync(client, command, parameters, ct);
        if (command.StartsWith("get", StringComparison.Ordinal)) _firmware[command] = answer;
        foreach (var key in new[] { "cpu", "ssh", "dac", "bluetooth", "network" })
            if (ClientRow.Property(answer, key) is not null) _firmware["get" + char.ToUpperInvariant(key[0]) + key[1..]] = answer;
        if (reread.Length > 0) await ReadFirmwareAsync(api, ct, reread);
        else FirmwareChanged();
    });

    private bool _firmwareApplying;
    private void FirmwareChanged()
    {
        _firmwareApplying = true;
        try { ApplyNetwork(); ApplyBluetooth(); ApplyCpu(); ApplySsh(); ApplyDac(); ApplyProfile(); ApplyActive(); }
        finally { _firmwareApplying = false; }
        UpdateSummaries();
    }

    // --- Network: the device's name, Wi-Fi, and both links' addresses -----------------------------------------
    public static IReadOnlyList<SettingOption> IpModes { get; } = [new("dhcp", "Automatic (DHCP)"), new("static", "Static")];
    [ObservableProperty] private bool _hasNetwork;
    [ObservableProperty] private string _deviceName = "";
    [ObservableProperty] private string _deviceNameHint = "";
    [ObservableProperty] private IReadOnlyList<SettingOption> _wifiRadios = [];
    [ObservableProperty] private SettingOption? _wifiRadio;
    [ObservableProperty] private string _wifiSsid = "";
    [ObservableProperty] private string _wifiPassword = "";
    [ObservableProperty] private bool _wifiPasswordSet;
    [ObservableProperty] private string _wifiCountry = "";
    [ObservableProperty] private IReadOnlyList<WifiNetwork> _wifiNetworks = [];
    [ObservableProperty] private string _wifiNote = "";
    [ObservableProperty] private SettingOption? _ethMode;
    [ObservableProperty] private string _ethIp = "", _ethMask = "", _ethGateway = "", _ethDns = "";
    [ObservableProperty] private SettingOption? _wifiMode;
    [ObservableProperty] private string _wifiIp = "", _wifiMask = "", _wifiGateway = "", _wifiDns = "";
    public bool EthStatic => EthMode?.Value == "static";
    public bool WifiStatic => WifiMode?.Value == "static";
    partial void OnEthModeChanged(SettingOption? value) => OnPropertyChanged(nameof(EthStatic));
    partial void OnWifiModeChanged(SettingOption? value) => OnPropertyChanged(nameof(WifiStatic));
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SaveNetworkLabel))] private bool _confirmNetwork;
    public string SaveNetworkLabel => ConfirmNetwork ? "Sure? The client reconnects" : "Save network";
    private void ApplyNetwork()
    {
        var answer = FirmwareOf("getNetwork");
        HasNetwork = ClientRow.Flag(answer, "supported") == true;
        var n = ClientRow.Property(answer, "network");
        var device = ClientRow.Property(n, "device"); var eth = ClientRow.Property(n, "ethernet"); var wifi = ClientRow.Property(n, "wifi");
        DeviceName = ClientRow.Text(device, "name") ?? "";
        DeviceNameHint = ClientRow.Text(device, "defaultName") is { Length: > 0 } d ? $"Empty: {d}" : "";
        WifiRadios = [new("", "Automatic"), .. (ClientRow.Property(wifi, "radios") is { ValueKind: JsonValueKind.Array } radios
            ? radios.EnumerateArray().Select(r => new SettingOption(ClientRow.Text(r, "id") ?? "", $"{ClientRow.Text(r, "interface")} ({ClientRow.Text(r, "id")})")) : [])];
        WifiRadio = WifiRadios.FirstOrDefault(o => o.Value == (ClientRow.Text(wifi, "radio") ?? "")) ?? WifiRadios[0];
        WifiSsid = ClientRow.Text(wifi, "ssid") ?? "";
        WifiPasswordSet = ClientRow.Flag(wifi, "passwordSet") == true;
        WifiPassword = "";
        WifiCountry = ClientRow.Text(wifi, "country") ?? "";
        EthMode = IpModes.FirstOrDefault(o => o.Value == ClientRow.Text(eth, "ipMode")) ?? IpModes[0];
        (EthIp, EthMask, EthGateway, EthDns) = (ClientRow.Text(eth, "ip") ?? "", ClientRow.Text(eth, "netmask") ?? "", ClientRow.Text(eth, "gateway") ?? "", ClientRow.Text(eth, "dns") ?? "");
        WifiMode = IpModes.FirstOrDefault(o => o.Value == ClientRow.Text(wifi, "ipMode")) ?? IpModes[0];
        (WifiIp, WifiMask, WifiGateway, WifiDns) = (ClientRow.Text(wifi, "ip") ?? "", ClientRow.Text(wifi, "netmask") ?? "", ClientRow.Text(wifi, "gateway") ?? "", ClientRow.Text(wifi, "dns") ?? "");
        WifiNote = string.Join(" · ", new[] { ClientRow.Text(eth, "currentIp") is { Length: > 0 } e ? $"Ethernet {e}" : null,
            ClientRow.Text(wifi, "currentIp") is { Length: > 0 } w ? $"Wi-Fi {w}" : null, ClientRow.Text(wifi, "activeInterface") is { Length: > 0 } i ? $"active {i}" : null }.Where(x => x is not null));
    }
    // Asks the client to look for networks, then reads until it has them (at most 30 s, as its own page waits).
    [RelayCommand] private Task ScanWifiAsync() => execute(async (api, ct) =>
    {
        if (Client is not { } client) return;
        var scan = ClientRow.Property(await api.ClientControlAsync(client, "scanNetworks", null, ct), "scan");
        for (var i = 0; ClientRow.Flag(scan, "pending") == true && i < 30; i++)
        {
            await Task.Delay(1000, ct);
            scan = ClientRow.Property(await api.ClientControlAsync(client, "getNetworks", null, ct), "scan");
        }
        if (ClientRow.Text(scan, "error") is { Length: > 0 } error) throw new ArgumentException(error);
        var seen = new HashSet<string>();
        WifiNetworks = ClientRow.Property(scan, "networks") is { ValueKind: JsonValueKind.Array } nets
            ? [.. nets.EnumerateArray().Where(x => ClientRow.Text(x, "ssid") is { Length: > 0 } s && seen.Add(s)).Select(x => new WifiNetwork(ClientRow.Text(x, "ssid")!,
                $"{(ClientRow.Number(x, "channel") > 14 ? "5" : "2.4")} GHz · {ClientRow.Number(x, "rssi"):0} dBm" + (ClientRow.Flag(x, "secure") == false ? " · open" : "")))]
            : [];
    });
    [RelayCommand] private void PickWifi(WifiNetwork network) { WifiSsid = network.Ssid; WifiNetworks = []; }
    // The whole network as the client's page sends it; the client reconnects with it, so it asks once more.
    [RelayCommand] private Task SaveNetworkAsync()
    {
        if (!ConfirmNetwork) { ConfirmNetwork = true; return Task.CompletedTask; }
        ConfirmNetwork = false;
        var n = ClientRow.Property(FirmwareOf("getNetwork"), "network");
        var wifi = ClientRow.Property(n, "wifi");
        var bssid = WifiSsid == (ClientRow.Text(wifi, "ssid") ?? "") ? ClientRow.Text(wifi, "bssid") ?? "" : "";
        object Address(SettingOption? mode, string ip, string mask, string gateway, string dns) => new { ipMode = mode?.Value ?? "dhcp", ip = ip.Trim(), netmask = mask.Trim(), gateway = gateway.Trim(), dns = dns.Trim() };
        var body = new
        {
            device = new { name = DeviceName.Trim() },
            ethernet = Merge(Address(EthMode, EthIp, EthMask, EthGateway, EthDns), new { speedMbps = ClientRow.Text(ClientRow.Property(n, "ethernet"), "speedMbps") ?? "auto" }),
            wifi = Merge(Address(WifiMode, WifiIp, WifiMask, WifiGateway, WifiDns),
                new { radio = WifiRadio?.Value ?? "", ssid = WifiSsid, bssid, password = WifiPassword, clearPassword = false, country = WifiCountry.Trim() }),
        };
        WifiPassword = "";
        return FirmwareAsync("setNetwork", body);
    }
    private static Dictionary<string, object> Merge(object a, object b)
    {
        var merged = new Dictionary<string, object>();
        foreach (var part in new[] { a, b })
            foreach (var p in part.GetType().GetProperties()) merged[p.Name] = p.GetValue(part)!;
        return merged;
    }

    // --- Bluetooth: headphones the room plays to, and pairing for a phone --------------------------------------
    [ObservableProperty] private bool _hasBluetoothHeadphones;
    [ObservableProperty] private string _bluetoothState = "";
    [ObservableProperty] private string _headphones = "";
    [ObservableProperty] private bool _hasHeadphones;
    [ObservableProperty] private bool _headphonesBusy;
    [ObservableProperty] private IReadOnlyList<BluetoothDevice> _bluetoothDevices = [];
    private void ApplyBluetooth()
    {
        var b = ClientRow.Property(FirmwareOf("getBluetooth"), "bluetooth");
        HasBluetoothHeadphones = b is not null;
        BluetoothState = ClientRow.Flag(b, "pairing") == true ? "Pairing is open: a phone can connect now" : "Pairing is closed";
        var h = ClientRow.Property(b, "headphones");
        HasHeadphones = h is not null;
        Headphones = h is not null ? (ClientRow.Flag(h, "playing") == true ? "Playing to " : "Connecting to ") + (ClientRow.Text(h, "name") ?? ClientRow.Text(h, "address"))
            : ClientRow.Flag(b, "scanning") == true ? "Searching…" : "None";
        HeadphonesBusy = ClientRow.Flag(b, "busy") == true;
        BluetoothDevices = ClientRow.Property(b, "devices") is { ValueKind: JsonValueKind.Array } devices
            ? [.. devices.EnumerateArray().Select(d => new BluetoothDevice(ClientRow.Text(d, "address") ?? "", ClientRow.Text(d, "name") ?? ClientRow.Text(d, "address") ?? "",
                ClientRow.Number(d, "rssi") is { } rssi ? $"{rssi:0} dBm" : ""))]
            : [];
        // While it searches or connects, read again each second (only while its page shows).
        if (IsBluetooth && (ClientRow.Flag(b, "busy") == true || ClientRow.Flag(b, "scanning") == true)) BluetoothPoll.Start(TimeSpan.FromSeconds(1));
        else BluetoothPoll.Stop();
    }
    private UiTimer BluetoothPoll => _bluetoothPollTimer ??= new UiTimer(() => _ = execute((api, ct) => ReadFirmwareAsync(api, ct, "getBluetooth")));
    private UiTimer? _bluetoothPollTimer;
    [RelayCommand] private Task PairBluetooth() => FirmwareAsync("pairBluetooth", null);
    [RelayCommand] private Task ScanBluetooth() { BluetoothDevices = []; return FirmwareAsync("scanBluetooth", null); }
    [RelayCommand] private Task ConnectHeadphones(BluetoothDevice device) => FirmwareAsync("setBluetoothHeadphones", new { address = device.Address });
    [RelayCommand] private Task DisconnectHeadphones() => FirmwareAsync("setBluetoothHeadphones", new { address = (string?)null });

    // --- CPU, SSH, on or off, restart (Device) ------------------------------------------------------------------
    [ObservableProperty] private IReadOnlyList<SettingOption> _cpuSpeeds = [];
    [ObservableProperty] private SettingOption? _cpuSpeed;
    [ObservableProperty] private string _cpuNote = "";
    private void ApplyCpu()
    {
        var answer = FirmwareOf("getCpu");
        var cpu = ClientRow.Property(answer, "cpu");
        var defaultMhz = ClientRow.Number(cpu, "defaultMhz");
        CpuSpeeds = ClientRow.Flag(answer, "supported") == true && ClientRow.Property(cpu, "frequenciesMhz") is { ValueKind: JsonValueKind.Array } f
            ? [.. f.EnumerateArray().Select(x => x.GetDouble()).Select(mhz => new SettingOption($"{mhz:0}", $"{mhz:0} MHz" + (mhz == defaultMhz ? " ·" : "")))]
            : [];
        CpuSpeed = ClientRow.Flag(cpu, "configured") == false ? null : CpuSpeeds.FirstOrDefault(o => o.Value == $"{ClientRow.Number(cpu, "mhz"):0}");
        CpuNote = cpu is null ? "" : $"Running at {ClientRow.Number(cpu, "currentMhz"):0} MHz" + (ClientRow.Flag(cpu, "configured") == false ? $"; the firmware decides ({ClientRow.Text(cpu, "governor")})" : "")
            + (defaultMhz is { } d ? $" · default {d:0} MHz" : "");
    }
    partial void OnCpuSpeedChanged(SettingOption? value) { if (!_firmwareApplying && value is not null) _ = FirmwareAsync("setCpu", new { mhz = int.Parse(value.Value, System.Globalization.CultureInfo.InvariantCulture) }); }

    [ObservableProperty] private bool _hasSsh;
    [ObservableProperty] private bool _sshOn;
    [ObservableProperty] private string _sshState = "";
    [ObservableProperty] private bool _sshPasswordSet;
    [ObservableProperty] private string _sshCurrent = "", _sshPassword = "", _sshRepeat = "";
    private void ApplySsh()
    {
        var answer = FirmwareOf("getSsh");
        HasSsh = ClientRow.Flag(answer, "supported") == true;
        var ssh = ClientRow.Property(answer, "ssh");
        SshOn = ClientRow.Flag(ssh, "enabled") == true;
        SshPasswordSet = ClientRow.Flag(ssh, "passwordSet") == true;
        SshState = !SshOn ? "SSH is off" : ClientRow.Flag(ssh, "running") == true ? $"On: ssh {ClientRow.Text(ssh, "user") ?? "root"}@{Row?.Address.Split(' ')[0]}" : "On, starting";
    }
    // On or off, and a password: the current one is needed to change it, a new one to switch on the first time.
    partial void OnSshOnChanged(bool value) { if (!_firmwareApplying) _ = SetSshAsync(value); }
    [RelayCommand] private Task SaveSshPassword() => SetSshAsync(SshOn);
    private Task SetSshAsync(bool enabled)
    {
        if (SshPassword != SshRepeat) return execute((_, _) => throw new ArgumentException("The new passwords differ."));
        if (enabled && !SshPasswordSet && SshPassword.Length == 0) return execute((_, _) => throw new ArgumentException("Choose a password to switch SSH on."));
        var body = new Dictionary<string, object> { ["enabled"] = enabled };
        if (SshPasswordSet) body["currentPassword"] = SshCurrent;
        if (SshPassword.Length > 0) body["password"] = SshPassword;
        SshCurrent = SshPassword = SshRepeat = "";
        return FirmwareAsync("setSsh", body);
    }

    [ObservableProperty] private bool _clientActive = true;
    private void ApplyActive()
    {
        if (FirmwareOf("getActive") is { } a) ClientActive = ClientRow.Flag(a, "active") != false;
    }
    partial void OnClientActiveChanged(bool value) { if (!_firmwareApplying) _ = FirmwareAsync("setActive", new { active = value }, "getActive"); }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RestartLabel))] private bool _confirmRestart;
    public string RestartLabel => ConfirmRestart ? "Sure? Restart" : "Restart the client";
    [RelayCommand] private Task RestartClientAsync()
    {
        if (!ConfirmRestart) { ConfirmRestart = true; return Task.CompletedTask; }
        ConfirmRestart = false;
        return FirmwareAsync("restart", null);
    }

    // --- DAC and audio profile (Audio) --------------------------------------------------------------------------
    public ObservableCollection<DacControl> DacControls { get; } = [];
    [ObservableProperty] private string _dacName = "";
    private string _dacCard = "";
    private void ApplyDac()
    {
        if (Pending("dac")) return;
        var answer = FirmwareOf("getDac");
        var dac = ClientRow.Property(answer, "dac");
        DacControls.Clear();
        DacName = ClientRow.Flag(answer, "supported") == true && dac is not null ? $"{ClientRow.Text(dac, "codec")}" : "";
        _dacCard = ClientRow.Text(dac, "card") ?? "";
        var roomVolume = ClientRow.Flag(answer, "roomVolume") == true;
        var roomControls = ClientRow.Property(answer, "roomVolumeControls") is { ValueKind: JsonValueKind.Array } rc && rc.GetArrayLength() > 0
            ? rc.EnumerateArray().Select(x => x.GetString()).ToHashSet() : ["Master Playback Volume", "Master Playback Switch"];
        if (ClientRow.Property(dac, "controls") is { ValueKind: JsonValueKind.Array } controls)
            foreach (var c in controls.EnumerateArray())
            {
                var count = ClientRow.Property(c, "values") is { ValueKind: JsonValueKind.Array } v ? v.GetArrayLength() : 0;
                for (var channel = 0; channel < count; channel++)
                    DacControls.Add(new DacControl(c.Clone(), channel, roomVolume && roomControls.Contains(ClientRow.Text(c, "name")), SendDacSoon));
            }
        OnPropertyChanged(nameof(HasDac));
    }
    public bool HasDac => DacName.Length > 0;
    // The control changed with all its channels, a moment after the last move.
    private void SendDacSoon(DacControl changed)
    {
        if (_firmwareApplying) return;
        SendSoon("dac", () =>
        {
            var controls = new Dictionary<string, double[]> { [changed.Name] = [.. DacControls.Where(c => c.Name == changed.Name).OrderBy(c => c.Channel).Select(c => c.Sent)] };
            return FirmwareAsync("setDac", _dacCard.Length > 0 ? new { card = _dacCard, controls } : controls);
        });
    }
    [RelayCommand] private Task ResetDac() => FirmwareAsync("resetDac", _dacCard.Length > 0 ? new { card = _dacCard } : null, "getDac");

    [ObservableProperty] private IReadOnlyList<SettingOption> _audioProfiles = [];
    [ObservableProperty] private SettingOption? _audioProfile;
    [ObservableProperty] private string _audioProfileNote = "";
    public bool HasAudioProfile => AudioProfiles.Count > 0;
    private void ApplyProfile()
    {
        var answer = FirmwareOf("getAudioProfile");
        AudioProfiles = ClientRow.Flag(answer, "supported") == true && ClientRow.Property(answer, "profiles") is { ValueKind: JsonValueKind.Array } p
            ? [.. p.EnumerateArray().Select(x => new SettingOption(ClientRow.Text(x, "id") ?? "", ClientRow.Text(x, "name") ?? ""))] : [];
        AudioProfile = AudioProfiles.FirstOrDefault(o => o.Value == ClientRow.Text(answer, "profile"));
        AudioProfileNote = ClientRow.Flag(answer, "rebootRequired") == true ? "Restart the client for it to take effect." : "";
        OnPropertyChanged(nameof(HasAudioProfile));
    }
    [RelayCommand] private Task ApplyAudioProfile() => AudioProfile is null ? Task.CompletedTask : FirmwareAsync("setAudioProfile", new { profile = AudioProfile.Value }, "getAudioProfile");
}
