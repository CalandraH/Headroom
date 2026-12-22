using System.Diagnostics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Config;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Headroom.Core;
using Lumina.Excel;
using CsFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace Headroom.Game;

/// <summary>
/// Ties it together on the framework thread: once a second it samples the frame rate and graphics memory, looks at
/// the players around you, asks the <see cref="Governor"/> what to do and does it. Every frame it keeps hidden
/// players hidden and lets the <see cref="ModWeigher"/> ask Penumbra about the next player.
/// </summary>
internal sealed unsafe class HeadroomService : IDisposable
{
    public static readonly TimeSpan TickGap = TimeSpan.FromSeconds(1);

    /// <summary>After arriving somewhere, wait this long: everyone is still loading in.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan ShowAllFor = TimeSpan.FromMinutes(2);

    /// <summary>Players live in the first 200 object slots; the rest are copies for group pose and cutscenes.</summary>
    private const int PlayerSlots = 200;

    private const int RecentLimit = 200;

    /// <summary>The game's GPU use from here on means the graphics card is the limit (at home in the first log: about 96%).</summary>
    private const double GpuBusyPercent = 90;

    private readonly Configuration config;
    private readonly Action save;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IObjectTable objects;
    private readonly ICondition condition;
    private readonly ITargetManager targets;
    private readonly IPartyList party;
    private readonly IPluginLog log;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IDataManager data;
    private readonly IGameConfig gameConfig;

    private readonly Governor governor = new();
    private readonly ViewTracker view;
    private readonly SessionStats stats = new(DateTime.UtcNow);
    private string? placeKey;
    private string placeName = string.Empty;
    private DateTime? placeUnknownSince;

    /// <summary>A house room whose address doesn't show up within this time counts as its zone.</summary>
    private static readonly TimeSpan PlaceUnknownLimit = TimeSpan.FromSeconds(10);
    private readonly FrameRateTracker frameRate = new();
    private readonly GpuMemory gpu;
    private readonly ModWeigher weigher;
    private readonly Hider hider;
    private readonly HashSet<string> shownByYou = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, DateTime> lastShown = [];
    private readonly List<(DateTime When, string Text)> recent = [];
    private List<(string Key, ushort Index)> visible = [];
    private HashSet<string> present = new(StringComparer.Ordinal);
    private Dictionary<int, string> keyByIndex = [];
    private DateTime nextTick;
    private DateTime settleUntil;
    private DateTime? showAllUntil;
    private uint territory;
    private readonly SystemMonitor monitor = new();
    private readonly GpuWatch gpuWatch = new();
    private readonly SessionLog sessionLog;
    private string loggedSettings = string.Empty;
    private float? rawFps;
    private bool windowActive;

    /// <summary>The memory budget the last time the window was in front (behind another window Windows lowers it).</summary>
    private ulong? frontBudget;

    /// <summary>This run of the game: a best frame rate saved under it is taken over after a plugin reload.</summary>
    private static readonly string GameRun = ThisGameRun();

    private static string ThisGameRun()
    {
        using var process = Process.GetCurrentProcess();
        return $"{Environment.ProcessId}:{process.StartTime.ToUniversalTime().Ticks}";
    }

    /// <summary>/xlstats numbers go to the log as one line this often.</summary>
    private static readonly TimeSpan PluginTimesEvery = TimeSpan.FromMinutes(1);
    // Made only while "Also plugin times from /xlstats" is on: until then nothing looks into Dalamud's internals.
    private XlStats? xlStats;
    private readonly PluginTimes pluginTimes = new();
    private int framesSinceSample;
    private DateTime? lastPluginSample;
    private DateTime nextPluginTimes;

    /// <summary>A frame where Headroom took this long goes to the log, with what took the time (at most one line per gap).</summary>
    private const double SlowFrameMs = 30;
    private static readonly TimeSpan SlowFrameGap = TimeSpan.FromSeconds(5);
    private readonly DateTime startedAt = DateTime.UtcNow;

    /// <summary>The first tick waits for the warm-up, at most this long (after a reload nobody is hidden yet anyway).</summary>
    private static readonly TimeSpan WarmUpWait = TimeSpan.FromSeconds(3);
    private readonly CancellationTokenSource warmUpStop = new();
    private Task warmUp = Task.CompletedTask;
    private DateTime nextSlowFrame;
    private double scanMs, decideMs, applyMs, logMs;

    public HeadroomService(Configuration config, Action save, IFramework framework, IClientState clientState,
        IObjectTable objects, ICondition condition, ITargetManager targets, IPartyList party, IPluginLog log,
        IDalamudPluginInterface pluginInterface, IGameGui gameGui, IDataManager data, IGameConfig gameConfig)
    {
        this.config = config;
        this.data = data;
        this.gameConfig = gameConfig;
        view = new ViewTracker(gameGui);
        this.save = save;
        this.framework = framework;
        this.clientState = clientState;
        this.objects = objects;
        this.condition = condition;
        this.targets = targets;
        this.party = party;
        this.log = log;
        this.pluginInterface = pluginInterface;
        gpu = new GpuMemory(pluginInterface.UiBuilder.DeviceHandle);
        weigher = new ModWeigher(pluginInterface);
        hider = new Hider(objects);
        sessionLog = new SessionLog(Path.Combine(pluginInterface.ConfigDirectory.FullName, "logs")) { Enabled = config.WriteLog };
        // The settings may have been saved inside a place with its own. No place is known until you're in the world,
        // so until then your settings for everywhere else are in use; a change made before that stays there.
        if (PlaceRules.Leave(config))
            save();
        // A reload or update in the same game keeps the best frame rate; it would otherwise start over in the crowd.
        float? bestKept = null;
        if (config.CarriedBestGame == GameRun && config.CarriedBestFps > 0f)
        {
            frameRate.RestoreBest(config.CarriedBestFps);
            bestKept = config.CarriedBestFps;
        }
        sessionLog.Write("start", new
        {
            version = typeof(HeadroomService).Assembly.GetName().Version?.ToString(),
            cores = Environment.ProcessorCount,
            bestKept = Round(bestKept),
        });
        warmUp = WarmUp.Start(data, log, warmUpStop.Token).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
                sessionLog.Write("warmUp", new { methods = t.Result.Methods, ms = t.Result.Ms, cancelled = t.Result.Cancelled ? true : (bool?)null });
        }, TaskScheduler.Default);
        framework.Update += OnUpdate;
        clientState.Login += OnLogin;
        clientState.Logout += OnLogout;
    }

    // In the log, so a gap there has a reason. type and code are the game's own numbers for how the logout came.
    private void OnLogin()
    {
        LogEvent("login", new { zone = clientState.TerritoryType });
        stats.Reset(DateTime.UtcNow);
    }

    private void OnLogout(int type, int code)
    {
        LogEvent("logout", new { type, code });
        // Logging back in counts as arriving, even in the same place: everyone loads in again. Only here, not
        // whenever the local player is missing: that happens on every loading screen, and a ward change stays a settle.
        // Dalamud raises Logout on the framework thread, like the tick that reads this.
        territory = 0;
        // Back at the title screen no place is known: a change made there goes to your settings for everywhere else.
        placeKey = null;
        placeUnknownSince = null;
        if (PlaceRules.Leave(config))
            save();
    }

    // What the window shows.
    public string Status { get; private set; } = "Starting.";
    public float? Fps => frameRate.Ready ? frameRate.Average : null;

    /// <summary>Why the frame rate doesn't count right now (window minimized, say), or null.</summary>
    public string? FrameRateNotCounted { get; private set; }
    public float BestFps => frameRate.Best;
    public float Target => governor.Target > 0f ? governor.Target : config.CurrentLevel.TargetFps;
    public (ulong Usage, ulong Budget)? Memory { get; private set; }
    public string? MemoryProblem => gpu.Problem;
    public bool PenumbraAnswers => weigher.PenumbraAnswers;
    public int MeasuredCount => weigher.MeasuredCount;
    public int SlowAnswerCount => weigher.SlowCount;

    /// <summary>What a drawn player costs the frame here, learned over the stay; null while not clear.</summary>
    public double? PerPlayerMs => governor.Cost.PerPlayerMs;

    /// <summary>Minutes the cost per player is learned from.</summary>
    public long CostMinutes => governor.Cost.Seconds / 60;
    public IReadOnlyList<Candidate> Players { get; private set; } = [];
    public IReadOnlyCollection<Hider.Hidden> Hidden => hider.All;
    public int HiddenCount => hider.Count;
    public DateTime? ShowingAllUntil => showAllUntil;
    public DateTime FrameRateIgnoredUntil => governor.FrameRateIgnoredUntil;
    public DateTime MemoryIgnoredUntil => governor.MemoryIgnoredUntil;
    public bool MemoryStuck => governor.MemoryStuck;
    public TimeSpan CalmWait => governor.CalmWait;
    public IReadOnlyList<(DateTime When, string Text)> Recent => recent;
    public IReadOnlySet<string> ShownByYou => shownByYou;
    public SystemSample? PcSample => Sys;
    public string? GpuProblem => monitor.GpuProblem
        ?? (gpuWatch.Dead ? "Windows reports 0% for every program while the game draws. A PC restart usually brings it back." : null);

    /// <summary>The PC this second, without GPU readings while Windows reports nothing real (<see cref="GpuWatch"/>).</summary>
    private SystemSample? Sys => gpuWatch.Dead && monitor.Latest is { } s ? s with { GpuGame = null, GpuAll = null } : monitor.Latest;
    public ulong? SharedMemory => gpu.SharedUsage;
    public SessionLog SessionLog => sessionLog;
    /// <summary>The /xlstats reader, or null while plugin times aren't logged.</summary>
    public XlStats? XlStats => xlStats;

    /// <summary>What happened since you logged in, per place.</summary>
    public SessionStats Stats => stats;

    public void ResetStats() => stats.Reset(DateTime.UtcNow);

    /// <summary>Where you are, as the window names it; null while not known.</summary>
    public string? PlaceName => placeKey == null ? null : placeName;

    /// <summary>The place you are at has its own settings, and they're in use.</summary>
    public bool PlaceSaved => placeKey != null && config.ActivePlace == placeKey;

    /// <summary>Gives the place you are at its own settings, starting as a copy of those in use.</summary>
    public void RememberPlace()
    {
        if (placeKey == null)
            return;
        PlaceRules.Remember(config, placeKey, placeName);
        save();
        Note($"Settings saved for {placeName}");
        LogEvent("place", new { zone = territory, house = placeKey.StartsWith("house:", StringComparison.Ordinal), saved = true, change = "remembered" });
    }

    /// <summary>Drops a place's own settings; if you are there, your settings for everywhere else take over.</summary>
    public void ForgetPlace(string key)
    {
        var here = config.ActivePlace == key;
        PlaceRules.Forget(config, key);
        save();
        if (here)
        {
            Note("Back to your settings for everywhere else");
            LogEvent("place", new { zone = territory, house = key.StartsWith("house:", StringComparison.Ordinal), saved = false, change = "forgotten" });
        }
    }

    /// <summary>Shows all hidden players and pauses hiding for <see cref="ShowAllFor"/>.</summary>
    public void ShowEveryoneForAWhile()
    {
        showAllUntil = DateTime.UtcNow + ShowAllFor;
        ShowAll("shown for two minutes");
    }

    public void Resume()
    {
        showAllUntil = null;
        nextTick = default;
    }

    /// <summary>Shows a hidden player and keeps them shown until the plugin restarts.</summary>
    public void ShowPlayer(uint id, string key)
    {
        shownByYou.Add(key);
        var name = hider.All.FirstOrDefault(h => h.Id == id)?.Name;
        hider.Show(id);
        lastShown[id] = DateTime.UtcNow;
        if (name != null)
        {
            Note($"Showed {name} (your choice)");
            LogEvent("show", new { id = sessionLog.IdOf(key), why = "your choice" });
        }
    }

    /// <summary>Lets Headroom hide a player you showed again.</summary>
    public void ForgetShown(string key) => shownByYou.Remove(key);

    /// <summary>
    /// Adds "Name@World" or a bare "Name" to the never-hide list, with a note like "DJ" if given (no note keeps an
    /// existing one). False if nothing changed or the entry isn't usable.
    /// </summary>
    public bool AddAlwaysShow(string entry, string? note = null)
    {
        var clean = AlwaysList.Clean(entry);
        if (clean.Length == 0)
            return false;
        var changed = false;
        var existing = config.AlwaysShow.FirstOrDefault(e => e.Equals(clean, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            config.AlwaysShow.Add(clean);
            existing = clean;
            changed = true;
        }
        var text = AlwaysList.CleanNote(note);
        if (text.Length > 0 && NoteOf(existing) != text)
        {
            config.AlwaysShowNotes[existing] = text;
            changed = true;
        }
        if (changed)
            save();
        return changed;
    }

    public bool IsAlwaysShown(string key) => AlwaysList.Matches(config.AlwaysShow, key);

    /// <summary>The note of a list entry, like "DJ", or null.</summary>
    public string? NoteOf(string entry) => config.AlwaysShowNotes.TryGetValue(entry, out var note) ? note : null;

    /// <summary>The note that goes with a player (their own entry, else a bare-name entry), or null.</summary>
    public string? NoteForPlayer(string key) => AlwaysList.NoteFor(config.AlwaysShowNotes, key);

    /// <summary>Sets or clears a list entry's note. While typing it isn't cleaned or saved yet; <paramref name="done"/> does both.</summary>
    public void SetNote(string entry, string note, bool done)
    {
        var text = done ? AlwaysList.CleanNote(note) : note;
        if (string.IsNullOrWhiteSpace(text))
            config.AlwaysShowNotes.Remove(entry);
        else
            config.AlwaysShowNotes[entry] = text;
        if (done)
            save();
    }

    /// <summary>
    /// Takes one entry off the never-hide list, with its note, and lets Headroom hide them again (the "Never hide" and
    /// "DJ" buttons also showed them, which alone would keep them until the plugin restarts).
    /// </summary>
    public void RemoveAlwaysShow(string entry)
    {
        config.AlwaysShow.RemoveAll(e => e.Equals(entry, StringComparison.OrdinalIgnoreCase));
        shownByYou.RemoveWhere(key => AlwaysList.Matches([entry], key));
        PruneNotes();
        save();
    }

    /// <summary>
    /// Puts the player on the never-hide list (with the note, if given), or takes them off (with a bare-name entry for
    /// them too) and lets Headroom hide them again. Returns whether they're on the list now.
    /// </summary>
    public bool ToggleAlwaysShow(string key, string? note = null)
    {
        if (AlwaysList.Remove(config.AlwaysShow, key) > 0)
        {
            PruneNotes();
            shownByYou.Remove(key);
            save();
            return false;
        }
        AddAlwaysShow(key, note);
        return true;
    }

    private void PruneNotes() => config.AlwaysShowNotes = AlwaysList.CleanNotes(config.AlwaysShowNotes, config.AlwaysShow);

    /// <summary>The player you have targeted, if it's a player.</summary>
    public IPlayerCharacter? TargetPlayer => targets.Target as IPlayerCharacter;

    public bool IsSelf(IPlayerCharacter pc) => objects.LocalPlayer is { } me && me.EntityId == pc.EntityId;

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        var start = Stopwatch.GetTimestamp();
        long enforced = start, asked = start;
        var ticked = false;
        try
        {
            monitor.SetMainThread();
            framesSinceSample++;
            if (hider.Count > 0)
            {
                var keys = hider.All.ToDictionary(h => h.Id, h => h.Key);
                if (hider.Enforce() is { } mounted)
                {
                    foreach (var (id, name) in mounted)
                    {
                        lastShown[id] = now;
                        Note($"Showed {name} (mounted)");
                        if (keys.TryGetValue(id, out var key))
                            LogEvent("show", new { id = sessionLog.IdOf(key), why = "mounted" });
                    }
                }
            }
            enforced = Stopwatch.GetTimestamp();
            // Not in the first seconds in a place either: everyone loads in then, and Penumbra's answers are slowest
            // (432 ms once, 8 s after arriving back at the party in the morning of 2026-12-12).
            if (config.Enabled && visible.Count > 0 && !BetweenAreas() && now >= settleUntil)
                weigher.Step(now, visible, present, i => keyByIndex.GetValueOrDefault(i), StillThere);
            asked = Stopwatch.GetTimestamp();
            if (now >= nextTick && (warmUp.IsCompleted || now - startedAt >= WarmUpWait))
            {
                nextTick = now + TickGap;
                ticked = true;
                scanMs = decideMs = applyMs = logMs = 0;
                SamplePluginTimes(now);
                Tick(now);
            }
        }
        catch (Exception e)
        {
            log.Error(e, "Headroom stopped for a moment.");
            nextTick = now + TimeSpan.FromSeconds(10);
        }
        NoteSlowFrame(now, start, enforced, asked, ticked);
    }

    /// <summary>
    /// A frame where Headroom took long goes to the log with its parts, so the next hitch says where it came from
    /// (keeping players hidden, asking Penumbra, or the once-a-second tick and its steps).
    /// </summary>
    private void NoteSlowFrame(DateTime now, long start, long enforced, long asked, bool ticked)
    {
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms < SlowFrameMs || now < nextSlowFrame)
            return;
        nextSlowFrame = now + SlowFrameGap;
        LogEvent("slowFrame", new
        {
            ms = Math.Round(ms, 1),
            keepHiddenMs = Math.Round(Stopwatch.GetElapsedTime(start, enforced).TotalMilliseconds, 1),
            penumbraMs = Math.Round(Stopwatch.GetElapsedTime(enforced, asked).TotalMilliseconds, 1),
            tickMs = ticked ? Math.Round(Stopwatch.GetElapsedTime(asked).TotalMilliseconds, 1) : (double?)null,
            scanMs = ticked ? Math.Round(scanMs, 1) : (double?)null,
            decideMs = ticked ? Math.Round(decideMs, 1) : (double?)null,
            applyMs = ticked ? Math.Round(applyMs, 1) : (double?)null,
            logMs = ticked ? Math.Round(logMs, 1) : (double?)null,
            players = Players.Count,
            sinceStartS = Math.Round((now - startedAt).TotalSeconds),
        });
    }

    private static double MsSince(long from) => Stopwatch.GetElapsedTime(from).TotalMilliseconds;

    private void Tick(DateTime now)
    {
        var me = objects.LocalPlayer;
        if (me == null)
        {
            // ShowAll leaves slots that hold someone else alone, so it's safe with the objects gone.
            hider.ShowAll();
            governor.Reset();
            frameRate.Clear();
            rawFps = null;
            FrameRateNotCounted = null;
            visible = [];
            Players = [];
            Status = "Not logged in.";
            return;
        }
        if (clientState.TerritoryType != territory)
        {
            // A minute of plugin times stays in one place.
            FlushPluginTimes(now);
            territory = clientState.TerritoryType;
            LogEvent("zone", new { zone = territory });
            hider.ShowAll();
            governor.Reset();
            weigher.Clear();
            frameRate.Clear();
            lastShown.Clear();
            view.Clear();
            placeKey = null;
            placeUnknownSince = null;
            // The place you were at ends here, so a change made before the next one is known stays out of it.
            if (PlaceRules.Leave(config))
                save();
            settleUntil = now + Settle;
        }
        if (showAllUntil is { } until && now >= until)
            showAllUntil = null;
        // A ward or instance change keeps the territory id, but everyone loads in again.
        if (BetweenAreas())
            settleUntil = now + Settle;
        else
            UpdatePlace(now);

        var pause = PauseReason(now);
        var fw = CsFramework.Instance();
        windowActive = fw != null && !fw->WindowInactive;
        rawFps = fw != null && FrameRateCounts(fw, me) ? fw->FrameRate : null;
        if (rawFps is { } fps)
            frameRate.Add(fps, pause == null);
        else
            frameRate.Clear();
        Memory = gpu.Read();
        if (gpuWatch.Feed(monitor.Latest?.GpuAll, rawFps.HasValue))
            LogEvent("gpuCounters", new { working = !gpuWatch.Dead });

        var mark = Stopwatch.GetTimestamp();
        var players = Scan(me, now);
        scanMs = MsSince(mark);
        if (pause != null)
        {
            if (hider.Count > 0)
                ShowAll(pause);
            governor.Pause();
            Players = players;
            Status = pause;
            mark = Stopwatch.GetTimestamp();
            CountSecond(now, players, watching: false);
            LogSample(pause, players);
            logMs = MsSince(mark);
            return;
        }

        // Graphics memory hides only while the game window is in front: behind another window Windows gives the game
        // a smaller budget (15.4 GB down to 11.1 GB in a test), which alone shouldn't hide anyone. There it still
        // decides whether a return fits, measured against the budget the game had in front.
        if (windowActive && Memory is { } front)
            frontBudget = front.Budget;
        var budget = windowActive ? Memory?.Budget : frontBudget ?? Memory?.Budget;
        var snapshot = new Snapshot(now, Fps, frameRate.Best, Memory?.Usage, budget,
            players, frameRate.Ready ? frameRate.Steady ?? 0f : null, GpuBusy: Sys?.GpuGame >= GpuBusyPercent,
            MemoryCanHide: windowActive, NearRadius: config.NearRadius);
        mark = Stopwatch.GetTimestamp();
        var outcome = governor.Step(snapshot, config.CurrentLevel, config.MaxHidden, config.View, config.Priority);
        decideMs = MsSince(mark);
        mark = Stopwatch.GetTimestamp();
        foreach (var result in outcome.Results)
        {
            Note(Describe(result, players));
            LogCheck(result, players);
            stats.Checked(result);
        }
        foreach (var note in outcome.Notes)
        {
            Note(note);
            LogEvent("note", new { text = note });
        }
        foreach (var step in outcome.Steps)
            Apply(step, players, now);
        Players = Scan(me, now);
        Status = outcome.Status;
        applyMs = MsSince(mark);
        mark = Stopwatch.GetTimestamp();
        CountSecond(now, Players, watching: true);
        LogSample(null, Players);
        logMs = MsSince(mark);
    }

    /// <summary>The frame rate this second is the one you see (<see cref="FrameRateSource"/>); else says why not.</summary>
    private bool FrameRateCounts(CsFramework* fw, IPlayerCharacter me)
    {
        // Not known: as before, only the window in front counts.
        var limitedInBackground = !gameConfig.TryGet(SystemConfigOption.FPSInActive, out uint inactive) || inactive != 0;
        var afkLimited = gameConfig.TryGet(SystemConfigOption.FPSDownAFK, out uint afk) && afk != 0
                         && me.OnlineStatus.RowId == StatusRule.AwayFromKeyboard;
        var window = fw->GameWindow;
        var minimized = window != null && window->WindowHandle != 0
                        && TerraFX.Interop.Windows.Windows.IsIconic((TerraFX.Interop.Windows.HWND)window->WindowHandle);
        FrameRateNotCounted = FrameRateSource.NotCounted(!fw->WindowInactive, limitedInBackground, minimized, afkLimited);
        return FrameRateNotCounted == null;
    }

    /// <summary>"This session": every second outside loading screens and the wait after arriving.</summary>
    private void CountSecond(DateTime now, IReadOnlyList<Candidate> players, bool watching)
    {
        if (BetweenAreas() || now < settleUntil)
            return;
        var key = placeKey ?? $"zone:{territory}";
        var name = placeKey != null ? placeName : PlaceReader.ZoneName(territory, data);
        stats.Second(key, name, rawFps, Target, players.Count, hider.Count, watching,
            players.Where(p => p.Keep != Keep.None).Select(p => p.Keep));
    }

    /// <summary>
    /// Notices a new place and swaps in its own settings (or your settings for everywhere else). Not between areas:
    /// a house's id is only there once you're inside.
    /// </summary>
    private void UpdatePlace(DateTime now)
    {
        var read = PlaceReader.Read(clientState.TerritoryType, data);
        if (read == null)
        {
            // A room that never names its house (an apartment lobby, maybe): after a while it counts as its zone.
            placeUnknownSince ??= now;
            if (now - placeUnknownSince.Value < PlaceUnknownLimit)
                return;
            read = PlaceReader.Zone(clientState.TerritoryType, data);
        }
        else
        {
            placeUnknownSince = null;
        }
        var place = read.Value;
        placeName = place.Name;
        if (place.Key == placeKey)
            return;
        placeKey = place.Key;
        if (!PlaceRules.Arrive(config, place.Key))
            return;
        save();
        var saved = config.ActivePlace != null;
        Note(saved ? $"Using the settings saved for {place.Name}" : "Using your settings for everywhere else");
        LogEvent("place", new { zone = territory, house = place.IsHouse, saved, change = "arrived" });
    }

    /// <summary>
    /// Once a second: what /xlstats measured since the last second, only while you have its tracking on and both the
    /// log and "Also plugin times from /xlstats" are on. One log line a minute.
    /// </summary>
    private void SamplePluginTimes(DateTime now)
    {
        var frames = framesSinceSample;
        framesSinceSample = 0;
        // Usually a second; longer after an error paused the tick.
        var seconds = lastPluginSample is { } last ? (now - last).TotalSeconds : 1;
        lastPluginSample = now;
        if (!config.WriteLog || !config.LogPluginTimes)
        {
            // Switched off: what was gathered still goes out, and switching on again starts afresh.
            if (xlStats != null)
            {
                FlushPluginTimes(now);
                xlStats = null;
            }
            return;
        }
        xlStats ??= new XlStats();
        xlStats.Sample(pluginTimes, frames, seconds);
        if (now >= nextPluginTimes)
            FlushPluginTimes(now);
    }

    private void FlushPluginTimes(DateTime now)
    {
        nextPluginTimes = now + PluginTimesEvery;
        if (pluginTimes.IsEmpty)
            return;
        var times = pluginTimes.Take();
        LogEvent("pluginTimes", new { zone = territory, framework = LogTimes(times.Framework), draw = LogTimes(times.Draw) });
    }

    private static object? LogTimes(PluginTimes.SectionSummary? s) => s == null ? null : new
    {
        seconds = s.Seconds,
        frameMs = s.FrameMs,
        msPerFrame = s.MsPerFrame,
        count = s.Count,
        rest = s.Rest,
        // A list, not a query: the line is turned into text later, on another thread.
        top = s.Top.Select(r => new { name = r.Name, ms = r.Ms, peak = r.Peak, longest = r.Longest }).ToList(),
    };

    // The detailed log. Players appear as P1, P2 and so on, never by name.

    private void LogEvent(string kind, object record)
    {
        sessionLog.Enabled = config.WriteLog;
        sessionLog.Write(kind, record);
    }

    private void LogSample(string? pause, IReadOnlyList<Candidate> players)
    {
        LogSettingsIfChanged();
        var sys = Sys;
        var fit = governor.Cost.Fit();
        LogEvent("sample", new
        {
            zone = territory,
            paused = pause,
            status = pause == null ? Status : null,
            // Another window has the focus (fpsNow is still there if the game doesn't limit itself then).
            background = windowActive ? (bool?)null : true,
            fps = Round(Fps),
            fpsNow = Round(rawFps),
            best = Round(frameRate.Best),
            target = Round(Target),
            hidden = hider.Count,
            // The wait before returns, while someone is hidden.
            calmWaitS = hider.Count > 0 ? Math.Round(governor.CalmWait.TotalSeconds) : (double?)null,
            // What a drawn player costs the frame here (FrameCost): ms, how closely frame time follows the players
            // drawn, and whether that counts yet. Only once there are enough seconds to say anything.
            playerMs = fit is { } f && governor.Cost.Seconds >= 60 ? Math.Round(f.Slope, 3) : (double?)null,
            playerMsR = fit is { } r && governor.Cost.Seconds >= 60 ? Math.Round(r.Correlation, 2) : (double?)null,
            playerMsClear = fit is { Clear: true } ? true : (bool?)null,
            visible = players.Count(p => p.Drawn),
            players = players.Count,
            // Off the screen right now (hidden ones too).
            outOfView = players.Count(p => !p.InView),
            // Why the others stay, so the log shows what each rule costs ("Around": 5).
            kept = players.Where(p => p.Keep != Keep.None).GroupBy(p => p.Keep).ToDictionary(g => g.Key.ToString(), g => g.Count()),
            measured = players.Count(p => p.Measured),
            vramMb = MbOf(Memory?.Usage),
            vramBudgetMb = MbOf(Memory?.Budget),
            sharedMb = MbOf(gpu.SharedUsage),
            gpuGame = Round(sys?.GpuGame),
            gpuAll = Round(sys?.GpuAll),
            cpuGame = Round(sys?.CpuGame),
            mainThread = Round(sys?.MainThread),
            gameRamMb = sys == null ? (long?)null : sys.GameRam >> 20,
            gamePrivateMb = MbOf(sys?.GamePrivate),
            dotnetHeapMb = sys == null ? (long?)null : sys.DotnetHeap >> 20,
            ramFreeMb = MbOf(sys?.RamFree),
            ramTotalMb = MbOf(sys?.RamTotal),
            commitMb = MbOf(sys?.CommitUsed),
            commitLimitMb = MbOf(sys?.CommitLimit),
        });
    }

    /// <summary>The system right now, attached to hide and check lines.</summary>
    private object SystemNow()
    {
        var sys = Sys;
        return new
        {
            fps = Round(Fps),
            vramMb = MbOf(Memory?.Usage),
            sharedMb = MbOf(gpu.SharedUsage),
            gpuGame = Round(sys?.GpuGame),
            mainThread = Round(sys?.MainThread),
            gameRamMb = sys == null ? (long?)null : sys.GameRam >> 20,
        };
    }

    private void LogCheck(CheckResult r, IReadOnlyList<Candidate> players)
    {
        var key = players.FirstOrDefault(p => p.Id == r.Id)?.Key ?? hider.All.FirstOrDefault(h => h.Id == r.Id)?.Key;
        var memory = r.Pressure == Pressure.Memory;
        LogEvent("check", new
        {
            id = key == null ? "left" : sessionLog.IdOf(key),
            pressure = memory ? "memory" : "frameRate",
            before = memory ? Math.Round(r.Before / 1048576.0) : Math.Round(r.Before, 2),
            after = memory ? Math.Round(r.After / 1048576.0) : Math.Round(r.After, 2),
            unit = memory ? "MB" : "fps",
            verdict = r.Verdict.ToString(),
            now = SystemNow(),
        });
    }

    private void LogSettingsIfChanged()
    {
        var level = config.CurrentLevel;
        var around = string.Join(',', new[]
        {
            config.AroundFriends ? "friends" : null, config.AroundParty ? "party" : null, config.AroundFreeCompany ? "freeCompany" : null,
            config.AroundAlwaysShow ? "alwaysShow" : null, config.AroundTarget ? "target" : null,
        }.Where(s => s != null));
        var text = string.Join('|', config.Enabled, level.Id, level.TargetFps, level.MemoryLimit, config.MaxHidden, config.Priority, config.NearRadius,
            config.KeepFriends, config.KeepFreeCompany, config.KeepAlliance, config.HideNames, config.AlwaysShow.Count,
            config.KeepTargetingMe, config.KeepPerformers, config.KeepMateriaIcon, config.AroundRadius, around,
            config.OutOfView, config.ReturnOutOfView, config.ReturnWaitSeconds, config.ActivePlace != null, config.Places.Count,
            config.LogPluginTimes);
        if (text == loggedSettings)
            return;
        loggedSettings = text;
        LogEvent("settings", new
        {
            enabled = config.Enabled,
            level = level.Id,
            targetFps = level.TargetFps,
            memoryLimit = level.MemoryLimit,
            maxHidden = config.MaxHidden,
            priority = config.Priority.ToString(),
            nearYalms = config.NearRadius,
            keepFriends = config.KeepFriends,
            keepFreeCompany = config.KeepFreeCompany,
            keepAlliance = config.KeepAlliance,
            hideNames = config.HideNames,
            alwaysShow = config.AlwaysShow.Count,
            keepTargetingMe = config.KeepTargetingMe,
            keepPerformers = config.KeepPerformers,
            keepMateriaIcon = config.KeepMateriaIcon,
            aroundYalms = config.AroundRadius,
            aroundOf = around,
            outOfView = config.OutOfView.ToString(),
            returnOutOfView = config.ReturnOutOfView,
            returnWaitS = config.ReturnWaitSeconds,
            // The settings of a saved place are in use (no address in the log).
            placeSettings = config.ActivePlace != null,
            savedPlaces = config.Places.Count,
            logPluginTimes = config.LogPluginTimes,
        });
    }

    private static double? Round(double? value) => value is { } v && double.IsFinite(v) ? Math.Round(v, 1) : null;

    private static double? Round(float? value) => Round((double?)value);

    private static long? MbOf(ulong? bytes) => bytes is { } b ? (long)(b >> 20) : null;

    /// <summary>"After hiding X: 21.0 to 22.3 fps (helped)", so a test shows what one player costs.</summary>
    private string Describe(CheckResult r, IReadOnlyList<Candidate> players)
    {
        var name = players.FirstOrDefault(p => p.Id == r.Id)?.Name
                   ?? hider.All.FirstOrDefault(h => h.Id == r.Id)?.Name
                   ?? "a player who left";
        var verdict = r.Verdict switch
        {
            CheckVerdict.Helped => "helped",
            CheckVerdict.TooLittle => "too little alone",
            _ => r.Pressure == Pressure.FrameRate ? "frame rate fell for another reason" : "memory grew for another reason",
        };
        return r.Pressure == Pressure.FrameRate
            ? $"After hiding {name}: {r.Before:0.0} to {r.After:0.0} fps ({r.After - r.Before:+0.0;-0.0;0.0}), {verdict}"
            : $"After hiding {name}: graphics memory {r.Before / 1073741824.0:0.00} to {r.After / 1073741824.0:0.00} GB ({(r.Before - r.After) / 1048576.0:0} MB freed), {verdict}";
    }

    private void Apply(Step step, IReadOnlyList<Candidate> players, DateTime now)
    {
        var who = players.FirstOrDefault(p => p.Id == step.Id);
        if (step.Hide)
        {
            if (who == null || objects.FirstOrDefault(o => o.EntityId == step.Id) is not IPlayerCharacter pc)
                return;
            var key = KeyOf(pc);
            if (hider.Hide(pc, key, step.Why, config.HideNames, now, objects.LocalPlayer?.Position ?? pc.Position))
            {
                stats.Hid(step.Why == WhyMemory);
                var where = who.InView ? "on screen" : "out of view";
                Note($"Hid {who.Name} ({step.Why}; {who.Distance:0} y, {where}, {Mb(who.Bytes)}, {Kilo(who.Triangles)} triangles)");
                LogEvent("hide", new
                {
                    id = sessionLog.IdOf(key),
                    why = step.Why,
                    distance = Math.Round(who.Distance, 1),
                    inView = who.InView,
                    outOfViewS = Math.Round(who.OutOfViewFor.TotalSeconds, 1),
                    measured = who.Measured,
                    textureMb = who.Bytes >> 20,
                    triangles = who.Triangles,
                    // Soon after a return: whether the wait before returns doubled, or people had arrived.
                    flip = governor.HideFlip == Flip.None ? null : governor.HideFlip.ToString(),
                    calmWaitS = Math.Round(governor.CalmWait.TotalSeconds),
                    now = SystemNow(),
                });
            }
            return;
        }
        var hiddenEntry = hider.All.FirstOrDefault(h => h.Id == step.Id);
        if (hiddenEntry == null)
            return;
        var moved = Moved(hiddenEntry);
        hider.Show(step.Id);
        lastShown[step.Id] = now;
        stats.Returned();
        var seen = who == null ? string.Empty : $"; {who.Distance:0} y{(who.InView ? ", on screen" : ", out of view")}";
        Note($"Showed {who?.Name ?? hiddenEntry.Name} ({step.Why}{seen})");
        LogEvent("show", new
        {
            id = sessionLog.IdOf(hiddenEntry.Key),
            why = step.Why,
            inView = who?.InView,
            // Where they are now and how it came to that since the hide, so "near you" can be told apart:
            // they walked up, or you walked over.
            distance = who == null ? (double?)null : Math.Round(who.Distance, 1),
            hiddenDistance = Math.Round(System.Numerics.Vector3.Distance(hiddenEntry.YouAt, hiddenEntry.TheyAt), 1),
            hiddenS = Math.Round((now - hiddenEntry.Since).TotalSeconds, 1),
            youMoved = moved.You,
            theyMoved = moved.They,
            now = SystemNow(),
        });
    }

    /// <summary>How far you and they moved since they were hidden, in yalms; null where it can't be read.</summary>
    private (double? You, double? They) Moved(Hider.Hidden entry)
    {
        double? you = objects.LocalPlayer is { } me ? Math.Round(System.Numerics.Vector3.Distance(me.Position, entry.YouAt), 1) : null;
        double? they = objects.FirstOrDefault(o => o.EntityId == entry.Id) is IPlayerCharacter pc
            ? Math.Round(System.Numerics.Vector3.Distance(pc.Position, entry.TheyAt), 1)
            : null;
        return (you, they);
    }

    /// <summary>The governor's reason for a memory hide (<see cref="Governor.Step"/>).</summary>
    private const string WhyMemory = "graphics memory";

    private void ShowAll(string why)
    {
        if (hider.Count == 0)
            return;
        var count = hider.Count;
        var now = DateTime.UtcNow;
        foreach (var h in hider.All)
            lastShown[h.Id] = now;
        hider.ShowAll();
        Note($"Showed everyone ({count}): {why}");
        LogEvent("showAll", new { count, why });
    }

    /// <summary>Any of these: a cutscene is playing, in a quest event or watched from the menu.</summary>
    private static readonly ConditionFlag[] CutsceneFlags =
        [ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78, ConditionFlag.OccupiedInCutSceneEvent];

    /// <summary>Any of these: inside a duty (the game sets different ones for different kinds).</summary>
    private static readonly ConditionFlag[] DutyFlags =
        [ConditionFlag.BoundByDuty, ConditionFlag.BoundByDuty56, ConditionFlag.BoundByDuty95];

    /// <summary>
    /// Why hiding is paused right now, or null. Your own choices first, then the moments around a zone change, then
    /// game states where everyone should be seen.
    /// </summary>
    private string? PauseReason(DateTime now)
    {
        if (!config.Enabled)
            return "Off.";
        if (showAllUntil is { } until)
            return $"Showing everyone until {until.ToLocalTime():HH:mm:ss}.";
        if (BetweenAreas())
            return "Changing areas.";
        if (now < settleUntil)
            return "New area: everyone gets a moment to load in first.";
        if (condition.Any(CutsceneFlags))
            return "Cutscene: everyone is visible.";
        if (condition.Any(DutyFlags))
            return "In a duty: everyone is visible.";
        if (clientState.IsPvP)
            return "PvP: everyone is visible.";
        if (clientState.IsGPosing)
            return "Group pose: everyone is visible.";
        return null;
    }

    private bool BetweenAreas() => condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];

    private readonly record struct Seen(IPlayerCharacter Player, string Key, float Distance, bool Hidden, bool Drawn, Keep Keep);

    /// <summary>Which of your groups a player belongs to, whether or not that group is kept.</summary>
    private readonly record struct Groups(bool Target, bool Party, bool Alliance, bool Friend, bool FreeCompany, bool Always);

    private readonly record struct Found(IPlayerCharacter Player, string Key, float Distance, bool Hidden, bool Drawn, Groups Groups);

    /// <summary>
    /// A cross-world party isn't in the party list, and the game doesn't mark its members as party either: outside
    /// duties they're only in this proxy. Your own group of it, not the other groups of an alliance.
    /// </summary>
    private static void AddCrossWorldParty(HashSet<uint> partyIds)
    {
        if (!InfoProxyCrossRealm.IsCrossRealmParty())
            return;
        var count = Math.Min((int)InfoProxyCrossRealm.GetPartyMemberCount(), 8);
        for (var i = 0; i < count; i++)
        {
            var member = InfoProxyCrossRealm.GetGroupMember((uint)i);
            if (member != null)
                partyIds.Add(member->EntityId);
        }
    }

    /// <summary>The players around you, with why they stay and what their mods cost.</summary>
    private List<Candidate> Scan(IPlayerCharacter me, DateTime now)
    {
        var targetIds = new HashSet<uint>();
        foreach (var t in new[] { targets.Target, targets.FocusTarget, targets.SoftTarget })
        {
            if (t != null)
                targetIds.Add(t.EntityId);
        }
        var partyIds = party.Select(m => m.EntityId).ToHashSet();
        AddCrossWorldParty(partyIds);
        var myTag = me.CompanyTag.TextValue;

        var found = new List<Found>();
        foreach (var obj in objects)
        {
            if (obj.ObjectIndex >= PlayerSlots || obj is not IPlayerCharacter pc || pc.EntityId == me.EntityId || pc.Address == 0)
                continue;
            var key = KeyOf(pc);
            var go = (GameObject*)pc.Address;
            var hidden = hider.IsHidden(pc.EntityId);
            var drawn = !hidden && go->DrawObject != null && (go->RenderFlags & VisibilityFlags.Model) == 0;
            var flags = pc.StatusFlags;
            var groups = new Groups(
                Target: targetIds.Contains(pc.EntityId),
                Party: flags.HasFlag(StatusFlags.PartyMember) || partyIds.Contains(pc.EntityId),
                Alliance: flags.HasFlag(StatusFlags.AllianceMember),
                Friend: flags.HasFlag(StatusFlags.Friend),
                FreeCompany: myTag.Length > 0 && pc.CompanyTag.TextValue == myTag,
                Always: AlwaysList.Matches(config.AlwaysShow, key));
            found.Add(new Found(pc, key, Vector3Distance(me, pc), hidden, drawn, groups));
        }

        var around = AroundRule.Kept(found.Select(f => f.Player.Position).ToList(), found.Select(f => IsAnchor(f.Groups)).ToList(),
            found.Select(f => f.Hidden).ToList(), config.AroundRadius);
        var seen = found.Select((f, i) => new Seen(f.Player, f.Key, f.Distance, f.Hidden, f.Drawn,
            KeepOf(f.Player, f.Key, f.Distance, f.Hidden, f.Groups, around[i], me))).ToList();

        visible = seen.Where(s => s.Drawn).Select(s => (s.Key, s.Player.ObjectIndex)).ToList();
        present = seen.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        keyByIndex = seen.ToDictionary(s => (int)s.Player.ObjectIndex, s => s.Key);
        // Where the camera looks: hidden players too, so they can come back while you look away.
        var looks = new Dictionary<uint, (bool InView, TimeSpan OutFor)>();
        foreach (var s in seen)
            looks[s.Player.EntityId] = view.Look(s.Player.EntityId, s.Player.Position, now);
        view.KeepOnly(looks.Keys.ToHashSet());

        var visibleFiles = new Dictionary<string, IReadOnlyList<ModFile>>(StringComparer.Ordinal);
        foreach (var s in seen.Where(s => s.Drawn))
        {
            if (weigher.FilesOf(s.Key) is { } files)
                visibleFiles[s.Key] = files;
        }
        var freeable = ModFiles.Freeable(visibleFiles);
        var loaded = ModFiles.Loaded(visibleFiles.Values);

        return seen.Select(s =>
        {
            var files = weigher.FilesOf(s.Key);
            return new Candidate
            {
                Id = s.Player.EntityId,
                Name = s.Player.Name.TextValue,
                Key = s.Key,
                Distance = s.Distance,
                Hidden = s.Hidden,
                Drawn = s.Drawn,
                Keep = s.Keep,
                Measured = files != null,
                Bytes = files == null ? 0 : s.Hidden ? ModFiles.Added(files, loaded) : freeable.GetValueOrDefault(s.Key),
                Triangles = files == null ? 0 : ModFiles.Triangles(files),
                LastShown = lastShown.GetValueOrDefault(s.Player.EntityId, DateTime.MinValue),
                InView = looks[s.Player.EntityId].InView,
                OutOfViewFor = looks[s.Player.EntityId].OutFor,
            };
        }).ToList();
    }

    /// <summary>
    /// Someone the "around" radius is measured from: in a group you picked, and only if that group stays itself
    /// (with friends not kept, a far friend may be hidden, and then the people next to them shouldn't stay instead).
    /// </summary>
    private bool IsAnchor(Groups g) =>
        (config.AroundFriends && config.KeepFriends && g.Friend) || (config.AroundParty && g.Party)
        || (config.AroundFreeCompany && config.KeepFreeCompany && g.FreeCompany)
        || (config.AroundAlwaysShow && g.Always) || (config.AroundTarget && g.Target);

    private Keep KeepOf(IPlayerCharacter pc, string key, float distance, bool hidden, Groups g, bool around, IPlayerCharacter me)
    {
        if (g.Target)
            return Keep.Target;
        if (g.Party)
            return Keep.Party;
        if (config.KeepAlliance && g.Alliance)
            return Keep.Alliance;
        if (config.KeepFriends && g.Friend)
            return Keep.Friend;
        if (config.KeepFreeCompany && g.FreeCompany)
            return Keep.FreeCompany;
        if (g.Always)
            return Keep.AlwaysShow;
        if (shownByYou.Contains(key))
            return Keep.ShownByYou;
        if (config.KeepTargetingMe && pc.TargetObjectId == me.GameObjectId)
            return Keep.TargetsYou;
        var mode = ((Character*)pc.Address)->Mode;
        if (config.KeepPerformers && mode == CharacterModes.Performance)
            return Keep.Performing;
        if (config.KeepMateriaIcon && pc.OnlineStatus.RowId == StatusRule.LookingToMeldMateria)
            return Keep.MateriaIcon;
        if (NearRule.IsNear(distance, config.NearRadius, hidden))
            return Keep.Near;
        if (around)
            return Keep.Around;
        // Riders stay: hiding a player together with their mount isn't tested yet.
        if (mode is CharacterModes.Mounted or CharacterModes.RidingPillion)
            return Keep.Mounted;
        return Keep.None;
    }

    /// <summary>The slot still holds this player, with a model (so Penumbra can list their files).</summary>
    private bool StillThere(ushort index, string key) =>
        objects[index] is IPlayerCharacter pc && pc.Address != 0 && ((GameObject*)pc.Address)->DrawObject != null && KeyOf(pc) == key;

    private static float Vector3Distance(IPlayerCharacter a, IPlayerCharacter b) => System.Numerics.Vector3.Distance(a.Position, b.Position);

    /// <summary>"Name@World", how the never-hide list names a player.</summary>
    internal static string KeyOf(IPlayerCharacter pc) => KeyOf(pc.Name.TextValue, pc.HomeWorld);

    internal static string KeyOf(string name, RowRef<Lumina.Excel.Sheets.World> homeWorld)
    {
        var world = homeWorld.ValueNullable?.Name.ToString();
        return $"{name}@{(string.IsNullOrEmpty(world) ? homeWorld.RowId.ToString() : world)}";
    }

    /// <summary>For "Recent" in the window only. Not to dalamud.log: these texts name players and houses.</summary>
    private void Note(string text)
    {
        recent.Insert(0, (DateTime.Now, text));
        if (recent.Count > RecentLimit)
            recent.RemoveAt(recent.Count - 1);
    }

    internal static string Mb(long bytes) => $"{bytes / 1048576.0:0} MB";

    internal static string Kilo(long count) => count >= 1000 ? $"{count / 1000.0:0}k" : count.ToString();

    /// <summary>Saves the best frame rate for a reload or update in the same game.</summary>
    private void CarryBest()
    {
        if (!(frameRate.Best > 0f))
            return;
        try
        {
            config.CarriedBestFps = frameRate.Best;
            config.CarriedBestGame = GameRun;
            save();
        }
        catch (Exception e)
        {
            log.Warning(e, "Headroom couldn't keep the best frame rate for the next start.");
        }
    }

    public void Dispose()
    {
        warmUpStop.Cancel();
        framework.Update -= OnUpdate;
        clientState.Login -= OnLogin;
        clientState.Logout -= OnLogout;
        try
        {
            // Game memory is only written on the framework thread (Dalamud disposes plugins there anyway).
            if (framework.IsInFrameworkUpdateThread)
                hider.ShowAll();
            else
                framework.RunOnFrameworkThread(hider.ShowAll).Wait(TimeSpan.FromSeconds(2));
        }
        finally
        {
            CarryBest();
            weigher.Dispose();
            gpu.Dispose();
            monitor.Dispose();
            FlushPluginTimes(DateTime.UtcNow);
            sessionLog.Write("stop", new { });
            sessionLog.Dispose();
        }
    }
}
