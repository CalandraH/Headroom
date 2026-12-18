using System.Collections.Concurrent;
using System.Diagnostics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Headroom.Core;

namespace Headroom.Game;

/// <summary>
/// Finds out which mod files each visible player loads, through Penumbra's GetGameObjectResourcePaths (IPC
/// "Penumbra.GetGameObjectResourcePaths.V5"). Only replaced files count: their path on disk is a full path, vanilla
/// game files aren't. Texture sizes and model triangles are read in the background and cached by path.
/// One player is asked about every quarter second; each is asked again after a minute, or soon after Penumbra
/// redraws them (IPC event "Penumbra.GameObjectRedrawn"), because that's when their mods change.
/// Penumbra answers on the game's main thread, so a long answer is a long frame: at a party on 2026-12-11 and 12 some
/// took 30 to 120 ms, one 432 ms (8 s after arriving). Someone whose answer took <see cref="SlowAnswer"/> or longer is
/// asked again after a redraw, when their mods may have changed, or else only after <see cref="SlowRemeasure"/>.
/// </summary>
internal sealed class ModWeigher : IDisposable
{
    public static readonly TimeSpan AskGap = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan Remeasure = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan AfterRedraw = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan SlowAnswer = TimeSpan.FromMilliseconds(20);
    public static readonly TimeSpan SlowRemeasure = TimeSpan.FromMinutes(10);
    private const int CacheLimit = 50_000;

    private sealed class Entry
    {
        public IReadOnlyList<ModFile> Files = [];
        public bool Measured;
        public DateTime NextAsk;

        /// <summary>Penumbra took <see cref="SlowAnswer"/> or longer last time.</summary>
        public bool Slow;

        /// <summary>
        /// The file sizes being read for the latest answer. A newer answer replaces it, and an entry that goes takes it
        /// along, so a late result can't land on the wrong player.
        /// </summary>
        public Task<List<ModFile>>? Reading;
    }

    private readonly ICallGateSubscriber<ushort[], Dictionary<string, HashSet<string>>?[]> resourcePaths;
    private readonly ICallGateSubscriber<nint, int, object?> redrawn;
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ModFile> fileCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Object table slots Penumbra redrew since the last step (the event may come from any thread).</summary>
    private readonly HashSet<int> redrawnSlots = [];
    private readonly Lock redrawnLock = new();
    private bool subscribed;
    private DateTime nextAsk;

    public ModWeigher(IDalamudPluginInterface pluginInterface)
    {
        resourcePaths = pluginInterface.GetIpcSubscriber<ushort[], Dictionary<string, HashSet<string>>?[]>("Penumbra.GetGameObjectResourcePaths.V5");
        redrawn = pluginInterface.GetIpcSubscriber<nint, int, object?>("Penumbra.GameObjectRedrawn");
    }

    /// <summary>False after Penumbra didn't answer (not installed or not loaded); checked again later.</summary>
    public bool PenumbraAnswers { get; private set; } = true;

    public int MeasuredCount => entries.Values.Count(e => e.Measured);

    /// <summary>Players Penumbra answers slowly about; they're asked again after a redraw, else every 10 minutes.</summary>
    public int SlowCount => entries.Values.Count(e => e.Slow);

    /// <summary>The mod files of a player (by "Name@World"), or null if not measured yet.</summary>
    public IReadOnlyList<ModFile>? FilesOf(string key) => entries.TryGetValue(key, out var e) && e.Measured ? e.Files : null;

    /// <summary>
    /// Runs on the framework thread. <paramref name="visible"/>: players with a model at the last look (key, object
    /// index). <paramref name="present"/>: every player in the object table; others are forgotten.
    /// <paramref name="stillThere"/> checks the slot still holds that player, with a model, before Penumbra is asked.
    /// </summary>
    public void Step(DateTime now, IReadOnlyList<(string Key, ushort Index)> visible, IReadOnlySet<string> present,
        Func<int, string?> keyOfIndex, Func<ushort, string, bool> stillThere)
    {
        Subscribe(true);
        foreach (var e in entries.Values)
        {
            if (e.Reading is not { IsCompleted: true } reading)
                continue;
            e.Reading = null;
            if (reading.IsCompletedSuccessfully)
            {
                e.Files = reading.Result;
                e.Measured = true;
            }
            else
            {
                // Read the error so it isn't reported as unobserved; the player is simply asked again later.
                _ = reading.Exception;
            }
        }
        int[] redrawn;
        lock (redrawnLock)
        {
            redrawn = [.. redrawnSlots];
            redrawnSlots.Clear();
        }
        foreach (var slot in redrawn)
        {
            if (keyOfIndex(slot) is { } redrawnKey && entries.TryGetValue(redrawnKey, out var e))
                e.NextAsk = Min(e.NextAsk, now + AfterRedraw);
        }
        foreach (var gone in entries.Keys.Where(k => !present.Contains(k)).ToList())
            entries.Remove(gone);

        if (now < nextAsk)
            return;
        nextAsk = now + AskGap;

        (string Key, ushort Index, Entry Entry)? next = null;
        foreach (var (playerKey, index) in visible)
        {
            if (!entries.TryGetValue(playerKey, out var e))
                entries[playerKey] = e = new Entry { NextAsk = now };
            if (now >= e.NextAsk && (next == null || e.NextAsk < next.Value.Entry.NextAsk))
                next = (playerKey, index, e);
        }
        if (next is not { } pick)
            return;

        if (!stillThere(pick.Index, pick.Key))
        {
            pick.Entry.NextAsk = now + AfterRedraw;
            return;
        }
        pick.Entry.NextAsk = now + Remeasure;
        Dictionary<string, HashSet<string>>?[] answer;
        TimeSpan took;
        try
        {
            var asked = Stopwatch.GetTimestamp();
            answer = resourcePaths.InvokeFunc([pick.Index]);
            took = Stopwatch.GetElapsedTime(asked);
            PenumbraAnswers = true;
        }
        catch (Exception)
        {
            // Penumbra isn't there (or changed its API): try again later.
            PenumbraAnswers = false;
            pick.Entry.NextAsk = now + AfterFailure;
            nextAsk = now + AfterFailure;
            return;
        }
        // No answer (still loading, say): asked again in a minute as before, slow or not.
        if (answer.Length == 0 || answer[0] is not { } paths)
            return;
        // A redraw (OnRedrawn) brings a slow one up again sooner.
        pick.Entry.Slow = took >= SlowAnswer;
        if (pick.Entry.Slow)
            pick.Entry.NextAsk = now + SlowRemeasure;

        var files = paths.Keys
            .Where(p => Path.IsPathRooted(p) && IsCounted(p))
            .ToArray();
        pick.Entry.Reading = Task.Run(() =>
        {
            var list = new List<ModFile>(files.Length);
            foreach (var path in files)
                list.Add(fileCache.GetOrAdd(path, Weigh));
            if (fileCache.Count > CacheLimit)
                fileCache.Clear();
            return list;
        });
    }

    /// <summary>Forgets every measurement (new zone): file sizes are read again as needed.</summary>
    public void Clear()
    {
        entries.Clear();
        fileCache.Clear();
        lock (redrawnLock)
            redrawnSlots.Clear();
    }

    private static bool IsCounted(string path) =>
        path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".atex", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase);

    private static ModFile Weigh(string path)
    {
        if (path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
            return new ModFile(path, 0, ModelHeader.TrianglesOfFile(path));
        try
        {
            return new ModFile(path, new FileInfo(path).Length, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new ModFile(path, 0, 0);
        }
    }

    private void Subscribe(bool on)
    {
        if (on == subscribed)
            return;
        try
        {
            if (on)
                redrawn.Subscribe(OnRedrawn);
            else
                redrawn.Unsubscribe(OnRedrawn);
        }
        catch (Exception)
        {
            // Subscribing to a gate Penumbra hasn't registered yet still works; this only guards odd states.
        }
        subscribed = on;
    }

    private void OnRedrawn(nint address, int index)
    {
        lock (redrawnLock)
            redrawnSlots.Add(index);
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    public void Dispose() => Subscribe(false);
}
