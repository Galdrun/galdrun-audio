using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A library folder (GET library/folders): where it is, how its last pass went, on or off and what it holds; one from
// the server's config file is shown, not changed.
public sealed partial class FolderItem(ProvidersViewModel owner, JsonElement f) : ObservableObject
{
    public static IReadOnlyList<SettingOption> Holds { get; } = [new("", "Tags decide"), new("music", "Music"), new("audiobook", "Audiobooks")];
    public string Id { get; } = ClientRow.Text(f, "id") ?? "";
    public string Path { get; } = ClientRow.Text(f, "path") ?? "";
    public string Kind { get; } = ClientRow.Text(f, "type") switch { "smb" => "SMB", "network" => "Network", _ => "Local" };
    public string State { get; } = ClientRow.Text(f, "state") ?? "";
    public bool Ready => State == "ready";
    public bool Fixed { get; } = ClientRow.Text(f, "origin") == "config";
    public bool Editable => !Fixed;
    public string Detail { get; } = string.Join(" · ", new[]
    {
        ClientRow.Text(f, "state") is { } s ? s switch { "ready" => "Ready", "unreachable" => "Unreachable", "authFailed" => "Login refused", var x => x } : null,
        ClientRow.Property(f, "lastPassResult") is { } lp ? $"{ClientRow.Number(lp, "files"):0} files" + (ClientRow.Number(lp, "unreadable") is > 0 and var u ? $" · {u:0} unreadable" : "") : "no pass yet",
        ClientRow.Text(f, "lastPass") is { } at && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? $"last pass {when.ToLocalTime():g}" : null,
        ClientRow.Text(f, "origin") == "config" ? "from the config file" : null,
    }.Where(x => x is not null));
    private bool _loading = true;
    [ObservableProperty] private bool _enabled = ClientRow.Flag(f, "enabled") == true;
    [ObservableProperty] private SettingOption? _holdsSelected = Holds.FirstOrDefault(h => h.Value == (ClientRow.Text(f, "mediaType") ?? ""));
    [ObservableProperty] private bool _confirmRemove;
    public string RemoveLabel => ConfirmRemove ? "Sure?" : "Remove";
    internal void Loaded() => _loading = false;
    partial void OnEnabledChanged(bool value) { if (!_loading) owner.ChangeFolder(this, new { enabled = value }); }
    partial void OnHoldsSelectedChanged(SettingOption? value) { if (!_loading && value is not null) owner.ChangeFolder(this, new { mediaType = value.Value }); }
    partial void OnConfirmRemoveChanged(bool value) => OnPropertyChanged(nameof(RemoveLabel));
    [RelayCommand] private void Scan() => owner.ScanFolder(this);
    [RelayCommand] private void Remove()
    {
        if (!ConfirmRemove) { ConfirmRemove = true; return; }
        ConfirmRemove = false;
        owner.RemoveFolder(this);
    }
}

// An AI provider (GET ai/providers): on or off, whether it is set up, its key. A login by OAuth is the web interface's.
public sealed partial class AiProviderItem(ProvidersViewModel owner, JsonElement p) : ObservableObject
{
    public string Id { get; } = ClientRow.Text(p, "id") ?? "";
    public string Name { get; } = ClientRow.Text(p, "displayName") ?? ClientRow.Text(p, "id") ?? "";
    public bool Configured { get; } = ClientRow.Flag(p, "configured") == true;
    public bool HasKey { get; } = ClientRow.Flag(p, "hasKey") == true;
    public bool KeyFixed { get; } = ClientRow.Text(p, "origin") == "config";
    public bool TakesKey { get; } = ClientRow.Property(p, "authMethods") is { ValueKind: JsonValueKind.Array } m && m.EnumerateArray().Any(x => x.GetString() == "apiKey");
    public bool CanSetKey => TakesKey && !KeyFixed;
    public bool CanRemoveKey => HasKey && !KeyFixed;
    public string Detail { get; } = string.Join(" · ", new[]
    {
        ClientRow.Flag(p, "configured") == true ? "Set up" : "Not set up",
        ClientRow.Flag(p, "hasToken") == true ? "logged in" : null,
        ClientRow.Flag(p, "hasKey") == true ? "key set" : null,
        ClientRow.Text(p, "origin") == "config" ? "from the config file" : null,
        ClientRow.Property(p, "capabilities") is { ValueKind: JsonValueKind.Array } c && c.GetArrayLength() > 0 ? string.Join(", ", c.EnumerateArray().Select(x => x.GetString())) : null,
        ClientRow.Property(p, "authMethods") is { ValueKind: JsonValueKind.Array } a && a.EnumerateArray().Any(x => x.GetString() == "oauth") ? "OAuth login in the web interface" : null,
    }.Where(x => x is not null));
    public string Problem { get; } = ClientRow.Flag(p, "configured") == true ? "" : ClientRow.Text(p, "detail") ?? "";
    private bool _loading = true;
    [ObservableProperty] private bool _enabled = ClientRow.Flag(p, "enabled") != false;
    [ObservableProperty] private string _key = "";
    internal void Loaded() => _loading = false;
    partial void OnEnabledChanged(bool value) { if (!_loading) owner.SwitchProvider(this, value); }
    [RelayCommand] private void SetKey() { if (Key.Length > 0) owner.SetProviderKey(this, Key); Key = ""; }
    [RelayCommand] private void RemoveKey() => owner.SetProviderKey(this, null);
}

// The Providers page: where the music comes from and the AI that proposes it, as the web interface's Music library,
// Online services and AI providers pages, in the style of a client's page.
public sealed partial class ProvidersViewModel : SectionedViewModel
{
    public const string Library = "Music library", Tidal = "TIDAL", Qobuz = "Qobuz", Artwork = "Artwork", AiDefaults = "AI defaults",
        Proposals = "Proposals", AiProviders = "AI providers";
    public override string Title => "Providers";
    // The browser for a sign-in page (the view opens it).
    public event Action<Uri>? OpenUrl;
    private readonly UiTimer _tidalPoll;

    public ProvidersViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute) : base(execute)
    {
        Sections =
        [
            new(Library, "Music library", "M 3,7 L 9,7 L 11,9 L 21,9 L 21,19 L 3,19 Z"),
            new(Tidal, "TIDAL", "M 7,18 a 4,4 0 0,1 0,-8 a 6,6 0 0,1 11,1 a 3.5,3.5 0 0,1 0,7 Z"),
            new(Qobuz, "Qobuz", "M 7,18 a 4,4 0 0,1 0,-8 a 6,6 0 0,1 11,1 a 3.5,3.5 0 0,1 0,7 Z"),
            new(Artwork, "Artwork", "M 3,5 L 21,5 L 21,19 L 3,19 Z M 3,16 L 9,11 L 14,15 L 17,12 L 21,16 M 15,9 m -1.5,0 a 1.5,1.5 0 1,0 3,0 a 1.5,1.5 0 1,0 -3,0"),
            new(AiDefaults, "AI defaults", "M12 3l1.8 4.7 4.7 1.8-4.7 1.8L12 16l-1.8-4.7L5.5 9.5l4.7-1.8z M19 15l.8 2.2 2.2.8-2.2.8L19 21l-.8-2.2-2.2-.8 2.2-.8z"),
            new(Proposals, "Proposals", "M 4,6 L 20,6 M 4,12 L 14,12 M 4,18 L 11,18 M 18,13 L 18,21 M 14,17 L 22,17"),
            new(AiProviders, "AI providers", "M 8,15 a 4,4 0 1,1 0.01,0 M 11,12 L 21,12 L 21,15 M 17,12 L 17,15"),
        ];
        _tidalPoll = new UiTimer(() => _ = PollTidalAsync());
        // The sign-in is asked after only while TIDAL's page shows.
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Section) && Section != Tidal) _tidalPoll.Stop(); };
        Interval = new("Every", 1, 168, 1, "h", _ => SaveProposalsSoon());
        Debounce = new("Quiet for", 0, 120, 1, "min", _ => SaveProposalsSoon(), "A run waits until nothing was played or liked for this long.");
        RunsPerDay = new("Runs a day", 1, 24, 1, "", _ => SaveProposalsSoon());
        Tracks = new("Tracks", 0, 100, 1, "", _ => SaveProposalsSoon());
        Albums = new("Albums", 0, 50, 1, "", _ => SaveProposalsSoon());
        Artists = new("Artists", 0, 50, 1, "", _ => SaveProposalsSoon());
        Audiobooks = new("Audiobooks", 0, 50, 1, "", _ => SaveProposalsSoon());
        Keep = new("Keep", 10, 1000, 10, "of each kind", _ => SaveProposalsSoon(), "Each run adds to what is kept; the oldest go past this.");
        Timeout = new("Agent timeout", 10, 600, 10, "s", _ => SaveAgentSoon());
        ToolCalls = new("Tool calls", 1, 50, 1, "", _ => SaveAgentSoon(), "How many tools the agent may call in one request.");
        TokenBudget = new("Token budget", 10000, 1000000, 10000, "", _ => SaveAgentSoon(), "The most tokens one request may use.");
        Concurrent = new("At once", 1, 8, 1, "", _ => SaveAgentSoon(), "How many AI requests run at the same time.");
    }

    protected override void OnSectionOpened(string key)
    {
        if (key == Tidal && TidalCode.Length > 0) _tidalPoll.Start(TimeSpan.FromSeconds(1.5));
    }

    private Task Send(HttpMethod method, string path, object? body, Func<MultiroomClient, CancellationToken, Task>? then = null) =>
        Execute(async (api, ct) => { await api.SendJsonAsync(method, path, body, ct); if (then is not null) await then(api, ct); });

    protected override Task ReadAsync() => Execute(async (api, ct) =>
    {
        async Task<JsonElement?> Read(string path)
        {
            try { return (await api.JsonAsync(path, ct)).Clone(); }
            catch (ApiException) { return null; }
        }
        ApplyFolders(await Read("library/folders"));
        ApplyServices(await Read("providers"));
        ApplyArtwork(await Read("artwork"));
        ApplyAi(await Read("ai/settings"), await Read("ai/providers"));
        ApplyIndexer(await Read("status"));
        UpdateSummaries();
    });

    // --- Music library ------------------------------------------------------------------------------------------
    public ObservableCollection<FolderItem> Folders { get; } = [];
    [ObservableProperty] private string _indexerNote = "";
    private void ApplyFolders(JsonElement? list)
    {
        Folders.Clear();
        if (list is { ValueKind: JsonValueKind.Array } folders)
            foreach (var f in folders.EnumerateArray()) { var item = new FolderItem(this, f.Clone()); item.Loaded(); Folders.Add(item); }
    }
    private void ApplyIndexer(JsonElement? status)
    {
        var ix = ClientRow.Property(ClientRow.Property(status, "library"), "indexer");
        IndexerNote = ix is null ? "" : (ClientRow.Number(ix, "queueDepth") is > 0 and var q ? $"Indexing: {q:0} folders waiting" : "Idle")
            + $" · {ClientRow.Number(ix, "scanned"):0} scanned, {ClientRow.Number(ix, "indexed"):0} indexed, {ClientRow.Number(ix, "failed"):0} failed since the server started";
    }
    private Task ReloadFolders(MultiroomClient api, CancellationToken ct) => ReloadFoldersAsync(api, ct);
    private async Task ReloadFoldersAsync(MultiroomClient api, CancellationToken ct) { ApplyFolders((await api.JsonAsync("library/folders", ct)).Clone()); UpdateSummaries(); }
    internal void ChangeFolder(FolderItem folder, object body) => _ = Send(HttpMethod.Patch, $"library/folders/{Uri.EscapeDataString(folder.Id)}", body, ReloadFolders);
    internal void ScanFolder(FolderItem folder) => _ = Send(HttpMethod.Post, $"library/folders/{Uri.EscapeDataString(folder.Id)}/scan", null, ReloadFolders);
    internal void RemoveFolder(FolderItem folder) => _ = Send(HttpMethod.Delete, $"library/folders/{Uri.EscapeDataString(folder.Id)}", null, ReloadFolders);
    [RelayCommand] private Task ReloadLibraryAsync() => Execute(async (api, ct) =>
    {
        await ReloadFoldersAsync(api, ct);
        try { ApplyIndexer((await api.JsonAsync("status", ct)).Clone()); } catch (ApiException) { }
    });

    // Adding a folder: local, a network path, or an SMB share with its login; SMB lists the shares and directories.
    public static IReadOnlyList<SettingOption> FolderTypes { get; } = [new("local", "Local"), new("network", "Network"), new("smb", "SMB")];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSmb))] private SettingOption _newType = FolderTypes[0];
    public bool IsSmb => NewType.Value == "smb";
    [ObservableProperty] private string _newPath = "";
    [ObservableProperty] private string _smbHost = "";
    [ObservableProperty] private string _smbUser = "";
    [ObservableProperty] private string _smbPassword = "";
    [ObservableProperty] private string _smbDomain = "";
    [ObservableProperty] private IReadOnlyList<string> _shares = [];
    [ObservableProperty] private string? _share;
    [ObservableProperty] private IReadOnlyList<string> _directories = [];
    [ObservableProperty] private SettingOption _newHolds = FolderItem.Holds[0];
    private Dictionary<string, object> SmbLogin()
    {
        var body = new Dictionary<string, object> { ["host"] = SmbHost.Trim() };
        if (SmbUser.Length > 0) body["user"] = SmbUser;
        if (SmbPassword.Length > 0) body["password"] = SmbPassword;
        if (SmbDomain.Length > 0) body["domain"] = SmbDomain;
        return body;
    }
    [RelayCommand] private Task ListSharesAsync() => Execute(async (api, ct) =>
    {
        var shares = await api.SendJsonAsync(HttpMethod.Post, "library/smb/shares", SmbLogin(), ct);
        Shares = shares is { ValueKind: JsonValueKind.Array } s ? [.. s.EnumerateArray().Select(x => x.GetString()).OfType<string>()] : [];
        Directories = []; NewPath = "";
    });
    partial void OnShareChanged(string? value) { NewPath = ""; if (value is not null) _ = ListDirectoriesAsync(""); }
    // The directories below path in the share picked; one tapped goes down into it.
    private Task ListDirectoriesAsync(string path) => Execute(async (api, ct) =>
    {
        if (Share is null) return;
        var body = SmbLogin(); body["share"] = Share;
        if (path.Length > 0) body["path"] = path;
        var dirs = await api.SendJsonAsync(HttpMethod.Post, "library/smb/directories", body, ct);
        NewPath = path;
        Directories = dirs is { ValueKind: JsonValueKind.Array } d ? [.. d.EnumerateArray().Select(x => x.GetString()).OfType<string>()] : [];
    });
    [RelayCommand] private Task OpenDirectory(string name) => ListDirectoriesAsync(NewPath.Length > 0 ? $"{NewPath}/{name}" : name);
    [RelayCommand] private Task DirectoryUp() => ListDirectoriesAsync(NewPath.Contains('/') ? NewPath[..NewPath.LastIndexOf('/')] : "");
    [RelayCommand] private Task AddFolderAsync() => Execute(async (api, ct) =>
    {
        var body = IsSmb ? SmbLogin() : [];
        body["type"] = NewType.Value;
        if (IsSmb && Share is not null) body["share"] = Share;
        if (NewPath.Trim().Length > 0) body["path"] = NewPath.Trim();
        body["enabled"] = true;
        if (NewHolds.Value.Length > 0) body["mediaType"] = NewHolds.Value;
        SmbPassword = "";
        await api.SendJsonAsync(HttpMethod.Post, "library/folders", body, ct);
        NewPath = ""; SmbHost = ""; SmbUser = ""; SmbDomain = ""; Shares = []; Directories = [];
        await ReloadFoldersAsync(api, ct);
    });

    // --- TIDAL and Qobuz ----------------------------------------------------------------------------------------
    [ObservableProperty] private string _tidalState = "";
    [ObservableProperty] private string _qobuzState = "";
    [ObservableProperty] private bool _hasTidal;
    [ObservableProperty] private bool _hasQobuz;
    // A TIDAL sign-in on its way: the code to approve on TIDAL's page.
    [ObservableProperty] private string _tidalCode = "";
    private Uri? _tidalUrl;
    private static string ServiceState(JsonElement? p) => p is null ? "Not set up on this server" : ClientRow.Text(p, "state") switch
    {
        "ready" => "Ready", "authRequired" => "Sign-in needed", "unavailable" => "Unavailable", "disabled" => "Off", var s => s ?? "",
    } + (ClientRow.Text(p, "state") != "ready" && ClientRow.Text(p, "detail") is { Length: > 0 } d ? $": {d.Split(';')[0]}" : "");
    private void ApplyServices(JsonElement? providers)
    {
        JsonElement? Find(string id) => providers is { ValueKind: JsonValueKind.Array } l ? l.EnumerateArray().Where(x => ClientRow.Text(x, "id") == id).Select(x => (JsonElement?)x.Clone()).FirstOrDefault() : null;
        var tidal = Find("tidal"); var qobuz = Find("qobuz");
        HasTidal = tidal is not null; HasQobuz = qobuz is not null;
        TidalState = ServiceState(tidal); QobuzState = ServiceState(qobuz);
    }
    // TIDAL signs in by a device code: its page is opened, the code approved there, and the server asked until it is.
    [RelayCommand] private Task TidalSignInAsync() => Execute(async (api, ct) =>
    {
        var login = await api.SendJsonAsync(HttpMethod.Post, "providers/tidal/login", null, ct);
        TidalCode = ClientRow.Text(login, "userCode") ?? "";
        _tidalUrl = Uri.TryCreate(ClientRow.Text(login, "authorizeUrl"), UriKind.Absolute, out var url) ? url : null;
        if (_tidalUrl is not null) OpenUrl?.Invoke(_tidalUrl);
        _tidalPoll.Start(TimeSpan.FromSeconds(1.5));
    });
    [RelayCommand] private void OpenTidalPage() { if (_tidalUrl is not null) OpenUrl?.Invoke(_tidalUrl); }
    private Task PollTidalAsync() => Execute(async (api, ct) =>
    {
        var result = await api.JsonAsync("providers/tidal/login", ct);
        TidalState = ServiceState(ClientRow.Property(result, "status")?.Clone());
        if (ClientRow.Property(result, "login") is null) { _tidalPoll.Stop(); TidalCode = ""; UpdateSummaries(); }
    });
    [ObservableProperty] private string _qobuzEmail = "";
    [ObservableProperty] private string _qobuzPassword = "";
    // The email and password go to the server once; only Qobuz's token is kept.
    [RelayCommand] private Task QobuzSignInAsync() => Execute(async (api, ct) =>
    {
        var body = new { email = QobuzEmail.Trim(), password = QobuzPassword };
        QobuzPassword = "";
        QobuzState = ServiceState(await api.SendJsonAsync(HttpMethod.Post, "providers/qobuz/login", body, ct));
        UpdateSummaries();
    });

    // --- Artwork ------------------------------------------------------------------------------------------------
    private bool _loading;
    [ObservableProperty] private bool _musicBrainz;
    [ObservableProperty] private bool _fanartTv;
    [ObservableProperty] private bool _fanartHasKey;
    [ObservableProperty] private string _fanartKey = "";
    [ObservableProperty] private IReadOnlyList<ClientFact> _artworkFacts = [];
    private void ApplyArtwork(JsonElement? a)
    {
        _loading = true;
        MusicBrainz = ClientRow.Flag(ClientRow.Property(a, "musicBrainz"), "enabled") == true;
        FanartTv = ClientRow.Flag(ClientRow.Property(a, "fanartTv"), "enabled") == true;
        _loading = false;
        FanartHasKey = ClientRow.Flag(ClientRow.Property(a, "fanartTv"), "hasKey") == true;
        var progress = ClientRow.Property(a, "progress"); var store = ClientRow.Property(a, "store");
        ArtworkFacts = a is null ? [] :
        [
            new("Enriched", $"{ClientRow.Number(progress, "enriched"):0}"),
            new("Waiting", $"{ClientRow.Number(progress, "pending"):0}"),
            new("Failed", $"{ClientRow.Number(progress, "failed"):0}", ClientRow.Number(progress, "failed") > 0),
            new("Pictures kept", $"{ClientRow.Number(store, "images"):0} · {ClientRow.Number(store, "bytes") / (1L << 20):0} MB"),
            new("Not found", $"{ClientRow.Number(store, "notFound"):0}"),
        ];
    }
    private Task ReloadArtwork(MultiroomClient api, CancellationToken ct) => ReloadArtworkAsync(api, ct);
    private async Task ReloadArtworkAsync(MultiroomClient api, CancellationToken ct) { ApplyArtwork((await api.JsonAsync("artwork", ct)).Clone()); UpdateSummaries(); }
    partial void OnMusicBrainzChanged(bool value) { if (!_loading) _ = Send(HttpMethod.Patch, "artwork", new { musicBrainz = value }, ReloadArtwork); }
    partial void OnFanartTvChanged(bool value) { if (!_loading) _ = Send(HttpMethod.Patch, "artwork", new { fanartTv = value }, ReloadArtwork); }
    [RelayCommand] private Task SetFanartKeyAsync()
    {
        var key = FanartKey.Trim(); FanartKey = "";
        return key.Length == 0 ? Task.CompletedTask : Send(HttpMethod.Put, "artwork/fanarttv/key", new { key }, ReloadArtwork);
    }
    [RelayCommand] private Task RemoveFanartKeyAsync() => Send(HttpMethod.Delete, "artwork/fanarttv/key", null, ReloadArtwork);

    // --- AI defaults, proposals and providers -------------------------------------------------------------------
    public static IReadOnlyList<SettingOption> ReasoningLevels { get; } = [new("default", "Default"), new("off", "Off"), new("low", "Low"), new("medium", "Medium"), new("high", "High")];
    public static IReadOnlyList<SettingOption> WebLookups { get; } = [new("off", "Off"), new("whenAvailable", "When available")];
    public ObservableCollection<AiProviderItem> AiProviderItems { get; } = [];
    [ObservableProperty] private IReadOnlyList<SettingOption> _providerChoices = [];
    [ObservableProperty] private SettingOption? _defaultProvider;
    [ObservableProperty] private string _defaultModel = "";
    [ObservableProperty] private SettingOption? _reasoningAgent;
    [ObservableProperty] private SettingOption? _reasoningSuggestions;
    [ObservableProperty] private SettingOption? _webLookup;
    public StepValue Timeout { get; }
    public StepValue ToolCalls { get; }
    public StepValue TokenBudget { get; }
    public StepValue Concurrent { get; }
    [ObservableProperty] private bool _proposalsOn;
    [ObservableProperty] private string _proposalRequest = "";
    public StepValue Interval { get; }
    public StepValue Debounce { get; }
    public StepValue RunsPerDay { get; }
    public StepValue Tracks { get; }
    public StepValue Albums { get; }
    public StepValue Artists { get; }
    public StepValue Audiobooks { get; }
    public StepValue Keep { get; }
    private bool _hasKeep;
    private JsonElement? _aiSettings;
    private void ApplyAi(JsonElement? settings, JsonElement? providers)
    {
        _aiSettings = settings;
        _loading = true;
        AiProviderItems.Clear();
        if (providers is { ValueKind: JsonValueKind.Array } list)
            foreach (var provider in list.EnumerateArray()) { var item = new AiProviderItem(this, provider.Clone()); item.Loaded(); AiProviderItems.Add(item); }
        ProviderChoices = [.. AiProviderItems.Select(p => new SettingOption(p.Id, p.Name))];
        DefaultProvider = ProviderChoices.FirstOrDefault(o => o.Value == ClientRow.Text(settings, "defaultProvider"));
        DefaultModel = ClientRow.Text(settings, "defaultModel") ?? "";
        var reasoning = ClientRow.Property(settings, "reasoning");
        ReasoningAgent = ReasoningLevels.FirstOrDefault(o => o.Value == (ClientRow.Text(reasoning, "agent") ?? "default"));
        ReasoningSuggestions = ReasoningLevels.FirstOrDefault(o => o.Value == (ClientRow.Text(reasoning, "suggestions") ?? "default"));
        WebLookup = WebLookups.FirstOrDefault(o => o.Value == ClientRow.Text(settings, "webLookup"));
        var agent = ClientRow.Property(settings, "agent");
        if (!Pending("agent"))
        {
            Timeout.Load(ClientRow.Number(agent, "timeoutSeconds") ?? 120); ToolCalls.Load(ClientRow.Number(agent, "maxToolCalls") ?? 40);
            TokenBudget.Load(ClientRow.Number(agent, "tokenBudget") ?? 200000); Concurrent.Load(ClientRow.Number(agent, "maxConcurrent") ?? 2);
        }
        var p = ClientRow.Property(settings, "proposals");
        _hasKeep = ClientRow.Property(p, "keep") is not null;
        ProposalsOn = ClientRow.Flag(p, "enabled") == true;
        ProposalRequest = ClientRow.Text(p, "request") ?? "";
        if (!Pending("proposals"))
        {
            Interval.Load(ClientRow.Number(p, "intervalHours") ?? 24); Debounce.Load(ClientRow.Number(p, "debounceMinutes") ?? 10);
            RunsPerDay.Load(ClientRow.Number(p, "maxRunsPerDay") ?? 4); Tracks.Load(ClientRow.Number(p, "tracks") ?? 25);
            Albums.Load(ClientRow.Number(p, "albums") ?? 10); Artists.Load(ClientRow.Number(p, "artists") ?? 10);
            Audiobooks.Load(ClientRow.Number(p, "audiobooks") ?? 5); Keep.Load(ClientRow.Number(p, "keep") ?? 200);
        }
        _loading = false;
    }
    private Task ReloadAi(MultiroomClient api, CancellationToken ct) => ReloadAiAsync(api, ct);
    private async Task ReloadAiAsync(MultiroomClient api, CancellationToken ct)
    {
        ApplyAi((await api.JsonAsync("ai/settings", ct)).Clone(), (await api.JsonAsync("ai/providers", ct)).Clone());
        UpdateSummaries();
    }
    private void PatchAi(object body) => _ = Send(HttpMethod.Patch, "ai/settings", body, ReloadAi);
    partial void OnDefaultProviderChanged(SettingOption? value) { if (!_loading && value is not null) PatchAi(new { defaultProvider = value.Value }); }
    [RelayCommand] private void SaveDefaultModel() => PatchAi(new { defaultModel = DefaultModel.Trim() });
    partial void OnReasoningAgentChanged(SettingOption? value) { if (!_loading && value is not null) PatchAi(new { reasoning = new { agent = value.Value } }); }
    partial void OnReasoningSuggestionsChanged(SettingOption? value) { if (!_loading && value is not null) PatchAi(new { reasoning = new { suggestions = value.Value } }); }
    partial void OnWebLookupChanged(SettingOption? value) { if (!_loading && value is not null) PatchAi(new { webLookup = value.Value }); }
    private void SaveAgentSoon() => SendSoon("agent", () => Send(HttpMethod.Patch, "ai/settings", new
    {
        agent = new { timeoutSeconds = (int)Timeout.Value, maxToolCalls = (int)ToolCalls.Value, tokenBudget = (int)TokenBudget.Value, maxConcurrent = (int)Concurrent.Value },
    }, ReloadAi));
    partial void OnProposalsOnChanged(bool value) { if (!_loading) SaveProposalsSoon(); }
    [RelayCommand] private void SaveRequest() => SaveProposalsSoon();
    // The whole proposals block goes, as the web interface sends it; keep only to a server that has it.
    private void SaveProposalsSoon() => SendSoon("proposals", () =>
    {
        var body = new Dictionary<string, object>
        {
            ["enabled"] = ProposalsOn, ["request"] = ProposalRequest, ["intervalHours"] = (int)Interval.Value, ["debounceMinutes"] = (int)Debounce.Value,
            ["maxRunsPerDay"] = (int)RunsPerDay.Value, ["tracks"] = (int)Tracks.Value, ["albums"] = (int)Albums.Value, ["artists"] = (int)Artists.Value,
            ["audiobooks"] = (int)Audiobooks.Value,
        };
        if (_hasKeep) body["keep"] = (int)Keep.Value;
        return Send(HttpMethod.Patch, "ai/settings", new { proposals = body }, ReloadAi);
    });
    [RelayCommand] private Task RefreshProposalsAsync() => Send(HttpMethod.Post, "ai/proposals/refresh", null);
    internal void SwitchProvider(AiProviderItem provider, bool on)
    {
        var off = new HashSet<string>(ClientRow.Property(_aiSettings, "disabledProviders") is { ValueKind: JsonValueKind.Array } d
            ? d.EnumerateArray().Select(x => x.GetString()).OfType<string>() : []);
        if (on) off.Remove(provider.Id); else off.Add(provider.Id);
        PatchAi(new { disabledProviders = off.ToArray() });
    }
    internal void SetProviderKey(AiProviderItem provider, string? key) => _ = key is null
        ? Send(HttpMethod.Delete, $"ai/providers/{Uri.EscapeDataString(provider.Id)}/key", null, ReloadAi)
        : Send(HttpMethod.Put, $"ai/providers/{Uri.EscapeDataString(provider.Id)}/key", new { key }, ReloadAi);

    private void UpdateSummaries()
    {
        foreach (var section in Sections)
            section.Summary = section.Key switch
            {
                Library => Folders.Count == 0 ? "No folders" : $"{Folders.Count} folders · {Folders.Count(f => f.Ready)} ready",
                Tidal => TidalState,
                Qobuz => QobuzState,
                Artwork => string.Join(" · ", new[] { MusicBrainz ? "MusicBrainz" : null, FanartTv ? "fanart.tv" : null }.Where(x => x is not null)) is { Length: > 0 } on ? on : "Off",
                AiDefaults => DefaultProvider is { } p ? $"{p.Label}" + (DefaultModel.Length > 0 ? $" · {DefaultModel}" : "") : "",
                Proposals => ProposalsOn ? $"Every {Interval.Text}" : "Background runs off",
                _ => $"{AiProviderItems.Count(p => p.Configured)} of {AiProviderItems.Count} set up",
            };
    }
}
