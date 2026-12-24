using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// One timed play in the list: its name, what and where it plays, its week at a glance, whether it runs now; the
// switch makes it active or inactive on its own.
public sealed partial class TimedPlayRow(TimedPlay play, string summary, string week, IReadOnlyList<DayMark> days, Action<TimedPlayRow, bool> switched) : ObservableObject
{
    public TimedPlay Play { get; } = play;
    public long Id => Play.Id;
    public string Name => Play.Definition.Name;
    public string Summary { get; } = summary;
    public string Week { get; } = week;
    public IReadOnlyList<DayMark> Days { get; } = days;
    public bool Running => Play.Run is not null;
    [ObservableProperty] private bool _enabled = play.Definition.Enabled;
    partial void OnEnabledChanged(bool value) => switched(this, value);
}
// A day's letter in a row's week strip, lit when it has a block.
public sealed record DayMark(string Letter, bool On);

// A room a timed play may play in, ticked when it does.
public sealed partial class TimedRoom(string client, string name, bool on, Action changed) : ObservableObject
{
    public string Client { get; } = client;
    public string Name { get; } = name;
    [ObservableProperty] private bool _isOn = on;
    partial void OnIsOnChanged(bool value) => changed();
}

// A block on a day's row: tapped, it opens below the week for its settings.
public sealed partial class TimedBlock(TimedPlayBlock block) : ObservableObject
{
    public TimedPlayBlock Block { get; set; } = block;
    public string Text => $"{TimedPlaysViewModel.Clock(Block.Start)}–{TimedPlaysViewModel.Clock(Block.End)}";
    public bool Off => !Block.Enabled;
    public void Changed() { OnPropertyChanged(nameof(Text)); OnPropertyChanged(nameof(Off)); }
}

// A day of the open timed play's week: its blocks and a + for another.
public sealed class TimedDay(DayOfWeek day, string name) : ObservableObject
{
    public DayOfWeek Day { get; } = day;
    public string Name { get; } = name;
    public ObservableCollection<TimedBlock> Blocks { get; } = [];
}

// Timed plays (menu page), as the server GUI's: the list, and one opened as a page of its own (back closes it) with
// its rooms, playlist, volume and modes and its week of blocks. Every change saves the whole timed play a moment
// after the last one (PUT); the server's timedPlay.changed reads the list again while nothing waits to go.
public sealed partial class TimedPlaysViewModel : SectionedViewModel
{
    public const int Midnight = 24 * 60;
    private static readonly DayOfWeek[] Week = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];
    private readonly Func<IReadOnlyList<RoomView>> _rooms;
    public override string Title => Loc.T("Page.Timed plays");

    public TimedPlaysViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Func<IReadOnlyList<RoomView>> rooms,
        Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null) : base(execute, read)
    {
        _rooms = rooms;
        FadeIn = new(Loc.T("TimedPlays.FadeIn"), 0, 120, 1, "s", _ => Save());
        FadeOut = new(Loc.T("TimedPlays.FadeOut"), 0, 120, 1, "s", _ => Save());
        Volume = new(Loc.T("TimedPlays.ZoneVolume"), 0, 100, 1, "%", _ => Save(), Loc.T("TimedPlays.ZoneVolumeHint"));
        BlockVolume = new(Loc.T("TimedPlays.Volume"), 0, 100, 1, "%");
        foreach (var day in Week) Days.Add(new TimedDay(day, Loc.Culture.DateTimeFormat.GetDayName(day)));
    }

    // Day names in English, as the rest of the app (not the phone's language).
    public static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";
    private static string Short(DayOfWeek day) => Loc.Culture.DateTimeFormat.GetAbbreviatedDayName(day);

    // --- The list -----------------------------------------------------------------------------------------------
    public ObservableCollection<TimedPlayRow> Rows { get; } = [];
    [ObservableProperty] private bool _isEmpty;
    private IReadOnlyList<Playlist> _playlists = [];
    protected override Task ReadAsync() => Query(ReadAllAsync);
    private async Task ReadAllAsync(MultiroomClient api, CancellationToken ct)
    {
        var plays = await api.TimedPlaysAsync(ct);
        _playlists = await api.PlaylistsAsync(ct);
        Rows.Clear();
        foreach (var play in plays) Rows.Add(RowOf(play));
        IsEmpty = Rows.Count == 0;
        if (Open is { } open && Rows.FirstOrDefault(r => r.Id == open.Id) is { } now) Show(now.Play);
        else if (Open is not null) Open = null;
    }
    // A change from the server (or another controller): read again, unless an edit here still waits to go.
    public void OnChanged() { if (!Pending("save") && !IsLoading && !BlockDialog && !CopyDialog) _ = Query(ReadAllAsync); }

    private TimedPlayRow RowOf(TimedPlay play)
    {
        var d = play.Definition;
        var playlist = _playlists.FirstOrDefault(p => p.Id == d.Playlist)?.Name ?? Loc.T("TimedPlays.NoPlaylist");
        var rooms = d.Rooms?.Count ?? 0;
        var summary = $"{playlist} · {(rooms == 1 ? Loc.T("Common.OneRoom") : Loc.T("Common.Rooms", rooms))}";
        var blocks = d.Blocks ?? [];
        return new TimedPlayRow(play, summary, WeekText(blocks), [.. Week.Select(day => new DayMark(Short(day)[..1], blocks.Any(b => b.Day == day && b.Enabled)))], Switch);
    }
    // The week in words: days with the same times together, runs of days as a range ("Mon–Fri 07:00–08:30").
    private static string WeekText(IReadOnlyList<TimedPlayBlock> blocks)
    {
        if (blocks.Count == 0) return Loc.T("TimedPlays.NoTimesYet");
        var parts = new List<string>();
        foreach (var times in blocks.Where(b => b.Enabled).GroupBy(b => (b.Start, b.End)).OrderBy(g => g.Key.Start))
        {
            var days = Week.Select((day, index) => (day, index)).Where(x => times.Any(b => b.Day == x.day)).Select(x => x.index).ToList();
            var ranges = new List<string>();
            for (var i = 0; i < days.Count;)
            {
                var j = i;
                while (j + 1 < days.Count && days[j + 1] == days[j] + 1) j++;
                ranges.Add(j - i >= 2 ? $"{Short(Week[days[i]])}–{Short(Week[days[j]])}" : string.Join(", ", days[i..(j + 1)].Select(x => Short(Week[x]))));
                i = j + 1;
            }
            parts.Add($"{string.Join(", ", ranges)} {Clock(times.Key.Start)}–{Clock(times.Key.End)}");
        }
        return parts.Count == 0 ? Loc.T("TimedPlays.AllOff") : string.Join(" · ", parts);
    }
    private void Switch(TimedPlayRow row, bool enabled) =>
        _ = Execute(async (api, ct) => Replace(await api.SaveTimedPlayAsync(row.Id, row.Play.Definition with { Enabled = enabled }, ct)));
    private void Replace(TimedPlay saved)
    {
        var at = Rows.ToList().FindIndex(r => r.Id == saved.Id);
        if (at >= 0) Rows[at] = RowOf(saved);
        if (Open?.Id == saved.Id) { Open = saved; Running = saved.Run is not null; }
    }

    [RelayCommand] private Task NewAsync() => Execute(async (api, ct) =>
    {
        var created = await api.AddTimedPlayAsync(new TimedPlayDefinition(Loc.T("TimedPlays.DefaultName")), ct);
        Rows.Add(RowOf(created)); IsEmpty = false;
        Show(created);
    });
    [RelayCommand] private void OpenPlay(TimedPlayRow row) => Show(row.Play);
    // Back closes the time popup, then the open timed play.
    public bool Back()
    {
        if (BlockDialog) { BlockDialog = false; return true; }
        if (CopyDialog) { CopyDialog = false; return true; }
        if (Open is null) return false;
        Open = null; return true;
    }

    // --- One timed play -----------------------------------------------------------------------------------------
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsOpen), nameof(PageHeading))] private TimedPlay? _open;
    public bool IsOpen => Open is not null;
    public string PageHeading => Open is null ? Title : Name.Length > 0 ? Name : Title;
    private bool _loading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageHeading))] private string _name = "";
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private IReadOnlyList<SettingOption> _playlistChoices = [];
    [ObservableProperty] private SettingOption? _selectedPlaylist;
    public ObservableCollection<TimedRoom> Rooms { get; } = [];
    public StepValue Volume { get; }
    [ObservableProperty] private bool _autoFill;
    [ObservableProperty] private bool _shuffle;
    public IReadOnlyList<SettingOption> RepeatChoices { get; } = [new("off", "TimedPlays.RepeatOff"), new("all", "TimedPlays.RepeatAll"), new("one", "TimedPlays.RepeatOne")];
    [ObservableProperty] private SettingOption? _selectedRepeat;
    public StepValue FadeIn { get; }
    public StepValue FadeOut { get; }
    public ObservableCollection<TimedDay> Days { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DeleteLabel))] private bool _confirmDelete;
    public string DeleteLabel => Loc.T(ConfirmDelete ? "TimedPlays.SureDelete" : "TimedPlays.Delete");

    private void Show(TimedPlay play)
    {
        _loading = true;
        var d = play.Definition;
        Name = d.Name; Enabled = d.Enabled; Running = play.Run is not null; ConfirmDelete = false;
        PlaylistChoices = [.. _playlists.Select(p => new SettingOption(p.Id.ToString(CultureInfo.InvariantCulture), p.Name))];
        SelectedPlaylist = PlaylistChoices.FirstOrDefault(p => p.Value == d.Playlist?.ToString(CultureInfo.InvariantCulture));
        Rooms.Clear();
        var rooms = d.Rooms ?? [];
        foreach (var room in _rooms().OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            Rooms.Add(new TimedRoom(room.Client, room.DisplayName, rooms.Contains(room.Client), Save));
        // A room it names that is gone from the house stays, so a save does not drop it.
        foreach (var gone in rooms.Where(c => Rooms.All(r => r.Client != c))) Rooms.Add(new TimedRoom(gone, gone, true, Save));
        Volume.Load(Math.Round(d.Volume * 100));
        AutoFill = d.AutoFill; Shuffle = d.Shuffle;
        SelectedRepeat = RepeatChoices.FirstOrDefault(o => o.Value == d.Repeat.ToString().ToLowerInvariant());
        FadeIn.Load(d.FadeInSeconds); FadeOut.Load(d.FadeOutSeconds);
        foreach (var day in Days)
        {
            day.Blocks.Clear();
            foreach (var block in (d.Blocks ?? []).Where(x => x.Day == day.Day).OrderBy(x => x.Start)) day.Blocks.Add(new TimedBlock(block));
        }
        Open = play;
        BlockDialog = false; CopyDialog = false;
        _loading = false;
    }

    partial void OnNameChanged(string value) { if (value.Trim().Length > 0) Save(); }
    partial void OnEnabledChanged(bool value) => Save();
    partial void OnSelectedPlaylistChanged(SettingOption? value) => Save();
    partial void OnAutoFillChanged(bool value) => Save();
    partial void OnShuffleChanged(bool value) => Save();
    partial void OnSelectedRepeatChanged(SettingOption? value) => Save();

    private TimedPlayDefinition Definition() => new(
        Name.Trim(), Enabled, [.. Rooms.Where(r => r.IsOn).Select(r => r.Client)],
        long.TryParse(SelectedPlaylist?.Value, out var playlist) ? playlist : null,
        Volume.Value / 100, AutoFill, Shuffle,
        Enum.TryParse<RepeatMode>(SelectedRepeat?.Value, ignoreCase: true, out var repeat) ? repeat : RepeatMode.Off,
        (int)FadeIn.Value, (int)FadeOut.Value,
        [.. Days.SelectMany(d => d.Blocks).Select(b => b.Block)]);
    private void Save()
    {
        if (_loading || Open is not { } open || Name.Trim().Length == 0) return;
        var definition = Definition();
        SendSoon("save", () => Execute(async (api, ct) => Replace(await api.SaveTimedPlayAsync(open.Id, definition, ct))));
    }

    [RelayCommand] private Task DeleteAsync()
    {
        if (Open is not { } open) return Task.CompletedTask;
        if (!ConfirmDelete) { ConfirmDelete = true; return Task.CompletedTask; }
        ConfirmDelete = false;
        return DeletePlayAsync(open.Id);
    }
    // A row held on the list: its delete sheet (the shell's), which deletes it at once.
    public Action<string, string, Func<Task>>? AskDelete { get; set; }
    public void HoldRow(TimedPlayRow row) => AskDelete?.Invoke(row.Name, row.Summary, () => DeletePlayAsync(row.Id));
    private Task DeletePlayAsync(long id) => Execute(async (api, ct) =>
    {
        await api.DeleteTimedPlayAsync(id, ct);
        if (Rows.FirstOrDefault(r => r.Id == id) is { } row) Rows.Remove(row);
        IsEmpty = Rows.Count == 0;
        if (Open?.Id == id) Open = null;
    });

    // --- A time of the week, edited in a popup ------------------------------------------------------------------
    // A chip opens its time, a day's + a new one (an hour after the day's last, 07:00 on an empty day). The popup's
    // two tiles pick which of From and To the hour and minute grids set; OK takes it if it ends after it starts (To
    // 00:00 is midnight) and overlaps no other time of its day, Cancel (or a tap beside) leaves it as it was.
    [ObservableProperty] private bool _blockDialog;
    private TimedBlock? _editing;
    private DayOfWeek _editDay;
    [ObservableProperty] private string _blockTitle = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FromText), nameof(BlockValid))] private int _editFrom;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ToText), nameof(BlockValid))] private int _editTo;
    [ObservableProperty] private bool _editingTo;
    public string FromText => Clock(EditFrom);
    public string ToText => Clock(EditTo);
    public bool IsNewBlock => _editing is null;
    public IReadOnlyList<TimeCell> Hours { get; } = [.. Enumerable.Range(0, 24).Select(h => new TimeCell(h, $"{h:00}"))];
    public IReadOnlyList<TimeCell> Minutes { get; } = [.. Enumerable.Range(0, 12).Select(m => new TimeCell(m * 5, $"{m * 5:00}"))];
    [ObservableProperty] private bool _blockEnabled;
    [ObservableProperty] private bool _blockResume;
    [ObservableProperty] private bool _blockOwnVolume;
    public StepValue BlockVolume { get; }
    [ObservableProperty] private string _blockNote = "";
    public bool BlockValid => BlockProblem() is null;

    [RelayCommand] private void PickBlock(TimedBlock block) => OpenBlock(block.Block.Day, block, block.Block);
    [RelayCommand] private void AddBlock(TimedDay day)
    {
        var start = day.Blocks.Count == 0 ? 7 * 60 : day.Blocks.Max(b => b.Block.End);
        if (start >= Midnight) { BlockNote = Loc.T("TimedPlays.DayFull", day.Name); return; }
        OpenBlock(day.Day, null, new TimedPlayBlock(day.Day, start, Math.Min(start + 60, Midnight), Volume: Volume.Value / 100));
    }
    private void OpenBlock(DayOfWeek day, TimedBlock? editing, TimedPlayBlock block)
    {
        _editing = editing; _editDay = day;
        BlockTitle = editing is null ? Loc.T("TimedPlays.NewTimeOn", Loc.Culture.DateTimeFormat.GetDayName(day)) : Loc.Culture.DateTimeFormat.GetDayName(day);
        EditFrom = block.Start; EditTo = block.End; EditingTo = false;
        BlockEnabled = block.Enabled; BlockResume = block.Resume; BlockOwnVolume = block.OverrideVolume;
        BlockVolume.Load(Math.Round(block.Volume * 100));
        BlockNote = "";
        OnPropertyChanged(nameof(IsNewBlock));
        ShowCells();
        BlockDialog = true;
    }
    [RelayCommand] private void EditStart() { EditingTo = false; ShowCells(); }
    [RelayCommand] private void EditEnd() { EditingTo = true; ShowCells(); }
    // A cell sets the hour or minute of the time being edited; To at 00:00 is midnight.
    [RelayCommand] private void PickHour(TimeCell cell) => SetTime(cell.Value * 60 + Current % 60);
    [RelayCommand] private void PickMinute(TimeCell cell) => SetTime(Current % Midnight / 60 * 60 + cell.Value);
    private int Current => EditingTo ? EditTo : EditFrom;
    private void SetTime(int minutes)
    {
        if (EditingTo) EditTo = minutes == 0 ? Midnight : minutes; else EditFrom = minutes;
        BlockNote = BlockProblem() ?? "";
        ShowCells();
    }
    private void ShowCells()
    {
        var time = Current % Midnight;
        foreach (var hour in Hours) hour.Selected = hour.Value == time / 60;
        foreach (var minute in Minutes) minute.Selected = minute.Value == time % 60;
    }
    private string? BlockProblem() =>
        EditTo <= EditFrom ? Loc.T("TimedPlays.EndAfterStart")
        : Days.First(d => d.Day == _editDay).Blocks.Any(b => b != _editing && b.Block.Start < EditTo && EditFrom < b.Block.End)
            ? Loc.T("TimedPlays.Overlaps") : null;

    [RelayCommand] private void CancelBlock() => BlockDialog = false;
    [RelayCommand] private void SaveBlock()
    {
        if (BlockProblem() is { } problem) { BlockNote = problem; return; }
        var day = Days.First(d => d.Day == _editDay);
        var block = new TimedPlayBlock(_editDay, EditFrom, EditTo, BlockEnabled, BlockResume, BlockOwnVolume, BlockVolume.Value / 100);
        if (_editing is { } editing) { editing.Block = block; editing.Changed(); }
        else day.Blocks.Add(_editing = new TimedBlock(block));
        // Kept in time order on its day.
        var at = day.Blocks.IndexOf(_editing);
        var order = day.Blocks.OrderBy(b => b.Block.Start).ToList().IndexOf(_editing);
        if (at != order) day.Blocks.Move(at, order);
        BlockDialog = false;
        Save();
    }
    // --- A time copied to other days (a long press on its chip) ---------------------------------------------------
    // The days picked get the same time and settings; a day where it would overlap another time is left out, and the
    // week's note names it.
    [ObservableProperty] private bool _copyDialog;
    [ObservableProperty] private string _copyTitle = "";
    private TimedBlock? _copySource;
    [ObservableProperty] private IReadOnlyList<CopyDay> _copyDays = [];
    [RelayCommand] private void AskCopy(TimedBlock block)
    {
        _copySource = block;
        CopyTitle = Loc.T("TimedPlays.CopyTo", block.Text, Loc.Culture.DateTimeFormat.GetDayName(block.Block.Day));
        CopyDays = [.. Week.Where(d => d != block.Block.Day).Select(d => new CopyDay(d, Loc.Culture.DateTimeFormat.GetDayName(d)))];
        CopyDialog = true;
    }
    [RelayCommand] private void CopyPick(string which)
    {
        foreach (var day in CopyDays)
            day.IsOn = which switch
            {
                "weekdays" => day.Day is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
                "weekend" => day.Day is DayOfWeek.Saturday or DayOfWeek.Sunday,
                "all" => true,
                _ => false,
            };
    }
    [RelayCommand] private void CancelCopy() => CopyDialog = false;
    [RelayCommand] private void Copy()
    {
        CopyDialog = false;
        if (_copySource is not { Block: var source }) return;
        var skipped = new List<string>();
        foreach (var target in CopyDays.Where(d => d.IsOn))
        {
            var day = Days.First(d => d.Day == target.Day);
            if (day.Blocks.Any(b => b.Block.Start < source.End && source.Start < b.Block.End)) { skipped.Add(target.Name); continue; }
            var copy = new TimedBlock(source with { Day = target.Day });
            day.Blocks.Insert(day.Blocks.Count(b => b.Block.Start < source.Start), copy);
        }
        BlockNote = skipped.Count == 0 ? "" : Loc.T("TimedPlays.NotCopied", string.Join(", ", skipped));
        Save();
    }

    [RelayCommand] private void RemoveBlock()
    {
        if (_editing is { } block) foreach (var day in Days) day.Blocks.Remove(block);
        BlockDialog = false;
        Save();
    }
}

// A day the copy popup may copy a time to.
public sealed partial class CopyDay(DayOfWeek day, string name) : ObservableObject
{
    public DayOfWeek Day { get; } = day;
    public string Name { get; } = name;
    [ObservableProperty] private bool _isOn;
}

// An hour or a minute in the time popup's grids, lit when it is the time's.
public sealed partial class TimeCell(int value, string label) : ObservableObject
{
    public int Value { get; } = value;
    public string Label { get; } = label;
    [ObservableProperty] private bool _selected;
}
