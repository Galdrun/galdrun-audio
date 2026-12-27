using System.Globalization;
using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A Wi-Fi network the client found (scanNetworks): its name, band and signal.
public sealed record WifiNetwork(string Ssid, string Detail);
// One access point of a network the scan found.
public sealed record WifiAp(string Ssid, string Bssid, int Channel, int Rssi);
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
        Label = Name + (count == 2 ? Loc.T(channel == 0 ? "Fw.Left" : "Fw.Right") : "");
        var type = ClientRow.Text(c, "type");
        IsSwitch = type == "boolean"; IsChoice = type == "enum"; IsNumber = !IsSwitch && !IsChoice;
        Items = ClientRow.Property(c, "items") is { ValueKind: JsonValueKind.Array } items ? [.. items.EnumerateArray().Select(x => x.GetString() ?? "")] : [];
        Minimum = ClientRow.Number(c, "min") ?? 0; Maximum = ClientRow.Number(c, "max") ?? 100; Step = Math.Max(ClientRow.Number(c, "step") ?? 1, 1);
        Locked = ClientRow.Flag(c, "readOnly") == true || roomOwned;
        Note = ClientRow.Flag(c, "readOnly") == true ? Loc.T("Fw.ReadOnly") : roomOwned ? Loc.T("Fw.SetByVolume") : "";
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
    private async Task ReadFirmwareAsync(MultiroomClient api, string client, CancellationToken ct, params string[] commands)
    {
        var refused = new List<string>();
        foreach (var command in commands)
            try
            {
                var answer = await api.ClientControlAsync(client, command, null, ct);
                if (client != Client) return; // Another client's page is open by now.
                _firmware[command] = answer;
            }
            catch (ApiException e) { if (client != Client) return; _firmware.Remove(command); if (e.Status != System.Net.HttpStatusCode.ServiceUnavailable) refused.Add(e.Message); }
        FirmwareNote = string.Join("\n", refused);
        FirmwareChanged();
    }
    private Task FirmwareAsync(string command, object? parameters, params string[] reread) =>
        Change((api, client, ct) => SendFirmwareAsync(api, client, ct, command, parameters, reread));
    private void ChooseFirmware(string choice, string command, object parameters, params string[] reread) =>
        _ = ChooseAsync(choice, (api, client, ct) => SendFirmwareAsync(api, client, ct, command, parameters, reread), FirmwareChanged, TimeSpan.Zero);
    private async Task SendFirmwareAsync(MultiroomClient api, string client, CancellationToken ct, string command, object? parameters, string[] reread)
    {
        var answer = await api.ClientControlAsync(client, command, parameters, ct);
        if (client != Client) return;
        if (command.StartsWith("get", StringComparison.Ordinal)) _firmware[command] = answer;
        foreach (var key in new[] { "cpu", "ssh", "dac", "bluetooth", "network" })
            if (ClientRow.Property(answer, key) is not null) _firmware["get" + char.ToUpperInvariant(key[0]) + key[1..]] = answer;
        if (reread.Length > 0) await ReadFirmwareAsync(api, client, ct, reread);
        else FirmwareChanged();
    }

    private bool _firmwareApplying;
    private void FirmwareChanged()
    {
        _firmwareApplying = true;
        try { ApplyNetwork(); ApplyBluetooth(); ApplyCpu(); ApplySsh(); ApplyDac(); ApplyProfile(); ApplyActive(); ApplyLedBrightness(); }
        finally { _firmwareApplying = false; }
        UpdateSummaries();
    }

    // --- Network: the device's name, Wi-Fi, and both links' addresses -----------------------------------------
    public static IReadOnlyList<SettingOption> IpModes { get; } = [new("dhcp", "Fw.Dhcp"), new("static", "Fw.Static")];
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
    public string SaveNetworkLabel => Loc.T(ConfirmNetwork ? "Fw.SureNetwork" : "Fw.SaveNetwork");
    private void ApplyNetwork()
    {
        var answer = FirmwareOf("getNetwork");
        HasNetwork = ClientRow.Flag(answer, "supported") == true;
        var n = ClientRow.Property(answer, "network");
        var device = ClientRow.Property(n, "device"); var eth = ClientRow.Property(n, "ethernet"); var wifi = ClientRow.Property(n, "wifi");
        DeviceName = ClientRow.Text(device, "name") ?? "";
        DeviceNameHint = ClientRow.Text(device, "defaultName") is { Length: > 0 } d ? Loc.T("Fw.EmptyName", d) : "";
        WifiRadios = [new("", "Fw.Automatic"), .. (ClientRow.Property(wifi, "radios") is { ValueKind: JsonValueKind.Array } radios
            ? radios.EnumerateArray().Select(r => new SettingOption(ClientRow.Text(r, "id") ?? "", $"{ClientRow.Text(r, "interface")} ({ClientRow.Text(r, "id")})")) : [])];
        WifiRadio = WifiRadios.FirstOrDefault(o => o.Value == (ClientRow.Text(wifi, "radio") ?? "")) ?? WifiRadios[0];
        SelectedAp = null;
        WifiSsid = ClientRow.Text(wifi, "ssid") ?? "";
        ShowAps();
        WifiPasswordSet = ClientRow.Flag(wifi, "passwordSet") == true;
        WifiPassword = "";
        WifiCountry = ClientRow.Text(wifi, "country") ?? "";
        EthMode = IpModes.FirstOrDefault(o => o.Value == ClientRow.Text(eth, "ipMode")) ?? IpModes[0];
        (EthIp, EthMask, EthGateway, EthDns) = (ClientRow.Text(eth, "ip") ?? "", ClientRow.Text(eth, "netmask") ?? "", ClientRow.Text(eth, "gateway") ?? "", ClientRow.Text(eth, "dns") ?? "");
        WifiMode = IpModes.FirstOrDefault(o => o.Value == ClientRow.Text(wifi, "ipMode")) ?? IpModes[0];
        (WifiIp, WifiMask, WifiGateway, WifiDns) = (ClientRow.Text(wifi, "ip") ?? "", ClientRow.Text(wifi, "netmask") ?? "", ClientRow.Text(wifi, "gateway") ?? "", ClientRow.Text(wifi, "dns") ?? "");
        WifiNote = string.Join(" · ", new[] { ClientRow.Text(eth, "currentIp") is { Length: > 0 } e ? Loc.T("Fw.Ethernet", e) : null,
            ClientRow.Text(wifi, "currentIp") is { Length: > 0 } w ? Loc.T("Fw.Wifi", w) : null, ClientRow.Text(wifi, "activeInterface") is { Length: > 0 } i ? Loc.T("Fw.Active", i) : null }.Where(x => x is not null));
    }
    // Asks the client to look for networks, then reads until it has them (at most 30 s, as its own page waits) or its
    // Network section closes.
    [RelayCommand] private Task ScanWifiAsync() => Client is not { } client ? Task.CompletedTask : _read(async (api, ct) =>
    {
        var scan = ClientRow.Property(await api.ClientControlAsync(client, "scanNetworks", null, ct), "scan");
        for (var i = 0; ClientRow.Flag(scan, "pending") == true && i < 30; i++)
        {
            await Task.Delay(1000, ct);
            if (Section != Network || client != Client) return;
            scan = ClientRow.Property(await api.ClientControlAsync(client, "getNetworks", null, ct), "scan");
        }
        if (client != Client) return;
        if (ClientRow.Text(scan, "error") is { Length: > 0 } error) throw new ArgumentException(error);
        _aps = ClientRow.Property(scan, "networks") is { ValueKind: JsonValueKind.Array } all
            ? [.. all.EnumerateArray().Where(x => ClientRow.Text(x, "ssid") is { Length: > 0 } && ClientRow.Text(x, "bssid") is { Length: > 0 })
                .Select(x => new WifiAp(ClientRow.Text(x, "ssid")!, ClientRow.Text(x, "bssid")!, (int)(ClientRow.Number(x, "channel") ?? 0), (int)(ClientRow.Number(x, "rssi") ?? 0)))]
            : [];
        ShowAps();
        var seen = new HashSet<string>();
        WifiNetworks = ClientRow.Property(scan, "networks") is { ValueKind: JsonValueKind.Array } nets
            ? [.. nets.EnumerateArray().Where(x => ClientRow.Text(x, "ssid") is { Length: > 0 } s && seen.Add(s)).Select(x => new WifiNetwork(ClientRow.Text(x, "ssid")!,
                $"{(ClientRow.Number(x, "channel") > 14 ? "5" : "2.4")} GHz · {ClientRow.Number(x, "rssi"):0} dBm" + (ClientRow.Flag(x, "secure") == false ? Loc.T("Fw.Open") : "")))]
            : [];
    });
    [RelayCommand] private void PickWifi(WifiNetwork network) { WifiSsid = network.Ssid; WifiNetworks = []; }

    // The network's access points, from the last scan: automatic (the strongest) or one by its BSSID, with its
    // channel and signal. The one saved stays a choice while the scan does not find it.
    private IReadOnlyList<WifiAp> _aps = [];
    [ObservableProperty] private IReadOnlyList<SettingOption> _apChoices = [];
    [ObservableProperty] private SettingOption? _selectedAp;
    public bool HasApChoices => ApChoices.Count > 1;
    partial void OnApChoicesChanged(IReadOnlyList<SettingOption> value) => OnPropertyChanged(nameof(HasApChoices));
    // Another network: its access points, the choice back to automatic (or its saved one).
    partial void OnWifiSsidChanged(string value) { SelectedAp = null; ShowAps(); }
    private void ShowAps()
    {
        var wifi = ClientRow.Property(ClientRow.Property(FirmwareOf("getNetwork"), "network"), "wifi");
        var saved = WifiSsid == (ClientRow.Text(wifi, "ssid") ?? "") ? ClientRow.Text(wifi, "bssid") ?? "" : "";
        var want = SelectedAp?.Value ?? saved;
        var here = _aps.Where(a => a.Ssid == WifiSsid).OrderByDescending(a => a.Rssi).ToList();
        ApChoices = [new("", "Fw.Strongest"),
            .. here.Select(a => new SettingOption(a.Bssid, $"{a.Bssid} · ch {a.Channel} · {a.Rssi} dBm")),
            .. want.Length > 0 && here.All(a => a.Bssid != want) ? [new SettingOption(want, $"{want} (saved)")] : Array.Empty<SettingOption>()];
        SelectedAp = ApChoices.FirstOrDefault(o => o.Value == want) ?? ApChoices[0];
    }

    // The Wi-Fi countries the clients know (the ESP32's esp_wifi_set_country_code list, client/esp32/main/WifiSettings.cpp),
    // picked in a popup filtered by what is typed; empty is automatic.
    public static IReadOnlyList<SettingOption> WifiCountries => [new("", "Fw.Automatic"), .. Countries.OrderBy(o => o.Label, StringComparer.CurrentCulture)];
    private static readonly SettingOption[] Countries = [.. new[]
    {
        "AT", "AU", "BE", "BG", "BR", "CA", "CH", "CN", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GB", "GR", "HK", "HR", "HU",
        "IE", "IN", "IS", "IT", "JP", "KR", "LI", "LT", "LU", "LV", "MT", "MX", "NL", "NO", "NZ", "PL", "PT", "RO", "SE", "SI", "SK",
        "TW", "US",
    }.Select(c => new SettingOption(c, "Country." + c))];
    [ObservableProperty] private bool _countryDialog;
    [ObservableProperty] private string _countryFilter = "";
    [ObservableProperty] private IReadOnlyList<SettingOption> _shownCountries = WifiCountries;
    public string WifiCountryLabel => WifiCountries.FirstOrDefault(o => o.Value == WifiCountry)?.Label ?? WifiCountry;
    partial void OnWifiCountryChanged(string value) => OnPropertyChanged(nameof(WifiCountryLabel));
    partial void OnCountryFilterChanged(string value) => FilterCountries();
    private void FilterCountries() =>
        ShownCountries = [.. WifiCountries.Where(o => o.Label.Contains(CountryFilter.Trim(), StringComparison.CurrentCultureIgnoreCase))];
    // Opened, in the language's order.
    [RelayCommand] private void OpenCountries() { CountryFilter = ""; FilterCountries(); CountryDialog = true; }
    [RelayCommand] private void CloseCountries() => CountryDialog = false;
    [RelayCommand] private void PickCountry(SettingOption country) { WifiCountry = country.Value; CountryDialog = false; }
    // The whole network as the client's page sends it; the client reconnects with it, so it asks once more.
    [RelayCommand] private Task SaveNetworkAsync()
    {
        if (!ConfirmNetwork) { ConfirmNetwork = true; return Task.CompletedTask; }
        ConfirmNetwork = false;
        var n = ClientRow.Property(FirmwareOf("getNetwork"), "network");
        var wifi = ClientRow.Property(n, "wifi");
        var bssid = SelectedAp?.Value ?? "";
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
        // "adapter": false: made for a USB adapter, none plugged in.
        HasBluetoothHeadphones = b is not null && ClientRow.Flag(b, "adapter") != false;
        // pairingSeconds comes with a client that can also close the pairing; an older one would open it again.
        var pairing = ClientRow.Flag(b, "pairing") == true;
        CanClosePairing = pairing && ClientRow.Number(b, "pairingSeconds") is > 0;
        BluetoothState = CanClosePairing ? Loc.T("Fw.PairingOpenFor", TimeSpan.FromSeconds(ClientRow.Number(b, "pairingSeconds")!.Value).ToString(@"m\:ss", CultureInfo.InvariantCulture))
            : Loc.T(pairing ? "Fw.PairingOpen" : "Fw.PairingClosed");
        var h = ClientRow.Property(b, "headphones");
        HasHeadphones = h is not null;
        Headphones = h is not null ? Loc.T(ClientRow.Flag(h, "playing") == true ? "Fw.PlayingTo" : "Fw.ConnectingTo", ClientRow.Text(h, "name") ?? ClientRow.Text(h, "address"))
            : Loc.T(ClientRow.Flag(b, "scanning") == true ? "Fw.Searching" : "Fw.None");
        HeadphonesBusy = ClientRow.Flag(b, "busy") == true;
        // The helper takes a moment to say that it searches.
        IsBluetoothScanning = ClientRow.Flag(b, "scanning") == true || HeadphonesBusy && IsBluetoothScanning;
        BluetoothDevice[] found = ClientRow.Property(b, "devices") is { ValueKind: JsonValueKind.Array } devices
            ? [.. devices.EnumerateArray().Select(d => new BluetoothDevice(ClientRow.Text(d, "address") ?? "", ClientRow.Text(d, "name") ?? ClientRow.Text(d, "address") ?? "",
                ClientRow.Number(d, "rssi") is { } rssi ? $"{rssi:0} dBm" : ""))]
            : [];
        if (!found.SequenceEqual(BluetoothDevices)) BluetoothDevices = found; // A new list rebuilds the rows under a finger.
        // Read again only while its page shows: each second while it searches, connects or counts the pairing down, else every few for a USB
        // adapter plugged in or pulled out.
        if (IsBluetooth && _shown && b is not null) BluetoothPoll.Start(TimeSpan.FromSeconds(HeadphonesBusy || IsBluetoothScanning || pairing ? 1 : 3));
        else _bluetoothPollTimer?.Stop();
    }
    private bool _shown = true;
    internal void SetShown(bool shown) { _shown = shown; if (IsBluetooth) ApplyBluetooth(); }
    private UiTimer BluetoothPoll => _bluetoothPollTimer ??= new UiTimer(() => _ = PollBluetoothAsync());
    private UiTimer? _bluetoothPollTimer;
    private bool _bluetoothPolling;
    // Quietly: what is shown stays when a read fails.
    public async Task PollBluetoothAsync()
    {
        if (_bluetoothPolling) return;
        _bluetoothPolling = true;
        try
        {
            var had = HasBluetoothHeadphones;
            await ReadAsync(async (api, client, ct) =>
            {
                try
                {
                    var answer = await api.ClientControlAsync(client, "getBluetooth", null, ct);
                    if (client != Client) return;
                    _firmware["getBluetooth"] = answer;
                }
                catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException or JsonException) { return; }
                ApplyBluetooth(); UpdateSummaries();
            });
            // The quality is the device's own read: for an adapter just plugged in, or once a new quality is in use.
            if (IsBluetooth && HasBluetoothHeadphones && (!had || BluetoothBusy && !HeadphonesBusy)) await LoadDeviceAsync();
        }
        finally { _bluetoothPolling = false; }
    }
    [ObservableProperty] private bool _canClosePairing;
    [RelayCommand] private Task PairBluetooth() => FirmwareAsync("pairBluetooth", null);
    [RelayCommand] private Task ClosePairing() => FirmwareAsync("pairBluetooth", new { open = false });
    [ObservableProperty] private bool _isBluetoothScanning;
    [RelayCommand] private async Task ScanBluetooth()
    {
        BluetoothDevices = []; IsBluetoothScanning = true;
        var before = FirmwareOf("getBluetooth");
        await FirmwareAsync("scanBluetooth", null);
        if (Equals(FirmwareOf("getBluetooth"), before)) { IsBluetoothScanning = false; ApplyBluetooth(); } // Refused.
    }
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
        var picked = Pending("cpu") ? CpuSpeed?.Value : null; // Before the list is set anew, which clears it.
        CpuSpeeds = ClientRow.Flag(answer, "supported") == true && ClientRow.Property(cpu, "frequenciesMhz") is { ValueKind: JsonValueKind.Array } f
            ? [.. f.EnumerateArray().Select(x => x.GetDouble()).Select(mhz => new SettingOption($"{mhz:0}", $"{mhz:0} MHz" + (mhz == defaultMhz ? " ·" : "")))]
            : [];
        CpuSpeed = picked is not null ? CpuSpeeds.FirstOrDefault(o => o.Value == picked) : ClientRow.Flag(cpu, "configured") == false ? null : CpuSpeeds.FirstOrDefault(o => o.Value == $"{ClientRow.Number(cpu, "mhz"):0}");
        CpuNote = cpu is null ? "" : Loc.T("Fw.RunningAt", $"{ClientRow.Number(cpu, "currentMhz"):0}") + (ClientRow.Flag(cpu, "configured") == false ? Loc.T("Fw.FirmwareDecides", ClientRow.Text(cpu, "governor")) : "")
            + (defaultMhz is { } d ? Loc.T("Fw.DefaultMhz", $"{d:0}") : "");
    }
    partial void OnCpuSpeedChanged(SettingOption? value) { if (!_firmwareApplying && value is not null) ChooseFirmware("cpu", "setCpu", new { mhz = int.Parse(value.Value, System.Globalization.CultureInfo.InvariantCulture) }); }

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
        SshState = !SshOn ? Loc.T("Fw.SshOff") : ClientRow.Flag(ssh, "running") == true ? Loc.T("Fw.SshOn", $"{ClientRow.Text(ssh, "user") ?? "root"}@{Row?.Address.Split(' ')[0]}") : Loc.T("Fw.SshStarting");
    }
    // On or off, and a password: once one is set every change needs it (raumfeld-ssh), and switching on the first
    // time needs a new one. The passwords are asked in a popup (SshDialog) only then; switching off without a
    // password goes at once.
    [ObservableProperty] private bool _sshDialog;
    [ObservableProperty] private bool _sshAsksNew;
    [ObservableProperty] private string _sshDialogTitle = "";
    private bool _sshWanted;
    partial void OnSshOnChanged(bool value)
    {
        if (_firmwareApplying) return;
        if (!SshPasswordSet && !value) { _ = SetSshAsync(false); return; }
        OpenSshDialog(value, !SshPasswordSet, Loc.T(value ? "Fw.SwitchSshOn" : "Fw.SwitchSshOff"));
    }
    [RelayCommand] private void ChangeSshPassword() => OpenSshDialog(SshOn, true, Loc.T("Fw.ChangeSshPassword"));
    private void OpenSshDialog(bool enabled, bool asksNew, string title)
    {
        _sshWanted = enabled;
        SshAsksNew = asksNew; SshDialogTitle = title;
        SshCurrent = SshPassword = SshRepeat = "";
        SshDialog = true;
    }
    [RelayCommand] private void CancelSsh()
    {
        SshDialog = false;
        SshCurrent = SshPassword = SshRepeat = "";
        FirmwareChanged(); // The switch back as the client has it.
    }
    [RelayCommand] private Task SaveSsh()
    {
        if (SshAsksNew && SshPassword != SshRepeat) return execute((_, _) => throw new ArgumentException(Loc.T("Fw.PasswordsDiffer")));
        if (SshAsksNew && SshPassword.Length == 0) return execute((_, _) => throw new ArgumentException(Loc.T("Fw.ChoosePassword")));
        SshDialog = false;
        return SetSshAsync(_sshWanted);
    }
    private async Task SetSshAsync(bool enabled)
    {
        var body = new Dictionary<string, object> { ["enabled"] = enabled };
        if (SshPasswordSet) body["currentPassword"] = SshCurrent;
        if (SshPassword.Length > 0) body["password"] = SshPassword;
        SshCurrent = SshPassword = SshRepeat = "";
        // Refused (a wrong password): the switch goes back to the client's state.
        try { await FirmwareAsync("setSsh", body); }
        finally { FirmwareChanged(); }
    }

    // The LEDs' brightness (getLeds), only where the client has one; sent a moment after the slider's last move.
    [ObservableProperty] private bool _hasLedBrightness;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LedBrightnessText))] private double _ledBrightness = 100;
    public string LedBrightnessText => $"{LedBrightness:0} %";
    private void ApplyLedBrightness()
    {
        var leds = FirmwareOf("getLeds");
        HasLedBrightness = ClientRow.Flag(leds, "supported") == true && ClientRow.Number(leds, "brightness") is not null;
        if (HasLedBrightness && !Pending("ledBrightness")) LedBrightness = ClientRow.Number(leds, "brightness") ?? 100;
    }
    partial void OnLedBrightnessChanged(double value)
    {
        if (_firmwareApplying || !HasLedBrightness) return;
        SendSoon("ledBrightness", () => FirmwareAsync("setLeds", new { brightness = (int)Math.Round(value) }, "getLeds"));
    }

    [ObservableProperty] private bool _clientActive = true;
    private void ApplyActive()
    {
        if (!Pending("active")) ClientActive = FirmwareOf("getActive") is { } a ? ClientRow.Flag(a, "active") != false : !IsInactive;
    }
    partial void OnClientActiveChanged(bool value) { if (!_firmwareApplying) ChooseFirmware("active", "setActive", new { active = value }, "getActive"); }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RestartLabel))] private bool _confirmRestart;
    public string RestartLabel => Loc.T(ConfirmRestart ? "Fw.SureRestart" : "Fw.Restart");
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
                // The hardware level and mute: the room's volume and mute set them.
                if (ClientRow.Text(c, "name") is "Output Level" or "Output Switch") continue;
                var count = ClientRow.Property(c, "values") is { ValueKind: JsonValueKind.Array } v ? v.GetArrayLength() : 0;
                for (var channel = 0; channel < count; channel++)
                    DacControls.Add(new DacControl(c.Clone(), channel, roomVolume && roomControls.Contains(ClientRow.Text(c, "name")), SendDacSoon));
            }
        OnPropertyChanged(nameof(HasDac));
    }
    public bool HasDac => DacName.Length > 0 && DacControls.Count > 0;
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
        AudioProfileNote = ClientRow.Flag(answer, "rebootRequired") == true ? Loc.T("Fw.RestartForProfile") : "";
        OnPropertyChanged(nameof(HasAudioProfile));
    }
    [RelayCommand] private Task ApplyAudioProfile() => AudioProfile is null ? Task.CompletedTask : FirmwareAsync("setAudioProfile", new { profile = AudioProfile.Value }, "getAudioProfile");
}
