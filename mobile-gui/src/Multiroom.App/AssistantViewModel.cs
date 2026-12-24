using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A line of the talk: what was said (FromUser) or Galdrun's answer; Failed where the server refused.
public sealed record AssistantLine(string Text, bool FromUser, bool Failed = false);
// A step of a header command, as it runs: what was said, each tool the AI called (Ok or not, with its arguments),
// and the answer.
public sealed record AssistantStep(string Title, string Detail, string Kind)
{
    public bool Said => Kind == "said";
    public bool Ok => Kind == "ok";
    public bool Failed => Kind == "failed";
    public bool Answer => Kind == "answer";
}
// A chat the server keeps (GET ai/chats): its id, title and when it was last used.
public sealed record AssistantChat(string Id, string Title, string When);

// The Assistant page, as the web interface's: talking to Galdrun's AI. What is said or typed goes to the server's
// agent (POST ai/commands) with the selected zone and the chat's id, so the server keeps it as a chat (ai/chats) and the
// agent remembers it; the answer is shown and, after something spoken, read aloud. The page lists its chats (a tap
// opens one, a long press offers its delete); the header's + starts a new one, Back returns to the list. Speech is the phone's own (App.Listen, App.Speak); without it, typing only. The header's microphone
// (Settings → App) only takes a command (CommandAsync): no chat, no page; its answer is a note over the page.
public sealed partial class AssistantViewModel(Func<MultiroomClient?> client, Func<string?> zone) : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    public ObservableCollection<AssistantLine> Lines { get; } = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendCommand))] private string _input = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _title = Loc.T("Assistant.NewChat");
    [ObservableProperty] private bool _isSaved;
    [ObservableProperty] private bool _isChatOpen;
    [ObservableProperty] private IReadOnlyList<AssistantChat> _chats = [];
    public bool CanListen => App.Listen is not null;
    private string _conversation = Guid.NewGuid().ToString("N");
    // Raised when a line was added (the view shows the newest).
    public event Action? Added;
    // A short note over the page (the shell's).
    public Action<string>? Notify { get; set; }
    [ObservableProperty] private bool _commandRunning;
    // What the header's command does, step by step, in a panel over the page (Settings → App: ShowSteps): its last
    // MaxSteps steps in view; it goes away by itself StepsShown after the answer, or by its X.
    public const int MaxSteps = 3;
    public static TimeSpan StepsShown { get; set; } = TimeSpan.FromSeconds(6);
    public ObservableCollection<AssistantStep> Steps { get; } = [];
    public ObservableCollection<AssistantStep> RecentSteps { get; } = [];
    private void AddStep(AssistantStep step)
    {
        Steps.Add(step);
        RecentSteps.Add(step);
        while (RecentSteps.Count > MaxSteps) RecentSteps.RemoveAt(0);
    }
    [ObservableProperty] private bool _stepsOpen;
    public bool ShowSteps { get; set; } = true;
    private string? _commandId;
    [RelayCommand] private void CloseSteps() => StepsOpen = false;

    // The header's microphone: what is said goes once to the agent, kept in no chat; what it does shows in the steps
    // panel (or, without it, what was said and the answer as notes over the page), the answer read aloud.
    // Tapped while one runs, that one is stopped (here and on the server) and it listens anew.
    private CancellationTokenSource? _stop;
    public async Task CommandAsync()
    {
        if (App.Listen is not { } listen || client() is not { } api) return;
        if (CommandRunning) await StopCommandAsync(api);
        if (await listen() is not { Length: > 0 } text) return;
        CommandRunning = true;
        var id = _commandId = Guid.NewGuid().ToString("N");
        using var stop = _stop = new CancellationTokenSource();
        Steps.Clear(); RecentSteps.Clear();
        AddStep(new($"“{text}”", "", "said"));
        StepsOpen = ShowSteps;
        if (!ShowSteps) Notify?.Invoke($"“{text}”");
        string reply;
        try
        {
            var answer = await api.CommandAsync(new { text, zone = zone(), commandId = id }, stop.Token);
            reply = ClientRow.Text(answer, "reply") is { Length: > 0 } r ? r : ClientRow.Text(answer, "detail") ?? Loc.T("Assistant.Done");
            App.Speak?.Invoke(reply);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; } // Replaced by a new one.
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException)
        {
            reply = e is ApiException { Code: "notConfigured" }
                ? Loc.T("Assistant.NoAiReady") : e.Message;
        }
        finally { if (_commandId == id) { CommandRunning = false; _stop = null; } }
        if (_commandId == id) AddStep(new(reply, "", "answer"));
        if (!ShowSteps) Notify?.Invoke(reply);
        else if (StepsOpen)
        {
            await Task.Delay(StepsShown);
            if (_commandId == id && !CommandRunning) StepsOpen = false;
        }
    }
    private async Task StopCommandAsync(MultiroomClient api)
    {
        var id = _commandId;
        _stop?.Cancel();
        _commandId = null; CommandRunning = false;
        App.Speak?.Invoke("");
        if (id is null) return;
        try { await api.SendJsonAsync(HttpMethod.Post, $"ai/commands/{id}/cancel", null, CancellationToken.None); }
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException) { } // Ended meanwhile.
    }
    // A tool the running command called (the server's ai.commandAction), shown as it comes.
    public void OnCommandEvent(string type, string data)
    {
        if (type != "ai.commandAction" || _commandId is null) return;
        try
        {
            using var json = JsonDocument.Parse(data);
            var root = json.RootElement;
            if (ClientRow.Text(root, "commandId") != _commandId) return;
            AddStep(new(ClientRow.Text(root, "tool") ?? "", ClientRow.Text(root, "summary") ?? "", ClientRow.Flag(root, "ok") == false ? "failed" : "ok"));
        }
        catch (JsonException) { }
    }

    [RelayCommand] private void NewChat() { Reset(); IsChatOpen = true; }
    private void Reset()
    {
        Lines.Clear(); _conversation = Guid.NewGuid().ToString("N");
        Title = Loc.T("Assistant.NewChat"); IsSaved = false; App.Speak?.Invoke("");
    }
    // Back from a chat to the list (read again: a new chat may be on it now).
    public bool Back()
    {
        if (!IsChatOpen) return false;
        IsChatOpen = false; App.Speak?.Invoke("");
        _ = LoadChatsAsync();
        return true;
    }
    // The chats the server keeps, newest first.
    public Task LoadChatsAsync() => Read(async (api, ct) =>
    {
        var list = await api.JsonAsync("ai/chats", ct);
        Chats = list.ValueKind != JsonValueKind.Array ? [] : [.. list.EnumerateArray()
            .Select(c => (Id: ClientRow.Text(c, "id") ?? "", Title: ClientRow.Text(c, "title") ?? "", Updated: DateTimeOffset.TryParse(ClientRow.Text(c, "updated"), out var u) ? u : (DateTimeOffset?)null))
            .Where(c => c.Id.Length > 0).OrderByDescending(c => c.Updated)
            .Select(c => new AssistantChat(c.Id, c.Title.Length > 0 ? c.Title : Loc.T("Assistant.Chat"), c.Updated?.ToLocalTime().ToString("g") ?? ""))];
    });
    // A chat held on the list: its delete sheet (the shell's), which deletes it at once.
    public Action<string, string, Func<Task>>? AskDelete { get; set; }
    public void HoldChat(AssistantChat chat) => AskDelete?.Invoke(chat.Title, chat.When, () => DeleteChatAsync(chat.Id));
    // The open chat's delete (the header's trash): a first tap asks ("Sure?"), a second deletes it and returns to the list.
    [ObservableProperty] private bool _confirmDelete;
    partial void OnIsChatOpenChanged(bool value) => ConfirmDelete = false;
    [RelayCommand] private async Task DeleteChat()
    {
        if (!IsSaved) return;
        if (!ConfirmDelete) { ConfirmDelete = true; return; }
        ConfirmDelete = false;
        await DeleteChatAsync(_conversation);
        if (!IsSaved) Back();
    }
    [RelayCommand] private Task OpenChat(AssistantChat chat) => Read(async (api, ct) =>
    {
        var read = await api.JsonAsync($"ai/chats/{Uri.EscapeDataString(chat.Id)}", ct);
        Lines.Clear();
        if (ClientRow.Property(read, "turns") is { ValueKind: JsonValueKind.Array } turns)
            foreach (var turn in turns.EnumerateArray())
            {
                Lines.Add(new(ClientRow.Text(turn, "text") ?? "", true));
                if (ClientRow.Text(turn, "reply") is { Length: > 0 } reply) Lines.Add(new(reply, false));
                else if (ClientRow.Text(turn, "error") is { Length: > 0 } error) Lines.Add(new(error, false, Failed: true));
            }
        _conversation = chat.Id; Title = chat.Title; IsSaved = true; IsChatOpen = true;
        Added?.Invoke();
    });
    private Task DeleteChatAsync(string id) => Read(async (api, ct) =>
    {
        await api.SendJsonAsync(HttpMethod.Delete, $"ai/chats/{Uri.EscapeDataString(id)}", null, ct);
        Chats = [.. Chats.Where(c => c.Id != id)];
        if (id == _conversation) Reset();
    });

    private bool CanSend() => Input.Trim().Length > 0 && !Busy;
    [RelayCommand(CanExecute = nameof(CanSend))] private Task Send()
    {
        var text = Input.Trim();
        Input = "";
        return AskAsync(text, spoken: false);
    }
    [RelayCommand] public async Task ListenAsync()
    {
        if (App.Listen is not { } listen || Busy) return;
        if (await listen() is { Length: > 0 } text) await AskAsync(text, spoken: true);
    }
    private async Task AskAsync(string text, bool spoken)
    {
        if (client() is not { } api) return;
        // The chat asked in: another may be open once the answer comes, which the server keeps with its own chat.
        var asked = _conversation;
        Add(new(text, true));
        Busy = true; SendCommand.NotifyCanExecuteChanged();
        try
        {
            var answer = await api.CommandAsync(new { text, zone = zone(), conversationId = asked }, CancellationToken.None);
            if (asked != _conversation) return;
            var reply = ClientRow.Text(answer, "reply") is { Length: > 0 } r ? r : ClientRow.Text(answer, "detail") ?? Loc.T("Assistant.NoAnswer");
            Add(new(reply, false));
            if (!IsSaved) { IsSaved = true; Title = text.Length > 40 ? text[..40] + "…" : text; }
            if (spoken) App.Speak?.Invoke(reply);
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException)
        {
            if (asked != _conversation) return;
            // What the server's refusal means here (its own text is not shown: it may echo input).
            Add(new(e is ApiException { Code: "notConfigured" }
                ? Loc.T("Assistant.NoAiReady")
                : e.Message, false, Failed: true));
        }
        finally { Busy = false; SendCommand.NotifyCanExecuteChanged(); }
    }
    private void Add(AssistantLine line) { Lines.Add(line); Added?.Invoke(); }
    private async Task Read(Func<MultiroomClient, CancellationToken, Task> read)
    {
        if (client() is not { } api) return;
        try { await read(api, CancellationToken.None); }
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException or JsonException)
        {
            if (IsChatOpen) Add(new(e.Message, false, Failed: true)); else Notify?.Invoke(e.Message);
        }
    }
}

// What was said in the steps panel is in the accent's green; the rest plain.
public sealed class AssistantStepBrush : Avalonia.Data.Converters.IValueConverter
{
    public static AssistantStepBrush Instance { get; } = new();
    private static readonly Avalonia.Media.IBrush Said = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#CBEC97"));
    private static readonly Avalonia.Media.IBrush Plain = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#EEF1ED"));
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value is true ? Said : Plain;
    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
