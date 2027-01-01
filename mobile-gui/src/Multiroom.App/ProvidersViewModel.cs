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
    public static IReadOnlyList<SettingOption> Holds { get; } = [new("", "Prov.TagsDecide"), new("music", "Prov.Music"), new("audiobook", "Prov.Audiobooks")];
    public string Id { get; } = ClientRow.Text(f, "id") ?? "";
    // As the server answered it: a row is replaced only when this changed.
    internal string Raw { get; } = f.GetRawText();
    public string Path { get; } = ClientRow.Text(f, "path") ?? "";
    public string Kind { get; } = ClientRow.Text(f, "type") switch { "smb" => "SMB", "network" => Loc.T("Prov.Network"), _ => Loc.T("Prov.Local") };
    public string State { get; } = ClientRow.Text(f, "state") ?? "";
    public bool Ready => State == "ready";
    public bool Fixed { get; } = ClientRow.Text(f, "origin") == "config";
    public bool Editable => !Fixed;
    public string Detail { get; } = string.Join(" · ", new[]
    {
        ClientRow.Text(f, "state") is { } s ? s switch { "ready" => Loc.T("Prov.Ready"), "unreachable" => Loc.T("Prov.Unreachable"), "authFailed" => Loc.T("Prov.LoginRefused"), var x => x } : null,
        ClientRow.Property(f, "lastPassResult") is { } lp ? Loc.T("Prov.Files", $"{ClientRow.Number(lp, "files"):0}") + (ClientRow.Number(lp, "unreadable") is > 0 and var u ? Loc.T("Prov.Unreadable", $"{u:0}") : "") : Loc.T("Prov.NoPass"),
        ClientRow.Text(f, "lastPass") is { } at && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? Loc.T("Prov.LastPass", when.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)) : null,
        ClientRow.Text(f, "origin") == "config" ? Loc.T("Prov.FromConfig") : null,
    }.Where(x => x is not null));
    private bool _loading = true;
    [ObservableProperty] private bool _enabled = ClientRow.Flag(f, "enabled") == true;
    [ObservableProperty] private SettingOption? _holdsSelected = Holds.FirstOrDefault(h => h.Value == (ClientRow.Text(f, "mediaType") ?? ""));
    [ObservableProperty] private bool _confirmRemove;
    // Scan now waits (spinner) until the indexer is done with it; kept by the page, as a row is replaced when it changes.
    [ObservableProperty] private bool _scanning = owner.IsScanning(ClientRow.Text(f, "id") ?? "");
    public string RemoveLabel => Loc.T(ConfirmRemove ? "Common.Sure" : "Common.Remove");
    internal void Loaded() => _loading = false;
    partial void OnEnabledChanged(bool value) { if (!_loading) owner.ChangeFolder(this, new { enabled = value }); }
    partial void OnHoldsSelectedChanged(SettingOption? value) { if (!_loading && value is not null) owner.ChangeFolder(this, new { mediaType = value.Value }); }
    partial void OnConfirmRemoveChanged(bool value) => OnPropertyChanged(nameof(RemoveLabel));
    [RelayCommand] private void Scan() { if (!Scanning) owner.ScanFolder(this); }
    [RelayCommand] private void Remove()
    {
        if (!ConfirmRemove) { ConfirmRemove = true; return; }
        ConfirmRemove = false;
        owner.RemoveFolder(this);
    }
}

// A way to log in to an AI provider, lit when it is the one in use.
public sealed record AiLogin(string Label, bool Active);

// An AI provider (GET ai/providers): on or off, whether it is set up, its key. A login by OAuth is the web interface's.
public sealed partial class AiProviderItem(ProvidersViewModel owner, JsonElement p) : ObservableObject
{
    public string Id { get; } = ClientRow.Text(p, "id") ?? "";
    public string Name { get; } = ClientRow.Text(p, "displayName") ?? ClientRow.Text(p, "id") ?? "";
    public bool Configured { get; } = ClientRow.Flag(p, "configured") == true;
    // Set up: as the server says, and a local provider only once it has an address (the server takes its default as set).
    public bool SetUp => Configured && (!NeedsNoLogin || ClientRow.Text(p, "baseUrl") is { Length: > 0 });
    // The mark: on and set up a green check, off a grey dash, on but not set up a cross.
    public bool MarkReady => Enabled && SetUp;
    public bool MarkMissing => Enabled && !SetUp;
    public bool MarkOff => !Enabled;
    // The local provider's note only while it is on.
    public bool ShowLocalNote => NeedsNoLogin && Enabled;
    public bool HasKey { get; } = ClientRow.Flag(p, "hasKey") == true;
    public bool HasToken { get; } = ClientRow.Flag(p, "hasToken") == true;
    // Its processing tiers (the vendor's service_tier), none where it has none; the one chosen, null its default.
    public IReadOnlyList<string> ServiceTiers { get; } = ClientRow.Property(p, "serviceTiers") is { ValueKind: JsonValueKind.Array } t
        ? [.. t.EnumerateArray().Select(x => x.GetString()).OfType<string>()] : [];
    public string? ServiceTier { get; } = ClientRow.Text(p, "serviceTier");
    public string KeyHint => Loc.T(HasKey ? "Prov.KeySet" : "Prov.ApiKey");
    // A local provider's address (Ollama): empty is its default on the server's own machine; the config file's is fixed.
    public bool BaseUrlFixed { get; } = ClientRow.Flag(p, "baseUrlFixed") == true;
    public bool CanSetBaseUrl => NeedsNoLogin && !BaseUrlFixed && Enabled;
    [ObservableProperty] private string _baseUrl = ClientRow.Text(p, "baseUrl") ?? "";
    [RelayCommand] private void SaveBaseUrl() => owner.SetProviderBaseUrl(this, BaseUrl.Trim());
    // An interactive login opens the vendor's page in the browser; only while the provider is on.
    public bool CanLogIn => TakesOAuth && Enabled;
    public string LogInLabel => Loc.T(HasToken ? "Prov.LogInAgain" : "Prov.LogIn");
    [RelayCommand] private Task LogIn() => owner.LogInAsync(this);
    public bool KeyFixed { get; } = ClientRow.Text(p, "origin") == "config";
    public bool TakesKey { get; } = ClientRow.Property(p, "authMethods") is { ValueKind: JsonValueKind.Array } m && m.EnumerateArray().Any(x => x.GetString() == "apiKey");
    // The key's field and Remove only while the provider is on.
    public bool CanSetKey => TakesKey && !KeyFixed && Enabled;
    public bool CanRemoveKey => HasKey && !KeyFixed && Enabled;
    private static readonly string[] Methods = ["none", "apiKey", "oauth"];
    // What the provider takes (API key, interactive login, none), the one in use lit.
    public IReadOnlyList<AiLogin> Logins { get; } = ClientRow.Property(p, "authMethods") is { ValueKind: JsonValueKind.Array } m
        ? [.. m.EnumerateArray().Select(x => x.GetString()).OfType<string>().OrderBy(x => Array.IndexOf(Methods, x)).Select(x => x switch
        {
            "apiKey" => new AiLogin(Loc.T("Prov.LoginApi"), ClientRow.Flag(p, "hasKey") == true),
            "oauth" => new AiLogin(Loc.T("Prov.LoginInteractive"), ClientRow.Flag(p, "hasToken") == true),
            "none" => new AiLogin(Loc.T("Prov.LoginLocal"), ClientRow.Text(p, "baseUrl") is { Length: > 0 }),
            var other => new AiLogin(other, false),
        })]
        : [];
    public bool TakesOAuth { get; } = ClientRow.Property(p, "authMethods") is { ValueKind: JsonValueKind.Array } a && a.EnumerateArray().Any(x => x.GetString() == "oauth");
    public bool NeedsNoLogin { get; } = ClientRow.Property(p, "authMethods") is { ValueKind: JsonValueKind.Array } n && n.EnumerateArray().Any(x => x.GetString() == "none");
    public string Detail { get; } = string.Join(" · ", new[]
    {
        ClientRow.Flag(p, "configured") == true && (ClientRow.Property(p, "authMethods") is not { ValueKind: JsonValueKind.Array } am
            || am.EnumerateArray().All(x => x.GetString() != "none") || ClientRow.Text(p, "baseUrl") is { Length: > 0 }) ? Loc.T("Prov.SetUp") : Loc.T("Prov.NotSetUp"),
        ClientRow.Text(p, "origin") == "config" ? Loc.T("Prov.KeyFromConfig") : null,
        ClientRow.Property(p, "capabilities") is { ValueKind: JsonValueKind.Array } c && c.GetArrayLength() > 0 ? string.Join(", ", c.EnumerateArray().Select(x => x.GetString())) : null,
    }.Where(x => x is not null));
    private bool _loading = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSetKey), nameof(CanRemoveKey), nameof(CanSetBaseUrl), nameof(CanLogIn),
        nameof(MarkReady), nameof(MarkMissing), nameof(MarkOff), nameof(ShowLocalNote))] private bool _enabled = ClientRow.Flag(p, "enabled") != false;
    [ObservableProperty] private string _key = "";
    internal void Loaded() => _loading = false;
    partial void OnEnabledChanged(bool value) { if (!_loading) owner.SwitchProvider(this, value); }
    [RelayCommand] private void SetKey() { if (Key.Length > 0) owner.SetProviderKey(this, Key); Key = ""; }
    [RelayCommand] private void RemoveKey() => owner.SetProviderKey(this, null);
    // Test: the vendor asked for its models anew (it must be reachable and take the login); the outcome below it.
    [ObservableProperty] private string _testResult = "";
    [ObservableProperty] private bool _testFailed;
    [RelayCommand] private Task Test() => owner.TestProviderAsync(this);
}

// The Providers page: where the music comes from and the AI that proposes it, as the web interface's Music library,
// Online services and AI providers pages, in the style of a client's page.
public sealed partial class ProvidersViewModel : SectionedViewModel
{
    public const string Library = "Music library", Tidal = "TIDAL", Qobuz = "Qobuz", Artwork = "Artwork", AiProviders = "AI providers";
    public override string Title => Loc.T("Page.Providers");
    // The browser for a sign-in page (the view opens it).
    public event Action<Uri>? OpenUrl;
    private readonly UiTimer _tidalPoll;

    public ProvidersViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute,
        Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null) : base(execute, read)
    {
        _allSections =
        [
            new(Library, "Prov.Section.Library", "M 3,7 L 9,7 L 11,9 L 21,9 L 21,19 L 3,19 Z"),
            new(Tidal, "TIDAL", "M 7,18 a 4,4 0 0,1 0,-8 a 6,6 0 0,1 11,1 a 3.5,3.5 0 0,1 0,7 Z"),
            new(Qobuz, "Qobuz", "M 7,18 a 4,4 0 0,1 0,-8 a 6,6 0 0,1 11,1 a 3.5,3.5 0 0,1 0,7 Z"),
            new(Artwork, "Prov.Section.Artwork", "M 3,5 L 21,5 L 21,19 L 3,19 Z M 3,16 L 9,11 L 14,15 L 17,12 L 21,16 M 15,9 m -1.5,0 a 1.5,1.5 0 1,0 3,0 a 1.5,1.5 0 1,0 -3,0"),
            new(AiProviders, "Prov.Section.Ai", "M 8,15 a 4,4 0 1,1 0.01,0 M 11,12 L 21,12 L 21,15 M 17,12 L 17,15"),
        ];
        Sections = Offered();
        _tidalPoll = new UiTimer(() => _ = PollTidalAsync());
        // The sign-in is asked after only while TIDAL's page shows.
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Section) && Section != Tidal) _tidalPoll.Stop(); };
        Interval = new(Loc.T("Prov.Every"), 1, 168, 1, "h", _ => SaveProposalsSoon());
        Debounce = new(Loc.T("Prov.QuietFor"), 0, 120, 1, "min", _ => SaveProposalsSoon(), Loc.T("Prov.QuietForHint"));
        RunsPerDay = new(Loc.T("Prov.RunsADay"), 1, 24, 1, "", _ => SaveProposalsSoon());
        Tracks = new(Loc.T("Prov.Tracks"), 0, 100, 1, "", _ => SaveProposalsSoon());
        Albums = new(Loc.T("Prov.Albums"), 0, 50, 1, "", _ => SaveProposalsSoon());
        Artists = new(Loc.T("Prov.Artists"), 0, 50, 1, "", _ => SaveProposalsSoon());
        Audiobooks = new(Loc.T("Prov.Audiobooks"), 0, 50, 1, "", _ => SaveProposalsSoon());
        Keep = new(Loc.T("Prov.Keep"), 10, 1000, 10, Loc.T("Prov.OfEachKind"), _ => SaveProposalsSoon(), Loc.T("Prov.KeepHint"));
        Timeout = new(Loc.T("Prov.AgentTimeout"), 10, 600, 10, "s", _ => SaveAgentSoon());
        ToolCalls = new(Loc.T("Prov.ToolCalls"), 1, 50, 1, "", _ => SaveAgentSoon(), Loc.T("Prov.ToolCallsHint"));
        TokenBudget = new(Loc.T("Prov.TokenBudget"), 10000, 1000000, 10000, "", _ => SaveAgentSoon(), Loc.T("Prov.TokenBudgetHint"));
        Concurrent = new(Loc.T("Prov.AtOnce"), 1, 8, 1, "", _ => SaveAgentSoon(), Loc.T("Prov.AtOnceHint"));
    }

    // TIDAL and Qobuz only while the server lists them: each is activated on the server first, never here.
    private readonly ClientSection[] _allSections;
    private ClientSection[] Offered() => [.. _allSections.Where(s => s.Key switch { Tidal => HasTidal, Qobuz => HasQobuz, _ => true })];

    protected override void OnSectionOpened(string key)
    {
        if (key == Tidal && TidalCode.Length > 0) _tidalPoll.Start(TimeSpan.FromSeconds(1.5));
    }
    // A short note over the page (the shell's).
    public Action<string>? Notify { get; set; }

    private Task Send(HttpMethod method, string path, object? body, Func<MultiroomClient, CancellationToken, Task>? then = null) =>
        Execute(async (api, ct) => { await api.SendJsonAsync(method, path, body, ct); if (then is not null) await then(api, ct); });

    protected override Task ReadAsync() => Query(async (api, ct) =>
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
    // In place, row by row, a row replaced only where it changed: clearing the list emptied the page for a moment and
    // scrolled it back to the top.
    private void ApplyFolders(JsonElement? list)
    {
        var read = list is { ValueKind: JsonValueKind.Array } folders ? folders.EnumerateArray().Select(f => f.Clone()).ToList() : [];
        for (var i = 0; i < read.Count; i++)
        {
            if (i < Folders.Count && Folders[i].Raw == read[i].GetRawText()) { Folders[i].Scanning = IsScanning(Folders[i].Id); continue; }
            var item = new FolderItem(this, read[i]); item.Loaded();
            if (i < Folders.Count) Folders[i] = item; else Folders.Add(item);
        }
        while (Folders.Count > read.Count) Folders.RemoveAt(Folders.Count - 1);
    }
    private void ApplyIndexer(JsonElement? status)
    {
        var ix = ClientRow.Property(ClientRow.Property(status, "library"), "indexer");
        IndexerState = ClientRow.Number(ix, "queueDepth") is > 0 and var waiting ? Loc.T("Prov.Indexing", $"{waiting:0}") : "";
        IndexerNote = ix is null ? "" : (ClientRow.Number(ix, "queueDepth") is > 0 and var q ? Loc.T("Prov.Indexing", $"{q:0}") : Loc.T("Prov.Idle"))
            + Loc.T("Prov.IndexerCounts", $"{ClientRow.Number(ix, "scanned"):0}", $"{ClientRow.Number(ix, "indexed"):0}", $"{ClientRow.Number(ix, "failed"):0}");
    }
    private Task ReloadFolders(MultiroomClient api, CancellationToken ct) => ReloadFoldersAsync(api, ct);
    private async Task ReloadFoldersAsync(MultiroomClient api, CancellationToken ct) { ApplyFolders((await api.JsonAsync("library/folders", ct)).Clone()); UpdateSummaries(); }
    internal void ChangeFolder(FolderItem folder, object body) => _ = Send(HttpMethod.Patch, $"library/folders/{Uri.EscapeDataString(folder.Id)}", body, ReloadFolders);
    private readonly HashSet<string> _scanning = [];
    internal bool IsScanning(string id) => _scanning.Contains(id);
    internal async void ScanFolder(FolderItem folder)
    {
        _scanning.Add(folder.Id); folder.Scanning = true;
        try
        {
            var started = false;
            await Send(HttpMethod.Post, $"library/folders/{Uri.EscapeDataString(folder.Id)}/scan", null, (_, _) => { started = true; return Task.CompletedTask; });
            if (started) await ReloadLibraryAsync();
        }
        finally
        {
            _scanning.Remove(folder.Id);
            foreach (var f in Folders.Where(f => f.Id == folder.Id)) f.Scanning = false;
        }
    }
    internal void RemoveFolder(FolderItem folder) => _ = Send(HttpMethod.Delete, $"library/folders/{Uri.EscapeDataString(folder.Id)}", null, ReloadFolders);
    // Read again: the folders and the indexer, then, while it indexes, both every 3 s while the page shows (the
    // button waits meanwhile, its state beside it).
    [ObservableProperty] private string _indexerState = "";
    [RelayCommand] private Task ReloadLibraryAsync() => Query(async (api, ct) =>
    {
        await ReloadFoldersAsync(api, ct);
        await WatchIndexerAsync(api, ct);
    });
    private async Task WatchIndexerAsync(MultiroomClient api, CancellationToken ct)
    {
        for (var first = true; first || (IndexerState.Length > 0 && Section == Library); first = false)
        {
            if (!first) { await Task.Delay(3000, ct); await ReloadFoldersAsync(api, ct); }
            try { ApplyIndexer((await api.JsonAsync("status", ct)).Clone()); } catch (ApiException) { IndexerState = ""; }
        }
    }

    // Adding a folder: local, a network path, or an SMB share with its login; SMB lists the shares and directories.
    public static IReadOnlyList<SettingOption> FolderTypes { get; } = [new("local", "Prov.Local"), new("network", "Prov.Network"), new("smb", "SMB")];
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
    [RelayCommand] private Task ListSharesAsync() => Query(async (api, ct) =>
    {
        var shares = await api.SendJsonAsync(HttpMethod.Post, "library/smb/shares", SmbLogin(), ct);
        Shares = shares is { ValueKind: JsonValueKind.Array } s ? [.. s.EnumerateArray().Select(x => x.GetString()).OfType<string>()] : [];
        Directories = []; NewPath = "";
    });
    partial void OnShareChanged(string? value) { NewPath = ""; if (value is not null) _ = ListDirectoriesAsync(""); }
    // The directories below path in the share picked; one tapped goes down into it.
    private Task ListDirectoriesAsync(string path) => Query(async (api, ct) =>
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
    private static string ServiceState(JsonElement? p) => p is null ? Loc.T("Prov.NotOnServer") : ClientRow.Text(p, "state") switch
    {
        "ready" => Loc.T("Prov.Ready"), "authRequired" => Loc.T("Prov.SignInNeeded"), "unavailable" => Loc.T("Prov.Unavailable"), "disabled" => Loc.T("Prov.Off"), var s => s ?? "",
    } + (ClientRow.Text(p, "state") != "ready" && ClientRow.Text(p, "detail") is { Length: > 0 } d ? $": {d.Split(';')[0]}" : "");
    private void ApplyServices(JsonElement? providers)
    {
        if (providers is null) return; // Not read: what was offered stays.
        JsonElement? Find(string id) => providers is { ValueKind: JsonValueKind.Array } l ? l.EnumerateArray().Where(x => ClientRow.Text(x, "id") == id).Select(x => (JsonElement?)x.Clone()).FirstOrDefault() : null;
        var tidal = Find("tidal"); var qobuz = Find("qobuz");
        HasTidal = tidal is not null; HasQobuz = qobuz is not null;
        var offered = Offered();
        if (!offered.SequenceEqual(Sections)) Sections = offered;
        // Deactivated while its page was open.
        if (Section is Tidal && !HasTidal || Section is Qobuz && !HasQobuz) Section = null;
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
    private Task PollTidalAsync() => Query(async (api, ct) =>
    {
        var result = await api.JsonAsync("providers/tidal/login", ct);
        TidalState = ServiceState(ClientRow.Property(result, "status")?.Clone());
        if (ClientRow.Property(result, "login") is null) { _tidalPoll.Stop(); TidalCode = ""; UpdateSummaries(); }
    });
    // The address Qobuz's page returned to (or its code), pasted when that page cannot reach the server.
    [ObservableProperty] private string _qobuzCode = "";
    // How the sign-in goes: waiting, or the server's refusal in its own words (they name no secret).
    [ObservableProperty] private string _qobuzNote = "";
    // Qobuz signs in on its own page, which returns to the server's callback at the address this app reaches it;
    // meanwhile the server is asked every 2 s until Qobuz is ready or the sign-in expired, while Qobuz shows.
    [RelayCommand] private async Task QobuzSignInAsync()
    {
        JsonElement? login = null;
        await Execute(async (api, ct) =>
        {
            var redirect = new Uri(api.BaseUri, "/api/v1/providers/qobuz/login/callback").AbsoluteUri;
            try { login = await api.SendJsonAsync(HttpMethod.Post, "providers/qobuz/login", new { redirectUri = redirect }, ct); }
            catch (ApiException refused) { QobuzNote = refused.ServerMessage ?? refused.Message; }
        });
        if (login is not { } start || ClientRow.Text(start, "authorizeUrl") is not { } text || !Uri.TryCreate(text, UriKind.Absolute, out var url)) return;
        QobuzNote = Loc.T("Prov.QobuzNote");
        OpenUrl?.Invoke(url);
        var until = DateTimeOffset.TryParse(ClientRow.Text(start, "expiresAt"), out var e) ? e : DateTimeOffset.Now.AddMinutes(10);
        await Query(async (api, ct) =>
        {
            while (DateTimeOffset.Now < until && Section == Qobuz)
            {
                await Task.Delay(2000, ct);
                var status = await api.JsonAsync("providers/qobuz/login", ct);
                if (ClientRow.Text(status, "state") != "ready") continue;
                QobuzState = ServiceState(status); QobuzNote = ""; UpdateSummaries();
                break;
            }
        });
    }
    [RelayCommand] private Task QobuzCompleteAsync() => Execute(async (api, ct) =>
    {
        var body = new { code = QobuzCode.Trim() };
        QobuzCode = "";
        try { QobuzState = ServiceState(await api.SendJsonAsync(HttpMethod.Post, "providers/qobuz/login/complete", body, ct)); QobuzNote = ""; }
        catch (ApiException e) { QobuzNote = e.ServerMessage ?? e.Message; }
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
            new(Loc.T("Prov.Enriched"), $"{ClientRow.Number(progress, "enriched"):0}"),
            new(Loc.T("Prov.Waiting"), $"{ClientRow.Number(progress, "pending"):0}"),
            new(Loc.T("Prov.Failed"), $"{ClientRow.Number(progress, "failed"):0}", ClientRow.Number(progress, "failed") > 0),
            new(Loc.T("Prov.PicturesKept"), $"{ClientRow.Number(store, "images"):0} · {ClientRow.Number(store, "bytes") / (1L << 20):0} MB"),
            new(Loc.T("Prov.NotFound"), $"{ClientRow.Number(store, "notFound"):0}"),
        ];
    }
    private Task ReloadArtwork(MultiroomClient api, CancellationToken ct) => ReloadArtworkAsync(api, ct);
    private async Task ReloadArtworkAsync(MultiroomClient api, CancellationToken ct) { ApplyArtwork((await api.JsonAsync("artwork", ct)).Clone()); UpdateSummaries(); }
    partial void OnMusicBrainzChanged(bool value) { if (!_loading) _ = ChooseAsync("artwork", (api, ct) => api.SendJsonAsync(HttpMethod.Patch, "artwork", new { musicBrainz = value }, ct), ReloadArtwork); }
    partial void OnFanartTvChanged(bool value) { if (!_loading) _ = ChooseAsync("artwork", (api, ct) => api.SendJsonAsync(HttpMethod.Patch, "artwork", new { fanartTv = value }, ct), ReloadArtwork); }
    [RelayCommand] private Task SetFanartKeyAsync()
    {
        var key = FanartKey.Trim(); FanartKey = "";
        return key.Length == 0 ? Task.CompletedTask : Send(HttpMethod.Put, "artwork/fanarttv/key", new { key }, ReloadArtwork);
    }
    [RelayCommand] private Task RemoveFanartKeyAsync() => Send(HttpMethod.Delete, "artwork/fanarttv/key", null, ReloadArtwork);

    // --- AI defaults, proposals and providers -------------------------------------------------------------------
    public static IReadOnlyList<SettingOption> ReasoningLevels { get; } = [new("default", "Prov.Default"), new("off", "Option.Off"), new("low", "Option.Low"), new("medium", "Option.Medium"), new("high", "Option.High")];
    public static IReadOnlyList<SettingOption> WebLookups { get; } = [new("off", "Option.Off"), new("whenAvailable", "Prov.WhenAvailable")];
    public ObservableCollection<AiProviderItem> AiProviderItems { get; } = [];
    [ObservableProperty] private IReadOnlyList<AiProviderItem> _providerChoices = [];
    [ObservableProperty] private AiProviderItem? _defaultProvider;
    [ObservableProperty] private string _defaultModel = "";
    [ObservableProperty] private SettingOption? _reasoningAgent;
    [ObservableProperty] private SettingOption? _reasoningSuggestions;
    [ObservableProperty] private SettingOption? _webLookup;
    public StepValue Timeout { get; }
    public StepValue ToolCalls { get; }
    public StepValue TokenBudget { get; }
    public StepValue Concurrent { get; }
    [ObservableProperty] private bool _proposalsOn;
    // An AI provider on and set up: without one, Proposals shows only how to get one.
    [ObservableProperty] private bool _hasAi;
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
        ProviderChoices = [.. AiProviderItems];
        HasAi = AiProviderItems.Any(p => p.Enabled && p.SetUp);
        DefaultProvider = ProviderChoices.FirstOrDefault(o => o.Id == ClientRow.Text(settings, "defaultProvider"));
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
        if (!Pending("proposals"))
        {
            ProposalsOn = ClientRow.Flag(p, "enabled") == true;
            ProposalRequest = ClientRow.Text(p, "request") ?? "";
            Interval.Load(ClientRow.Number(p, "intervalHours") ?? 24); Debounce.Load(ClientRow.Number(p, "debounceMinutes") ?? 10);
            RunsPerDay.Load(ClientRow.Number(p, "maxRunsPerDay") ?? 4); Tracks.Load(ClientRow.Number(p, "tracks") ?? 25);
            Albums.Load(ClientRow.Number(p, "albums") ?? 10); Artists.Load(ClientRow.Number(p, "artists") ?? 10);
            Audiobooks.Load(ClientRow.Number(p, "audiobooks") ?? 5); Keep.Load(ClientRow.Number(p, "keep") ?? 200);
        }
        _loading = false;
    }
    private Task ReloadAi(MultiroomClient api, CancellationToken ct) => ReloadAiAsync(api, ct);
    // The AI's defaults and proposals are on the Settings page (SettingsViewModel), shown from here: read when it
    // opens, and whether a proposals run is going when Proposals opens.
    public string AiDefaultsSummary => DefaultProvider is { } p ? $"{p.Name}" + (DefaultModel.Length > 0 ? $" · {DefaultModel}" : "") : "";
    public string ProposalsSummary => ProposalsOn ? Loc.T("Prov.EveryInterval", Interval.Text) : Loc.T("Prov.BackgroundOff");
    public Task LoadAiAsync() => Query(LoadAiAsync);
    // Within a read already running (Settings').
    public async Task LoadAiAsync(MultiroomClient api, CancellationToken ct) { try { await ReloadAiAsync(api, ct); } catch (ApiException) { } }
    public async Task OpenProposalsAsync()
    {
        await LoadAiAsync();
        if (HasAi) await CheckProposalsAsync();
    }
    private async Task ReloadAiAsync(MultiroomClient api, CancellationToken ct)
    {
        ApplyAi((await api.JsonAsync("ai/settings", ct)).Clone(), (await api.JsonAsync("ai/providers", ct)).Clone());
        UpdateSummaries();
    }
    private void PatchAi(object body) => _ = ChooseAsync("ai", (api, ct) => api.SendJsonAsync(HttpMethod.Patch, "ai/settings", body, ct), ReloadAi);
    partial void OnDefaultProviderChanged(AiProviderItem? value)
    {
        ShowTiers();
        if (!_loading && value is not null) PatchAi(new { defaultProvider = value.Id });
    }
    // The default provider's processing tier, where it has tiers.
    [ObservableProperty] private IReadOnlyList<SettingOption> _tierChoices = [];
    [ObservableProperty] private SettingOption? _selectedTier;
    public bool HasTiers => TierChoices.Count > 0;
    partial void OnTierChoicesChanged(IReadOnlyList<SettingOption> value) => OnPropertyChanged(nameof(HasTiers));
    private void ShowTiers()
    {
        var was = _loading;
        _loading = true;
        try
        {
            // The provider's own tiers only (OpenAI's "default" is its standard processing, so named): with none
            // chosen it decides, which is auto where it has auto.
            TierChoices = DefaultProvider is { ServiceTiers.Count: > 0 } p
                ? [.. p.ServiceTiers.Select(t => new SettingOption(t, t switch { "default" => "Prov.Standard", "on_demand" => "Prov.OnDemand", _ => char.ToUpperInvariant(t[0]) + t[1..] }))] : [];
            SelectedTier = TierChoices.FirstOrDefault(o => o.Value == (DefaultProvider?.ServiceTier ?? "auto"));
        }
        finally { _loading = was; }
    }
    partial void OnSelectedTierChanged(SettingOption? value)
    {
        if (!_loading && value is not null && DefaultProvider is { } p)
            PatchAi(new { serviceTiers = new Dictionary<string, string> { [p.Id] = value.Value } });
    }
    // The default model, picked in a popup from the default provider's models (read when it opens), filtered by what
    // is typed; what is typed can be used as it is; empty is the provider's own.
    [ObservableProperty] private bool _modelDialog;
    [ObservableProperty] private string _modelFilter = "";
    [ObservableProperty] private string _modelNote = "";
    private IReadOnlyList<SettingOption> _models = [];
    [ObservableProperty] private IReadOnlyList<SettingOption> _shownModels = [];
    public string DefaultModelLabel => DefaultModel.Length > 0 ? DefaultModel : Loc.T("Prov.ProvidersOwn");
    partial void OnDefaultModelChanged(string value) => OnPropertyChanged(nameof(DefaultModelLabel));
    partial void OnModelFilterChanged(string value) => FilterModels();
    private void FilterModels()
    {
        var typed = ModelFilter.Trim();
        var matching = _models.Where(m => typed.Length == 0 || m.Label.Contains(typed, StringComparison.CurrentCultureIgnoreCase)
            || m.Value.Contains(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        ShownModels = [new("", "Prov.ProvidersOwn"),
            .. typed.Length > 0 && !_models.Any(m => m.Value == typed) ? [new SettingOption(typed, Loc.T("Prov.Use", typed))] : Array.Empty<SettingOption>(), .. matching];
    }
    [RelayCommand] private Task OpenModelsAsync()
    {
        ModelFilter = ""; _models = []; ModelNote = Loc.T(DefaultProvider is null ? "Prov.PickProvider" : "Prov.ReadingModels");
        FilterModels(); ModelDialog = true;
        if (DefaultProvider is not { } provider) return Task.CompletedTask;
        return Query(async (api, ct) =>
        {
            try
            {
                var list = await api.JsonAsync($"ai/providers/{Uri.EscapeDataString(provider.Id)}/models", ct);
                _models = list.ValueKind == JsonValueKind.Array
                    ? [.. list.EnumerateArray().Select(m => (Id: ClientRow.Text(m, "id"), Name: ClientRow.Text(m, "displayName")))
                        .Where(m => m.Id is not null).Select(m => new SettingOption(m.Id!, m.Name is { Length: > 0 } n && n != m.Id ? $"{n} ({m.Id})" : m.Id!))]
                    : [];
                ModelNote = _models.Count == 0 ? Loc.T("Prov.NoModels", provider.Name) : "";
            }
            catch (ApiException e) { ModelNote = e.Message; }
            FilterModels();
        });
    }
    [RelayCommand] private void CloseModels() => ModelDialog = false;
    [RelayCommand] private void PickModel(SettingOption model)
    {
        ModelDialog = false;
        DefaultModel = model.Value;
        PatchAi(new { defaultModel = model.Value });
    }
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
    // A run asked for: a note, then Run now waits (spinner, "Proposals calculating…") until the run has finished, as
    // the proposals.running and .changed events tell (CheckProposalsAsync).
    [ObservableProperty] private bool _proposalsRunning;
    [RelayCommand] private async Task RefreshProposalsAsync()
    {
        ProposalsRunning = true;
        Notify?.Invoke(Loc.T("Prov.Calculating"));
        var asked = false;
        await Execute(async (api, ct) =>
        {
            var run = await api.SendJsonAsync(HttpMethod.Post, "ai/proposals/refresh", null, ct);
            asked = true;
            ProposalsRunning = IsRunning(run);
        });
        if (!asked) ProposalsRunning = false;
    }
    // Whether the household's newest run is still going; read when Proposals opens and on the proposals events.
    public Task CheckProposalsAsync() => Query(async (api, ct) => ProposalsRunning = IsRunning(ClientRow.Property(await api.JsonAsync("ai/proposals", ct), "run")));
    private static bool IsRunning(JsonElement? run) => run is { ValueKind: JsonValueKind.Object } r && ClientRow.Property(r, "finished") is not { ValueKind: not JsonValueKind.Null };
    internal void SwitchProvider(AiProviderItem provider, bool on)
    {
        var off = new HashSet<string>(ClientRow.Property(_aiSettings, "disabledProviders") is { ValueKind: JsonValueKind.Array } d
            ? d.EnumerateArray().Select(x => x.GetString()).OfType<string>() : []);
        if (on) off.Remove(provider.Id); else off.Add(provider.Id);
        PatchAi(new { disabledProviders = off.ToArray() });
    }
    internal Task TestProviderAsync(AiProviderItem provider)
    {
        provider.TestResult = ""; provider.TestFailed = false;
        return Query(async (api, ct) =>
        {
            try
            {
                var models = await api.JsonAsync($"ai/providers/{Uri.EscapeDataString(provider.Id)}/models?refresh=true", ct);
                provider.TestResult = Loc.T("Prov.Works", models.ValueKind == JsonValueKind.Array ? models.GetArrayLength() : 0);
            }
            catch (ApiException e) { provider.TestResult = e.Message; provider.TestFailed = true; }
        });
    }
    internal void SetProviderBaseUrl(AiProviderItem provider, string url) =>
        PatchAi(new { baseUrls = new Dictionary<string, string> { [provider.Id] = url } });
    // The vendor's page returns to the server's own callback at the address this app reaches it (it takes no token
    // and completes the login); meanwhile the list is read every 2 s until the provider's login changed or the login
    // expired, while AI providers shows. The vendor must accept that return address, as for the web interface's.
    internal async Task LogInAsync(AiProviderItem provider)
    {
        JsonElement? start = null;
        await Execute(async (api, ct) =>
        {
            var redirect = new Uri(api.BaseUri, "/api/v1/ai/login/callback").AbsoluteUri;
            start = await api.SendJsonAsync(HttpMethod.Post, $"ai/providers/{Uri.EscapeDataString(provider.Id)}/login", new { redirectUri = redirect }, ct);
        });
        if (ClientRow.Text(start, "authorizeUrl") is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var authorize)) return;
        OpenUrl?.Invoke(authorize);
        var until = DateTimeOffset.TryParse(ClientRow.Text(start, "expiresAt"), out var e) ? e : DateTimeOffset.Now.AddMinutes(10);
        await Query(async (api, ct) =>
        {
            while (DateTimeOffset.Now < until && Section == AiProviders)
            {
                await Task.Delay(2000, ct);
                await ReloadAiAsync(api, ct);
                if (AiProviderItems.FirstOrDefault(p => p.Id == provider.Id) is { } now && (now.HasToken != provider.HasToken || now.HasKey != provider.HasKey)) break;
            }
        });
    }
    internal void SetProviderKey(AiProviderItem provider, string? key) => _ = key is null
        ? Send(HttpMethod.Delete, $"ai/providers/{Uri.EscapeDataString(provider.Id)}/key", null, ReloadAi)
        : Send(HttpMethod.Put, $"ai/providers/{Uri.EscapeDataString(provider.Id)}/key", new { key }, ReloadAi);

    private void UpdateSummaries()
    {
        foreach (var section in Sections)
            section.Summary = section.Key switch
            {
                Library => Folders.Count == 0 ? Loc.T("Prov.NoFolders") : Loc.T("Prov.FoldersReady", Folders.Count, Folders.Count(f => f.Ready)),
                Tidal => TidalState,
                Qobuz => QobuzState,
                Artwork => string.Join(" · ", new[] { MusicBrainz ? "MusicBrainz" : null, FanartTv ? "fanart.tv" : null }.Where(x => x is not null)) is { Length: > 0 } on ? on : Loc.T("Prov.Off"),
                _ => Loc.T("Prov.SetUpCount", AiProviderItems.Count(p => p.SetUp), AiProviderItems.Count),
            };
    }
}
