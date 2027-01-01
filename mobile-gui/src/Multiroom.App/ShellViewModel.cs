using Avalonia.Threading;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

public partial class ShellViewModel : ObservableObject
{
    private ControllerSession? _session;
    // What a page reads ends when it is left; a change goes on until it is done, or its session ends (_life).
    private CancellationTokenSource _page = new();
    private CancellationTokenSource _life = new();
    private readonly SemaphoreSlim _writes = new(1);
    private int _pending;
    private bool _initialized;
    private string? _connectedAddress;
    private string? _connectedServerId;
    private readonly SemaphoreSlim _settings = new(1);
    private readonly string _preferencesPath;
    // The preferences as last read or written.
    private Preferences? _stored;
    private readonly Func<TimeSpan, CancellationToken, IAsyncEnumerable<DiscoveredServer>> _discovery;
    private readonly Func<string, string?, MultiroomClient> _newClient;
    private string _beforeVolume = "Home";
    // The page an album was opened from, for back once Browse has no history of its own.
    private string? _beforeBrowse;
    // Home's "See all" shelf as it was when Home was last left, opened again when back returns to Home.
    private HomeShelf? _homeShelf;
    // The pages left on the way here, oldest first, for back. Opening one of them again returns to it, so a page
    // is in it once at most. Home is where it starts: back on Home leaves the app.
    private readonly List<string> _history = [];
    public IReadOnlyList<string> Pages { get; } = ["Home", "Search", "Browse", "Playlists", "My stations", "Timed plays", "Favourites", "Recommendations", "Queue", "Clients", "Client", "Providers", "Updates", "Assistant", "Now Playing", "Volume", "Zone Setup", "Settings", "Servers", "Server"];
    // The menu's pages, for now only these; the others are reached from the header, the zone bar and Home.
    // Another language: every text the shell and its pages' models give is read again (the menu's names follow
    // Language).
    private readonly Action _relocalize;
    private void Relocalize()
    {
        OnPropertyChanged(string.Empty);
        foreach (var page in new Action[] { Playback.Relocalize, Browser.Relocalize, Search.Relocalize, Collections.Relocalize, Clients.Relocalize,
            Clients.Detail.Relocalize, Clients.Detail.Eq.Relocalize, Settings.Relocalize, ProviderSettings.Relocalize, Playlists.Relocalize,
            Stations.Relocalize, TimedPlays.Relocalize, Updates.Relocalize, Assistant.Relocalize, Servers.Relocalize, Home.Relocalize }) page();
    }
    public IReadOnlyList<string> MenuPages { get; } = ["Home", "Browse", "Playlists", "My stations", "Clients", "Timed plays", "Assistant", "Providers", "Updates", "Servers", "Settings"];
    // The menu: the hamburger opens a rail of icons beside the page, open until the hamburger closes it; its
    // first entry expands it with the pages' names, folded again once a page is picked.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MenuShown))] private bool _isMenuOpen;
    [ObservableProperty] private bool _isMenuExpanded;
    // Opened, the menu's Updates badge is read again (at most once a minute).
    partial void OnIsMenuOpenChanged(bool value) { if (!value) IsMenuExpanded = false; else if (_session is not null) _ = Updates.RefreshCountAsync(); }
    [RelayCommand] private void ToggleMenu() => IsMenuOpen = !IsMenuOpen;
    // The menu shown while a swipe drags it out or in (MainView), before it settles open or closed.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MenuShown))] private bool _menuDragging;
    public bool MenuShown => IsMenuOpen || MenuDragging;
    // On a page's sub-page (a section of Settings, Providers or a client, a client's page, an open playlist or
    // folder, a Home shelf's "See all") the hamburger is a back arrow: one step back, as the phone's back.
    public bool ShowBack => IsClient || IsQueue || IsSearch || IsNowPlaying || IsVolume || IsZoneSetup
        || Sectioned?.Section is not null || IsPlaylists && (Playlists.IsOpen || Playlists.InFolder) || IsStations && (Stations.IsOpen || Stations.InFolder) || IsTimedPlays && TimedPlays.IsOpen || IsAssistant && Assistant.IsChatOpen || IsBrowser && !Browser.IsSources || IsHome && Home.IsShelfOpen;
    // A page picked in the menu closes it (Settings → App), on by default.
    [ObservableProperty] private bool _closeMenuOnPick = true;
    partial void OnCloseMenuOnPickChanged(bool value) { if (value != (_stored?.CloseMenuOnPick ?? true)) _ = SavePreferencesAsync(); }
    [RelayCommand] private void ExpandMenu() { IsMenuOpen = true; IsMenuExpanded = !IsMenuExpanded; }
    public PlaybackViewModel Playback { get; }
    public BrowserViewModel Browser { get; }
    public SearchViewModel Search { get; }
    public CollectionsViewModel Collections { get; }
    public ClientsViewModel Clients { get; }
    public SettingsViewModel Settings { get; }
    public ProvidersViewModel ProviderSettings { get; }
    public bool IsProviders => SelectedPage == "Providers";
    public UpdatesViewModel Updates { get; }
    public bool IsUpdates => SelectedPage == "Updates";
    // The page made of sections that shows, if one does: its heading and back follow its section.
    private SectionedViewModel? Sectioned => IsAppSettings ? Settings : IsProviders ? ProviderSettings : null;
    public ServersViewModel Servers { get; }
    public HomeViewModel Home { get; }
    public ShellViewModel(Func<TimeSpan, CancellationToken, IAsyncEnumerable<DiscoveredServer>>? discovery = null,
        string? preferencesPath = null, Func<string, string?, MultiroomClient>? clientFactory = null)
    {
        _discovery = discovery ?? ServerDiscovery.BrowseAsync;
        _preferencesPath = preferencesPath ?? Preferences.DefaultPath;
        _newClient = clientFactory ?? ((address, token) => new MultiroomClient(address, token));
        // The language before any text is made: the one picked, else the phone's.
        _chosenLanguage = Preferences.ReadLanguage(_preferencesPath);
        Loc.Use(_chosenLanguage ?? Loc.SystemLanguage());
        Playback = new(WriteAsync);
        Browser = new(ReadAsync, () => Playback.SelectedZone, Playback.ZoneNameOf, KeepAsync);
        Search = new(ReadAsync);
        Collections = new(WriteAsync, () => Playback.SelectedZone, Playback.ZoneNameOf, ReadInTurnAsync);
        Clients = new(WriteAsync, () => _session?.Client, ReadAsync);
        Settings = new(WriteAsync, this, ReadAsync);
        // A client by the name the Clients page shows it by.
        Assistant = new(() => _session?.Client, () => Playback.SelectedZone) { Notify = Notify, AskDelete = ShowDeleteSheet };
        Assistant.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AssistantViewModel.IsChatOpen) or nameof(AssistantViewModel.Title)) OnPropertyChanged(nameof(Heading));
            if (e.PropertyName == nameof(AssistantViewModel.IsChatOpen)) OnPropertyChanged(nameof(ShowBack));
        };
        Updates = new(WriteAsync, () => _session?.Client, id => Clients.Clients.FirstOrDefault(c => c.Id == id)?.Name ?? id,
            id => Clients.Clients.FirstOrDefault(c => c.Id == id)?.Place ?? "", Clients);
        Clients.Updates = Updates;
        ProviderSettings = new(WriteAsync, ReadAsync) { Notify = Notify };
        foreach (var page in new SectionedViewModel[] { Settings, ProviderSettings })
            page.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SectionedViewModel.Heading) && Sectioned == page) OnPropertyChanged(nameof(Heading));
                if (args.PropertyName == nameof(SectionedViewModel.Section)) OnPropertyChanged(nameof(ShowBack));
            };
        Clients.DetailRequested += () => SelectedPage = "Client";
        // Forgotten: back to the list.
        Clients.Detail.Closed += () => { if (IsClient && !GoBack()) SelectedPage = "Clients"; };
        Clients.Detail.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(ClientDetailViewModel.Heading) && IsClient) OnPropertyChanged(nameof(Heading)); };
        Servers = new(ConnectDiscoveredAsync, _discovery);
        Home = new(ReadAsync, () => Playback.SelectedZone, Playback.ZoneNameOf, KeepAsync);
        Home.KeepQueueOnPlayNow = Browser.KeepQueueOnPlayNow = Collections.KeepQueueOnPlayNow = () => PlayNowKeepsQueue;
        Home.QueueChanged += () => _session?.Refresh();
        Home.PlayedIn += zone => Playback.SelectedZone = zone;
        void OpenInBrowse(NodeReference node, string title)
        {
            _beforeBrowse = SelectedPage; SelectedPage = "Browse";
            _ = Browser.OpenNodeAsync(node, title);
        }
        Home.OpenRequested += OpenInBrowse;
        Search.OpenRequested += OpenInBrowse;
        Search.SheetRequested += item => Home.OpenSheetCommand.Execute(item);
        Search.SourceName = id => Providers.FirstOrDefault(p => p.Id == id)?.DisplayName is { Length: > 0 } name ? name
            : id.Length > 0 ? char.ToUpperInvariant(id[0]) + id[1..] : id;
        Search.RecentChanged += () => _ = SavePreferencesAsync();
        Playlists = new(WriteAsync, ReadInTurnAsync);
        Playlists.Notified += Notify;
        Playlists.PlayRequested += item => Home.OpenSheetCommand.Execute(item);
        Playlists.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaylistsViewModel.Heading)) OnPropertyChanged(nameof(Heading));
            if (e.PropertyName == nameof(PlaylistsViewModel.IsOpen)) OnPropertyChanged(nameof(PlaylistOpen));
            if (e.PropertyName is nameof(PlaylistsViewModel.IsOpen) or nameof(PlaylistsViewModel.Folder)) OnPropertyChanged(nameof(ShowBack));
        };
        Stations = new(WriteAsync, ReadInTurnAsync);
        Stations.Notified += Notify;
        Stations.PlayRequested += item => Home.OpenSheetCommand.Execute(item);
        Stations.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StationsViewModel.Heading)) OnPropertyChanged(nameof(Heading));
            if (e.PropertyName is nameof(StationsViewModel.IsOpen) or nameof(StationsViewModel.Folder)) OnPropertyChanged(nameof(ShowBack));
        };
        TimedPlays = new(WriteAsync, () => Playback.AllRooms, ReadAsync) { AskDelete = ShowDeleteSheet };
        TimedPlays.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TimedPlaysViewModel.PageHeading)) OnPropertyChanged(nameof(Heading));
            if (e.PropertyName == nameof(TimedPlaysViewModel.IsOpen)) OnPropertyChanged(nameof(ShowBack));
        };
        Collections.QueueChanged += () => _session?.Refresh();
        Collections.Warned += message => Error = message;
        Collections.SheetRequested += item => Home.OpenSheetCommand.Execute(item);
        Collections.Artwork = () => Browser.Artwork;
        Collections.RecommendationsRequested += () => SelectedPage = "Recommendations";
        Browser.CollectionRequested += (page, media) =>
        {
            if (page == "Playlists") Playlists.PendingMedia = media;
            else Collections.PendingMedia = media;
            SelectedPage = page;
            if (page == "Recommendations") _ = Collections.MoreLikeCommand.ExecuteAsync("pending");
        };
        Browser.QueueChanged += () => _session?.Refresh();
        Browser.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(Browser.IsDetail) or nameof(Browser.IsBrowsing)) OnPropertyChanged(nameof(ShowContentHeader));
            if (args.PropertyName == nameof(Browser.IsSources)) OnPropertyChanged(nameof(ShowBack));
        };
        Browser.SheetRequested += item => Home.OpenSheetCommand.Execute(item);
        Browser.MarksChanged += () => _ = Home.RefreshAsync();
        Home.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(HomeViewModel.IsShelfOpen)) OnPropertyChanged(nameof(ShowBack)); };
        // Update zone closes Zone Setup.
        Playback.AutoFillSwitched += on => Notify(Loc.T(on ? "Shell.ProposalsOn" : "Shell.ProposalsOff"));
        Playback.MembershipSaved += () => { if (IsZoneSetup && !GoBack()) SelectedPage = "Home"; };
        Playback.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Playback.SelectedZone) && _connectedAddress is not null) _ = SavePreferencesAsync();
            if (args.PropertyName == nameof(Playback.HasZone)) OnPropertyChanged(nameof(ShowZoneBar));
            if (args.PropertyName == nameof(Playback.CurrentMarkItem) && IsNowPlaying && _session is not null) _ = RefreshCurrentMarksAsync();
        };
        Loc.Watch(_relocalize = Relocalize);
    }
    [ObservableProperty] private string _selectedPage = "Servers";
    [ObservableProperty] private string _address = "http://127.0.0.1:4725";
    [ObservableProperty] private string _token = "";
    [ObservableProperty] private string _connection = Loc.T("Shell.NotConnected");
    [ObservableProperty] private string _error = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTopProgress))] private bool _isBusy;
    [ObservableProperty] private bool _isWide;
    [ObservableProperty] private bool _isCompact;
    [ObservableProperty] private bool _connected;
    // The demo (DemoServer): a made-up home inside the app, until it is left or a real server is connected. Nothing of it
    // is saved, and the app's settings are then as they were before.
    [ObservableProperty] private bool _isDemo;
    [RelayCommand] private async Task StartDemoAsync()
    {
        StopSearch();
        await ConnectCoreAsync(null, demo: true);
    }
    [RelayCommand] private async Task LeaveDemoAsync()
    {
        if (!IsDemo) return;
        await DisconnectAsync();
        EndDemo();
        SelectedPage = "Servers"; _history.Clear();
    }
    private void EndDemo()
    {
        ApplyPreferences(_stored ?? new Preferences(Address));
        _chosenLanguage = _stored?.Language; Loc.Use(_chosenLanguage ?? Loc.SystemLanguage());
        IsDemo = false;
    }
    partial void OnConnectedChanged(bool value) => ShowConnectedServer();
    private void ShowConnectedServer() =>
        Servers.Current = Connected && _connectedAddress is { } address ? new(_connectedServerId, address) : null;
    [ObservableProperty] private IReadOnlyList<ProviderView> _providers = [];
    public string Heading => IsClient ? Clients.Detail.Heading : IsPlaylists ? Playlists.Heading : IsStations ? Stations.Heading : IsTimedPlays ? TimedPlays.PageHeading : IsAssistant && Assistant.IsChatOpen ? Assistant.Title : Sectioned?.Heading ?? Loc.T("Page." + SelectedPage);
    public bool IsHome => SelectedPage == "Home";
    public bool IsSettings => SelectedPage == "Server";
    public bool IsServers => SelectedPage == "Servers";
    // The server list and the manual form. Before a server is connected they have the plain fullscreen chrome
    // (IsSetup): GALDRUN only on top, no navigation; once one is, the usual header and menu, as any page. Never the
    // bottom bar.
    public bool IsChooser => IsServers || IsSettings;
    public bool IsSetup => IsChooser && !HasSession;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSetup))] private bool _hasSession;
    public bool IsQueue => SelectedPage == "Queue";
    public bool IsNowPlaying => SelectedPage == "Now Playing";
    // An album page starts with its cover, the volume page with its rooms: no brand, connection, heading or refresh above it.
    public bool ShowContentHeader => !IsHome && !IsClients && !IsClient && !IsUpdates && !IsAssistant && !IsPlaylists && !IsStations && !IsTimedPlays && Sectioned is null && !IsNowPlaying && !IsVolume && !IsZoneSetup && !IsQueue && !IsSearch && !IsBrowser;
    // Not on Now Playing: its transport buttons and the waking pill show what it waits for.
    public bool ShowTopProgress => IsBusy && _busyShown && !IsNowPlaying;
    public bool IsVolume => SelectedPage == "Volume";
    // The selected zone's rooms, opened from the zone's name on the zone bar.
    public bool IsZoneSetup => SelectedPage == "Zone Setup";
    // The chooser pages are pure pickers/forms: the bottom bar never shows
    // there, connected or not.
    // Zone Setup covers it (MainView), rather than hiding it, so Now Playing beneath keeps its place while Zone Setup rises.
    public bool ShowZoneBar => Playback.HasZone && !IsVolume && !IsChooser;
    public bool IsSearch => SelectedPage == "Search";
    public bool IsBrowser => SelectedPage == "Browse";
    public bool IsCollections => SelectedPage is "Favourites" or "Recommendations";
    public PlaylistsViewModel Playlists { get; }
    public bool IsPlaylists => SelectedPage == "Playlists";
    // An open playlist puts its actions in the header bar, as the queue does.
    public bool PlaylistOpen => IsPlaylists && Playlists.IsOpen;
    // My stations: the household's own stations, a station opened as a page of its own (back closes it).
    public StationsViewModel Stations { get; }
    public bool IsStations => SelectedPage == StationsViewModel.Title;
    // Timed plays: a list, one opened as a page of its own (back closes it).
    public TimedPlaysViewModel TimedPlays { get; }
    public bool IsTimedPlays => SelectedPage == "Timed plays";
    public bool IsClients => SelectedPage == "Clients";
    // One client's page, opened from Clients; its sections are pages of their own within it (back closes one).
    public bool IsClient => SelectedPage == "Client";
    // The app's own settings ("Server" is the manual connection form).
    public bool IsAppSettings => SelectedPage == "Settings";
    // The app's CPU use over the page (PerformanceView), saved with the preferences.
    [ObservableProperty] private bool _showPerformance;
    partial void OnShowPerformanceChanged(bool value) { if (value != (_stored?.ShowPerformance ?? false)) _ = SavePreferencesAsync(); }
    // What "Play now" does (PlayNow): off replaces the zone's queue, on puts the music after what plays and plays it.
    [ObservableProperty] private bool _playNowKeepsQueue;
    partial void OnPlayNowKeepsQueueChanged(bool value) { if (value != (_stored?.PlayNowKeepsQueue ?? false)) _ = SavePreferencesAsync(); }
    // What the queue's Clear does: off keeps the playing track, on removes it too and stops the zone.
    [ObservableProperty] private bool _clearStopsPlaying;
    partial void OnClearStopsPlayingChanged(bool value)
    {
        Playback.ClearStopsPlaying = value;
        if (value != (_stored?.ClearStopsPlaying ?? false)) _ = SavePreferencesAsync();
    }
    // Rooms that are offline in the zone switcher and Zone Setup.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OfflineRoomsChoice))] private OfflineRooms _offlineRooms = OfflineRooms.GreyedOut;
    partial void OnOfflineRoomsChanged(OfflineRooms value)
    {
        Playback.OfflineRooms = value;
        if (value != (_stored?.OfflineRooms ?? OfflineRooms.GreyedOut)) _ = SavePreferencesAsync();
    }
    public static IReadOnlyList<SettingOption> OfflineRoomsChoices { get; } = [new(nameof(OfflineRooms.Yes), "Option.Yes"),
        new(nameof(OfflineRooms.No), "Option.No"), new(nameof(OfflineRooms.GreyedOut), "Option.GreyedOut")];
    public SettingOption? OfflineRoomsChoice
    {
        get => OfflineRoomsChoices.First(o => o.Value == OfflineRooms.ToString());
        set { if (value is not null) OfflineRooms = Enum.Parse<OfflineRooms>(value.Value); }
    }
    // Talking to Galdrun's AI: the header's microphone, shown only when switched on (Settings → App).
    [ObservableProperty] private bool _showAssistant;
    partial void OnShowAssistantChanged(bool value) { if (value != (_stored?.ShowAssistant ?? false)) _ = SavePreferencesAsync(); }
    // What a header command does shown step by step over the page (AssistantViewModel.Steps), saved with the preferences.
    [ObservableProperty] private bool _showCommandSteps = true;
    partial void OnShowCommandStepsChanged(bool value)
    {
        Assistant.ShowSteps = value;
        if (!value) Assistant.StepsOpen = false;
        if (value != (_stored?.ShowCommandSteps ?? true)) _ = SavePreferencesAsync();
    }
    // The app's language (Settings → App, first): the phone's until one is picked, which is saved with the preferences.
    public IReadOnlyList<Loc.Language> Languages => Loc.Languages;
    private string? _chosenLanguage;
    public Loc.Language Language
    {
        get => Loc.Languages.First(l => l.Code == Loc.Current);
        set
        {
            if (value is null || value.Code == Loc.Current) return;
            _chosenLanguage = value.Code;
            Loc.Use(value.Code);
            _ = SavePreferencesAsync();
        }
    }
    public AssistantViewModel Assistant { get; }
    // The delete sheet: a held row's one action (a chat, a timed play), sliding up as the item sheet; Delete deletes at
    // once, the dimmed rest (or Back) closes it.
    [ObservableProperty] private bool _isDeleteSheetOpen;
    [ObservableProperty] private string _deleteSheetTitle = "";
    [ObservableProperty] private string _deleteSheetDetail = "";
    private Func<Task>? _deleteSheetAction;
    private void ShowDeleteSheet(string title, string detail, Func<Task> delete)
    {
        DeleteSheetTitle = title; DeleteSheetDetail = detail; _deleteSheetAction = delete; IsDeleteSheetOpen = true;
    }
    [RelayCommand] public void CloseDeleteSheet() => IsDeleteSheetOpen = false;
    [RelayCommand] private Task DeleteSheetItem()
    {
        IsDeleteSheetOpen = false;
        var delete = _deleteSheetAction; _deleteSheetAction = null;
        return delete?.Invoke() ?? Task.CompletedTask;
    }
    public bool IsAssistant => SelectedPage == "Assistant";
    // The header's microphone: a command to Galdrun, the page staying as it is (talks are the Assistant page's).
    // Tappable while one runs: that one is stopped and a new one heard (AssistantViewModel.CommandAsync).
    [RelayCommand(AllowConcurrentExecutions = true)] private Task Talk() => Assistant.CommandAsync();
    public bool ShowSideQueue => IsWide && !IsQueue;
    public bool HasError => Error.Length != 0;
    // The connecting page: over everything while the app searches for its server, at a start and whenever the
    // connection drops (SearchAsync). After SplashTime it offers Manual; the search goes on until a server is
    // connected, the picker opens or Manual is chosen.
    public TimeSpan SplashTime { get; set; } = TimeSpan.FromSeconds(4);
    // One browse of the search, and the least time between two (a browse that fails at once must not spin).
    public TimeSpan SearchRound { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan SearchRest { get; set; } = TimeSpan.FromSeconds(1);
    // A remembered server that does not announce itself is tried at its last address this often.
    public TimeSpan StoredRetry { get; set; } = TimeSpan.FromSeconds(10);
    // A dropped connection the session mends within this time shows no connecting page, only the header's
    // "Reconnecting…". Android (Motorola's freezer) stops the app while another screen is in front, the system's file
    // picker as well: its event stream then fails once on return, and the page flashed over the screen.
    public TimeSpan LostGrace { get; set; } = TimeSpan.FromSeconds(4);
    private IDisposable? _lostTimer;
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private bool _showManual;
    // What the connecting page says: the server it connects to, or that it searches for one.
    [ObservableProperty] private string _connectingText = "Searching for server…";
    // How long connecting may take before it fails (the HTTP client itself waits as long as the system lets it).
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
    private CancellationTokenSource? _search;
    private IDisposable? _manualTimer;
    // The page left for Manual while a lost connection was waited for; it opens again once the connection is back.
    private string? _lostFrom;
    // The search Manual interrupted, resumed when back leaves the Manual page.
    private (string? ServerId, bool Startup) _searching;
    private (string? ServerId, bool Startup)? _resumeSearch;
    private void StopSearch()
    {
        _search?.Cancel(); _search = null;
        _manualTimer?.Dispose(); _manualTimer = null;
        IsConnecting = false; ShowManual = false;
    }
    [RelayCommand] private void OpenManual()
    {
        var from = _session is not null ? SelectedPage : null;
        var resume = _search is not null ? _searching : ((string?, bool)?)null;
        StopSearch();
        SelectedPage = "Server"; _lostFrom = from; _resumeSearch = resume;
    }

    // Searches the network for Galdrun servers until the search ends (StopSearch), behind the connecting page.
    // serverId: the server to find again (remembered, or the one whose connection dropped); it is connected as soon
    // as it answers. At a start, a remembered server that never answers is also tried at its last address; with no
    // server remembered, once SplashTime has passed one server that answered is connected and several open the
    // picker. After a drop with no id (a manual address) nothing is browsed: the session reconnects by itself.
    private async Task SearchAsync(string? serverId, bool startup)
    {
        _search?.Cancel(); _manualTimer?.Dispose();
        var search = _search = new CancellationTokenSource();
        _searching = (serverId, startup);
        var ct = search.Token;
        IsConnecting = true; ShowManual = false;
        ConnectingText = serverId is not null ? Loc.T("Shell.ConnectingTo", DiscoveredServer.DisplayName(serverId))
            : startup ? Loc.T("Shell.SearchingForServer") : Loc.T("Shell.ConnectingTo", HostOf(_connectedAddress ?? Address));
        _manualTimer = DispatcherTimer.RunOnce(() => { if (_search == search) ShowManual = true; }, SplashTime);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? triedStored = null;
        var found = new List<DiscoveredServer>();
        static bool Same(DiscoveredServer server, string id) => server.Instance.Equals(id, StringComparison.OrdinalIgnoreCase);
        while (!ct.IsCancellationRequested)
        {
            var round = System.Diagnostics.Stopwatch.StartNew();
            DiscoveredServer? match = null;
            if (serverId is not null || startup)
                try
                {
                    await foreach (var server in _discovery(SearchRound, ct))
                    {
                        if (serverId is not null) { if (Same(server, serverId)) { match = server; break; } continue; }
                        found.RemoveAll(other => Same(other, server.Instance)); found.Add(server);
                        if (clock.Elapsed >= SplashTime) break;
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or System.Net.Sockets.SocketException or ObjectDisposedException) { }
            if (ct.IsCancellationRequested) return;
            // Found again after the connection dropped: the page stays as it was.
            if (match is not null) await ConnectDiscoveredAsync(match, resume: !startup);
            else if (serverId is null && startup && found.Count > 0 && clock.Elapsed >= SplashTime)
            {
                if (found.Count > 1)
                {
                    StopSearch();
                    Servers.Show(found);
                    SelectedPage = "Servers";
                    return;
                }
                await ConnectDiscoveredAsync(found[0]);
                found.Clear();
            }
            else if (serverId is not null && startup && clock.Elapsed >= SplashTime
                && (triedStored is not { } at || clock.Elapsed - at >= StoredRetry))
            { triedStored = clock.Elapsed; await ConnectCoreAsync(serverId); }
            if (_search != search) return; // connected, or the search was replaced
            var rest = SearchRest - round.Elapsed;
            if (rest > TimeSpan.Zero)
                try { await Task.Delay(rest, ct); } catch (OperationCanceledException) { return; }
        }
    }
    // An error shows as a toast over the page for a few seconds; Error itself stays until the next request.
    public TimeSpan ErrorShown { get; set; } = TimeSpan.FromSeconds(5);
    [ObservableProperty] private bool _showError;
    // A short note over the page that something took effect (AI proposals on or off), gone after NoticeShown.
    public TimeSpan NoticeShown { get; set; } = TimeSpan.FromSeconds(2.5);
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private bool _showNotice;
    private IDisposable? _hideNotice;
    public void Notify(string text)
    {
        Notice = text; ShowNotice = true;
        _hideNotice?.Dispose();
        // A longer note (Galdrun's answer) stays long enough to be read: about 15 characters a second, at most 12 s.
        var shown = TimeSpan.FromSeconds(Math.Min(Math.Max(NoticeShown.TotalSeconds, text.Length / 15.0), 12));
        _hideNotice = DispatcherTimer.RunOnce(() => ShowNotice = false, shown);
    }
    // Pending news from the server, behind the header bar's info icon instead of in a page.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasInfo))] private string _info = "";
    public bool HasInfo => Info.Length != 0;
    public static string LibraryUpdating => Loc.T("Shell.LibraryUpdating");
    // The indexer's count of new or changed files and its passes, as last seen (none before the first
    // indexer.progress), and while an update shows, the pass that must end before the pages are read again.
    private long? _libraryChanges;
    private long _libraryPasses;
    private long? _libraryUntilPass;

    // New or changed music shows the info; once the indexer has finished a pass after that with no folder
    // waiting, the open page is read again by itself and the info goes.
    public void LibraryProgress(IndexerStatus status)
    {
        var changes = status.Indexed + status.Failed;
        // Counts below the last ones: the server started again and counts from 0. An update it was in ends with its
        // first whole pass.
        if (status.Passes < _libraryPasses || changes < _libraryChanges)
        {
            _libraryChanges = changes; _libraryPasses = 0;
            if (_libraryUntilPass is not null) _libraryUntilPass = 0;
        }
        if (changes > (_libraryChanges ?? changes)) { _libraryUntilPass ??= _libraryPasses; Info = LibraryUpdating; }
        _libraryChanges = changes;
        if (_libraryUntilPass is { } pass && status.Passes > pass && status.QueueDepth == 0)
        {
            _libraryUntilPass = null; Info = "";
            RefreshLibraryPage();
        }
        _libraryPasses = status.Passes;
    }
    private void ForgetLibraryProgress() { Info = ""; _libraryChanges = null; _libraryPasses = 0; _libraryUntilPass = null; }
    // Home and Browse show the library; other pages read it when opened.
    private void RefreshLibraryPage() { if (IsHome || (IsBrowser && !Browser.IsLoading && !Browser.IsSources && !Browser.IsSourceRoot)) _ = RefreshAsync(); }
    private IDisposable? _hideError;
    partial void OnErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasError));
        _hideError?.Dispose(); _hideError = null;
        ShowError = value.Length != 0;
        if (ShowError) _hideError = DispatcherTimer.RunOnce(() => ShowError = false, ErrorShown);
    }
    // The busy dot shows once a request takes a moment, so quick ones never flash it.
    public TimeSpan BusyDelay { get; set; } = TimeSpan.FromMilliseconds(300);
    private bool _busyShown;
    private IDisposable? _showBusy;
    partial void OnIsBusyChanged(bool value)
    {
        _showBusy?.Dispose(); _showBusy = null;
        void Show(bool shown) { _busyShown = shown; OnPropertyChanged(nameof(ShowTopProgress)); }
        if (value && BusyDelay > TimeSpan.Zero) _showBusy = DispatcherTimer.RunOnce(() => Show(true), BusyDelay);
        else Show(value);
    }
    partial void OnProvidersChanged(IReadOnlyList<ProviderView> value)
    {
        Browser.Sources = BrowseSource.Of(value);
        Search.Scopes = [SearchViewModel.AllSources, .. value.Where(p => p.Capabilities?.Contains("search") == true)
            .Select(p => new SearchScope(p.Id, Search.SourceName(p.Id)))];
    }
    partial void OnIsWideChanged(bool value) => OnPropertyChanged(nameof(ShowSideQueue));
    partial void OnSelectedPageChanging(string? oldValue, string newValue) { if (oldValue == "Home") _homeShelf = Home.OpenShelf; }
    partial void OnSelectedPageChanged(string? oldValue, string newValue)
    {
        var index = _history.LastIndexOf(newValue);
        if (newValue == "Home") _history.Clear();
        else if (index >= 0) _history.RemoveRange(index, _history.Count - index);
        else if (oldValue is not null) _history.Add(oldValue);
    }
    partial void OnSelectedPageChanged(string value)
    {
        if (value != "Browse") _beforeBrowse = null;
        if (value != "Server") { _lostFrom = null; _resumeSearch = null; }
        IsMenuExpanded = false; // The rail stays open from page to page; only the names fold away.
        _page.Cancel(); _page.Dispose(); _page = new(); Browser.Cancel(); Search.SetVisible(IsSearch); Clients.SetShown((IsClients || IsClient) && _session is not null); Clients.DetailShown = IsClient; Playback.CancelMarks();
        foreach (var property in new[] { nameof(Heading), nameof(IsHome), nameof(IsSettings), nameof(IsQueue),
            nameof(IsBrowser), nameof(IsSearch), nameof(IsNowPlaying), nameof(ShowSideQueue),
            nameof(IsCollections), nameof(IsPlaylists), nameof(IsStations), nameof(IsTimedPlays), nameof(PlaylistOpen), nameof(ShowBack), nameof(IsClients), nameof(IsClient), nameof(IsProviders), nameof(IsUpdates), nameof(IsAssistant), nameof(IsAppSettings), nameof(IsVolume), nameof(IsZoneSetup), nameof(IsServers),
            nameof(IsChooser), nameof(IsSetup), nameof(ShowZoneBar), nameof(ShowContentHeader), nameof(ShowTopProgress) }) OnPropertyChanged(property);
        if (IsCollections) Collections.Page = value;
        if (IsZoneSetup) Playback.ResetMembership();
        if (IsBrowser && _session is not null) Browser.Resume();
        if (!IsHome) { Home.OpenShelf = null; Home.CloseSheet(); }
        IsDeleteSheetOpen = false;
        if (IsServers && !Servers.IsScanning && Servers.Servers.Count == 0) _ = Servers.ScanAsync();
        if (_session is not null && (IsHome || value is "Playlists" or "Favourites")) _ = RefreshAsync();
        if (_session is not null && IsNowPlaying) _ = RefreshCurrentMarksAsync();
        if (Sectioned is { } page) { page.Section = null; if (_session is not null) _ = page.LoadAsync(); }
        if (IsStations && _session is not null) _ = Stations.LoadAsync();
        if (IsTimedPlays && _session is not null) { TimedPlays.Back(); _ = TimedPlays.LoadAsync(); }
        if (IsAssistant && _session is not null) { Assistant.IsChatOpen = false; _ = Assistant.LoadChatsAsync(); }
        // A client's page shows its updates too (Updates' rows, read when its Updates opens): polled while one updates.
        Updates.SetShown((IsUpdates || IsClient) && _session is not null);
        if (IsUpdates && _session is not null) _ = Updates.LoadAsync();
    }
    // The phone's volume keys while the app shows: the selected zone's volume by VolumeKeyStep, said for a moment.
    // False with no zone to set (the phone then sets its own); 0 only asks.
    public double VolumeKeyStep { get; set; } = 2;
    public bool StepZoneVolume(int direction)
    {
        if (!Playback.HasZone || !Playback.CanSetZoneVolume) return false;
        if (direction == 0) return true;
        var volume = Math.Clamp(Playback.ZoneVolume + direction * VolumeKeyStep, 0, 100);
        Playback.ZoneVolume = volume;
        Notify($"{Playback.ZoneName} · {volume:0}%");
        return true;
    }
    public void SetWidth(double width) { IsWide = width >= 1200; IsCompact = width < 700; }
    [RelayCommand] private void Navigate(string page) { if (Pages.Contains(page)) SelectedPage = page; }
    // Now Playing's cover: the sheet for what plays, without the buttons that would queue it again here.
    [RelayCommand] private void OpenCurrentSheet()
    {
        if (Playback.Current is { } current)
            Home.ShowSheet(HomeItem.Of(current.Item), SheetActions.PlayInRoom | SheetActions.AddToPlaylist);
    }
    [RelayCommand] private void OpenVolume()
    {
        if (!Playback.HasZone) return;
        _beforeVolume = SelectedPage; SelectedPage = "Volume";
    }
    [RelayCommand] private void CloseVolume() => BackTo(_beforeVolume);
    // The system back (Android's, or a right click on the desktop) steps out of what is open, innermost first;
    // false leaves it to the system.
    [RelayCommand] private void Back() => GoBack();
    public bool GoBack()
    {
        // The Manual page opened from the connecting page goes back to it: the search goes on where it stopped.
        if (IsSettings && _resumeSearch is { } resume)
        {
            var page = _lostFrom ?? "Servers";
            SelectedPage = page;
            _ = SearchAsync(resume.ServerId, resume.Startup);
            return true;
        }
        // The rail stays (only the hamburger closes it); its names fold away first.
        if (IsMenuExpanded) { IsMenuExpanded = false; return true; }
        if (IsDeleteSheetOpen) { IsDeleteSheetOpen = false; return true; }
        if (Playback.IsConfirmingClear) { Playback.IsConfirmingClear = false; return true; }
        if (Playback.IsSavingQueue) { Playback.IsSavingQueue = false; return true; }
        if (IsQueue && Playback.IsEditing) { Playback.IsEditing = false; return true; }
        if (IsClient && Clients.Detail.Section is not null) { Clients.Detail.Section = null; return true; }
        if (IsAppSettings && Settings.CloseBackupPage()) return true;
        if (Sectioned is { Section: not null } sectioned) { sectioned.Section = null; return true; }
        if (IsPlaylists && Playlists.Back()) return true;
        if (IsStations && Stations.Back()) return true;
        if (IsTimedPlays && TimedPlays.Back()) return true;
        if (IsAssistant && Assistant.Back()) return true;
        if (Home.IsSheetOpen) { if (Home.IsActionsStep) Home.CloseSheet(); else Home.SheetBackCommand.Execute(null); return true; }
        if (IsVolume) { CloseVolume(); return true; }
        if (IsBrowser && Browser.CanBack) { Browser.BackCommand.Execute(null); return true; }
        if (IsBrowser && _beforeBrowse is { } opener) { BackTo(opener); return true; }
        if (IsBrowser && Browser.Up()) return true;
        if (IsHome && Home.IsShelfOpen) { Home.CloseShelfCommand.Execute(null); return true; }
        if (_history.Count > 0) { BackTo(_history[^1]); return true; }
        return false;
    }
    // A page as it was left: Home's shelf and the section of Settings or Providers open again (the page opens on its overview).
    private void BackTo(string page)
    {
        var shelf = _homeShelf;
        var section = page switch { "Settings" => Settings.Section, "Providers" => ProviderSettings.Section, _ => null };
        SelectedPage = page;
        if (page == "Home") Home.OpenShelf = shelf;
        if (section is not null) Sectioned?.OpenSectionCommand.Execute(section);
    }

    // The Manual page's Connect: the address as typed (a bare host or IP is the server's HTTP address on its usual
    // API port), connected behind the connecting page, which goes once it worked or failed.
    [RelayCommand]
    private async Task ConnectAsync()
    {
        Address = ManualAddress(Address);
        ConnectingText = Loc.T("Shell.ConnectingTo", HostOf(Address)); ShowManual = false; IsConnecting = true;
        try { await ConnectCoreAsync(null); }
        finally { IsConnecting = false; }
    }
    public const int DefaultPort = 4725;
    public static string ManualAddress(string text)
    {
        var address = text.Trim();
        if (address.Length == 0 || address.Contains("://", StringComparison.Ordinal)
            || !Uri.TryCreate("http://" + address, UriKind.Absolute, out var uri)) return address;
        var builder = new UriBuilder(uri);
        if (!System.Text.RegularExpressions.Regex.IsMatch(address, @"^(\[[^\]]*\]|[^/:]+):\d+")) builder.Port = DefaultPort;
        return builder.Uri.AbsoluteUri;
    }
    private static string HostOf(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : address;

    // A picked server is connected by its announced address and remembered by
    // its instance id; a manual address connects the way the Server page
    // always did, without an id to reconnect to.
    private Task ConnectDiscoveredAsync(DiscoveredServer server) => ConnectDiscoveredAsync(server, resume: false);
    private async Task ConnectDiscoveredAsync(DiscoveredServer server, bool resume)
    {
        Address = server.BaseUri.AbsoluteUri;
        await ConnectCoreAsync(server.Instance, resume);
    }

    // A start, a server picked or a manual address opens Home on what that server has. resume: the same server
    // found again after the connection dropped (the phone slept): what each page holds stays, the page shown with it,
    // and it is read again.
    private async Task ConnectCoreAsync(string? serverId, bool resume = false, bool demo = false)
    {
        var (text, online, replaced) = (Connection, Connected, false);
        await RunAsync(async ct =>
        {
            // The server connected now is given up only once the new one has answered: a wrong address or a server that
            // is off left the app with none.
            var client = demo ? new MultiroomClient(DemoServer.Address, handler: new DemoServer()) : _newClient(Address, Token);
            Connection = Loc.T("Shell.Connecting");
            ServerStatus status; IReadOnlyList<ProviderView> providers;
            try
            {
                // A server that does not answer fails after ConnectTimeout, reported as too slow (RunAsync).
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(ConnectTimeout);
                status = await client.StatusAsync(timeout.Token);
                providers = await client.ProvidersAsync(timeout.Token);
                ct.ThrowIfCancellationRequested();
            }
            catch { client.Dispose(); throw; }
            replaced = true;
            var again = resume && serverId is not null && serverId == _connectedServerId && _session is not null;
            _connectedServerId = serverId;
            _connectedAddress = null;
            EndLife();
            var previous = _session; _session = null; HasSession = false;
            if (previous is not null) await previous.DisposeAsync();
            ForgetLibraryProgress();
            if (IsDemo && !demo) EndDemo();
            IsDemo = demo;
            Browser.Artwork?.Dispose();
            if (!again) { Browser.Reset(); Search.Reset(); Playback.Apply(new([], [])); Collections.Reset(); Playlists.Reset(); Stations.Reset(); Clients.Reset(); Home.Reset(); }
            var session = new ControllerSession(client); _session = session; HasSession = true;
            // Each server keeps its pictures in its own folder beside the preferences; ids are unique per server only.
            var artworkFolder = Path.Combine(Path.GetDirectoryName(_preferencesPath)!, "Artwork", Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(serverId ?? client.BaseUri.Authority)))[..16]);
            Browser.Artwork = new ArtworkCache(client, demo ? null : artworkFolder); Playback.Artwork = Search.Artwork = Clients.Artwork = Browser.Artwork;
            Providers = providers;
            Connection = Loc.T(status.Core.Connected ? "Shell.Connected" : "Shell.CoreOffline"); Connected = true;
            _connectedAddress = demo ? null : client.BaseUri.AbsoluteUri;
            ShowConnectedServer();
            session.ConnectionChanged += online => Dispatch(session, () =>
            {
                // The stream reports every failed retry; the search starts once, when the connection goes. The session
                // keeps reconnecting meanwhile; the search finds the server again if it comes back at another address.
                var lost = !online && Connected;
                Connected = online; Connection = Loc.T(online ? "Shell.Connected" : "Shell.Reconnecting");
                if (lost)
                {
                    _lostTimer?.Dispose();
                    _lostTimer = DispatcherTimer.RunOnce(() =>
                    {
                        _lostTimer = null;
                        if (_session == session && !Connected) _ = SearchAsync(_connectedServerId, startup: false);
                    }, LostGrace);
                }
                else if (online)
                {
                    _lostTimer?.Dispose(); _lostTimer = null;
                    StopSearch();
                    if (_lostFrom is { } page) { _lostFrom = null; SelectedPage = page; }
                }
            });
            session.RefreshFailed += message => Dispatch(session, () => Error = message);
            session.PlaybackChanged += state => Dispatch(session, () => { Playback.Apply(state); Clients.Apply(state); Updates.ApplyRooms(state.Rooms); });
            session.ProvidersChanged += providers => Dispatch(session, () => Providers = providers);
            var artwork = Browser.Artwork;
            session.ArtworkFound += id => _ = artwork.AnnounceAsync(id);
            session.IndexerChanged += status => Dispatch(session, () => LibraryProgress(status));
            // Only while a client's page shows: once a second otherwise for nothing.
            session.RoomsSync += data => { if (SelectedPage == "Client") Dispatch(session, () => { if (IsClient) Clients.Detail.ApplySync(data); }); };
            session.SystemMetrics += data => { if (SelectedPage == "Client") Dispatch(session, () => { if (IsClient) Clients.Detail.ApplySystem(data); }); };
            session.AiCommand += (type, data) => Dispatch(session, () => Assistant.OnCommandEvent(type, data));
            session.ContentInvalidated += type =>
            {
                if (type is "resync" or "events.lost" or "core.eventsLost" or "core.synchronised")
                    Dispatch(session, () =>
                    {
                        if (IsBrowser && !Browser.IsLoading) _ = Browser.RefreshAsync();
                        if (IsSearch && !Search.IsSearching) _ = Search.RefreshAsync();
                        if (IsNowPlaying) _ = RefreshCurrentMarksAsync();
                    });
                else if (type is "like.changed" or "favorite.changed" or "proposals.changed" or "proposals.running")
                    Dispatch(session, () =>
                    {
                        if (IsNowPlaying && type is "like.changed" or "favorite.changed") _ = RefreshCurrentMarksAsync();
                        if (IsHome) _ = Home.RefreshAsync();
                        if (IsAppSettings && Settings.Section == SettingsViewModel.Proposals && type.StartsWith("proposals.", StringComparison.Ordinal))
                            _ = ProviderSettings.CheckProposalsAsync();
                    });
                else if (type == "timedPlay.changed")
                    Dispatch(session, () => { if (IsTimedPlays) TimedPlays.OnChanged(); });
                else if (type == "provider.activationChanged")
                    Dispatch(session, () => { if (IsProviders) _ = ProviderSettings.LoadAsync(); });
                else if (type == "library.folderChanged")
                    Dispatch(session, RefreshLibraryPage);
            };
            session.Start();
            _ = AnnounceUpdatesAsync();
            Clients.SetShown(IsClients || IsClient);
            await SavePreferencesAsync();
            // Already on Home: no page change reads it, and Reset above emptied it.
            if (again) { if (!IsChooser) RefreshShownPage(); }
            else if (IsHome) _ = RefreshAsync();
            else SelectedPage = "Home";
            StopSearch();
        }, _page.Token);
        // Not reached: the server connected before still is, and the header says so.
        if (!replaced && _session is not null)
            Connection = Connected == online ? text : Loc.T(Connected ? "Shell.Connected" : "Shell.Reconnecting");
        else if (!replaced && Connection == Loc.T("Shell.Connecting")) Connection = Loc.T("Shell.NotConnected");
    }
    // Read on connect for the menu's badge; the first time since the app started that any is there, a note says so.
    private bool _updatesAnnounced;
    private async Task AnnounceUpdatesAsync()
    {
        await Updates.RefreshCountAsync(force: true);
        if (_updatesAnnounced || Updates.Available == 0) return;
        _updatesAnnounced = true;
        Notify(Loc.T("Shell.UpdatesAvailable"));
    }
    private void RefreshShownPage()
    {
        if (Sectioned is { } page) _ = page.LoadAsync();
        else if (IsUpdates) { Updates.SetShown(true); _ = Updates.LoadAsync(); }
        else _ = RefreshAsync();
    }
    private void Dispatch(ControllerSession session, Action action) => Dispatcher.UIThread.Post(() => { if (_session == session) action(); });

    [RelayCommand] private Task RefreshAsync()
    {
        if (IsHome) return Home.RefreshAsync();
        if (IsBrowser && !Browser.IsSources && !Browser.IsSourceRoot) return Browser.RefreshAsync();
        if (IsSearch) return Search.RefreshAsync();
        if (IsCollections) return Collections.RefreshAsync();
        if (IsPlaylists) return Playlists.LoadAsync();
        if (IsStations) return Stations.LoadAsync();
        if (IsTimedPlays) return TimedPlays.LoadAsync();
        if (IsAssistant) return Assistant.LoadChatsAsync();
        if (IsClients) return Clients.ReadDiscoveredAsync();
        return ReadAsync(async (api, ct) => { Providers = await api.ProvidersAsync(ct); _session?.Refresh(); });
    }

    private async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken ct)
    {
        _pending++; IsBusy = true; Error = "";
        try { await action(ct); }
        catch (OperationCanceledException) { if (!ct.IsCancellationRequested) Error = Loc.T("Shell.TooSlow"); }
        catch (ApiException e) { if (!ct.IsCancellationRequested) { Error = e.Message; if (e.Status == System.Net.HttpStatusCode.Unauthorized) Connection = Loc.T("Shell.AuthorizationRequired"); } }
        catch (ArgumentException e) { if (!ct.IsCancellationRequested) Error = e.Message; }
        catch (HttpRequestException e)
        {
            // The cause, for the device log (adb logcat): the note says only that the server was not reached.
            Console.Error.WriteLine($"galdrun: request failed: {e}");
            if (!ct.IsCancellationRequested) { Error = Loc.T("Shell.CannotReach"); Connection = Loc.T("Shell.Unavailable"); }
        }
        finally { IsBusy = --_pending != 0; }
    }

    private Task OnSessionAsync(Func<MultiroomClient, CancellationToken, Task> action, CancellationToken ct) => RunAsync(async ct =>
    {
        var session = _session;
        if (session is null) { SelectedPage = "Servers"; return; }
        await action(session.Client, ct);
    }, ct);
    // A read, ended when its page is left.
    private Task ReadAsync(Func<MultiroomClient, CancellationToken, Task> action) => OnSessionAsync(action, _page.Token);
    // A change, which another page opened does not cut off: "Play now" replaced the queue and then never played.
    private Task KeepAsync(Func<MultiroomClient, CancellationToken, Task> action) => OnSessionAsync(action, _life.Token);
    private Task RefreshCurrentMarksAsync() => ReadAsync(Playback.RefreshMarksAsync);
    // Changes one after the other, in the order they were made. Every control waits for the one running, so nothing that
    // only waits (a scan, a sign-in) belongs in one: that is a ReadAsync.
    private Task WriteAsync(Func<MultiroomClient, CancellationToken, Task> action) => KeepAsync(InTurn(action));
    // A page's list, read in turn with its changes, so that it does not show what was there before them.
    private Task ReadInTurnAsync(Func<MultiroomClient, CancellationToken, Task> action) => ReadAsync(InTurn(action));
    private Func<MultiroomClient, CancellationToken, Task> InTurn(Func<MultiroomClient, CancellationToken, Task> action) => async (api, ct) =>
    {
        await _writes.WaitAsync(ct);
        try { await action(api, ct); }
        finally { _writes.Release(); _session?.Refresh(); }
    };
    private void EndLife() { _life.Cancel(); _life.Dispose(); _life = new(); }
    public async Task DisconnectAsync()
    {
        _connectedAddress = null;
        Servers.Cancel(); Clients.SetShown(false);
        Playback.CancelMarks();
        _page.Cancel(); _page.Dispose(); _page = new(); EndLife(); Browser.Cancel(); Search.Cancel(); Browser.Artwork?.Dispose();
        var previous = _session; _session = null; HasSession = false;
        if (previous is not null) await previous.DisposeAsync();
        StopSearch(); _lostFrom = null; _lostTimer?.Dispose(); _lostTimer = null;
        Connection = Loc.T("Shell.NotConnected"); Connected = false; ForgetLibraryProgress();
    }
    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;
        Preferences? preferences = null;
        try
        {
            preferences = await Preferences.LoadAsync(_preferencesPath, CancellationToken.None);
            if (preferences is not null)
            {
                _stored = preferences;
                Address = MultiroomClient.NormalizeAddress(preferences.Address).AbsoluteUri;
                ApplyPreferences(preferences);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        { Error = Loc.T("Shell.PreferencesUnreadable"); }
        // A remembered server is found again by its id; a first start connects the one server found, or opens the
        // picker for several. The search runs on by itself, behind the connecting page.
        _ = SearchAsync(preferences?.ServerId, startup: true);
    }
    private void ApplyPreferences(Preferences preferences)
    {
        Playback.PreferredZone = preferences.ActiveZone;
        ShowPerformance = preferences.ShowPerformance;
        PlayNowKeepsQueue = preferences.PlayNowKeepsQueue;
        ClearStopsPlaying = preferences.ClearStopsPlaying;
        ShowAssistant = preferences.ShowAssistant;
        ShowCommandSteps = preferences.ShowCommandSteps;
        CloseMenuOnPick = preferences.CloseMenuOnPick;
        OfflineRooms = preferences.OfflineRooms;
        Search.Recent = preferences.RecentSearches ?? new Dictionary<string, IReadOnlyList<string>>();
    }
    // None saved yet stays absent from the file.
    private IReadOnlyDictionary<string, IReadOnlyList<string>>? RecentSearches => Search.Recent.Count == 0 ? null : Search.Recent;
    private async Task SavePreferencesAsync()
    {
        if (IsDemo) return;
        // Not connected, a setting changes alone: the server remembered stays.
        var settings = _connectedAddress is { } address
            ? new Preferences(address, Playback.SelectedZone ?? Playback.PreferredZone, _connectedServerId, ShowPerformance, PlayNowKeepsQueue, RecentSearches, ShowAssistant, ShowCommandSteps, CloseMenuOnPick, ClearStopsPlaying, _chosenLanguage, OfflineRooms)
            : (_stored ?? new Preferences(Address)) with { ShowPerformance = ShowPerformance, PlayNowKeepsQueue = PlayNowKeepsQueue, RecentSearches = RecentSearches,
                ShowAssistant = ShowAssistant, ShowCommandSteps = ShowCommandSteps, CloseMenuOnPick = CloseMenuOnPick, ClearStopsPlaying = ClearStopsPlaying,
                Language = _chosenLanguage, OfflineRooms = OfflineRooms };
        await _settings.WaitAsync();
        try { await settings.SaveAsync(_preferencesPath, CancellationToken.None); _stored = settings; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Error = Loc.T(_connectedAddress is null ? "Shell.SettingsNotSaved" : "Shell.ServerPreferencesNotSaved"); }
        finally { _settings.Release(); }
    }
}
