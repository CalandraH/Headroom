namespace Headroom.Core;

/// <summary>
/// Adds up what Dalamud's /xlstats measures, a minute at a time, for the log: how much of each frame every
/// framework handler and every plugin's drawing takes. Fed once a second with what was new in that second.
/// </summary>
internal sealed class PluginTimes
{
    /// <summary>How many handlers and plugins one log line names, most expensive first.</summary>
    public const int Listed = 15;

    public TimeTotals Framework { get; } = new();
    public TimeTotals Draw { get; } = new();

    public bool IsEmpty => Framework.Seconds == 0 && Draw.Seconds == 0;

    /// <summary>The line for the log, then starts over.</summary>
    public Summary Take()
    {
        var summary = new Summary(
            Framework.Seconds == 0 ? null : Framework.Summarize(withLongest: true),
            Draw.Seconds == 0 ? null : Draw.Summarize(withLongest: false));
        Framework.Clear();
        Draw.Clear();
        return summary;
    }

    /// <summary>
    /// How many of a handler's latest times are new since the last second. Dalamud keeps the last 1000 per handler
    /// and adds one per frame; a list that got shorter belongs to a handler that's no longer called (Dalamud drops
    /// one old time per frame then) or was cleared with Reset, so nothing in it counts this time.
    /// </summary>
    public static int FreshCalls(int count, int? lastCount, int frames)
    {
        if (frames <= 0 || count <= 0)
            return 0;
        if (lastCount is { } last && count < last)
            return 0;
        return Math.Min(frames, count);
    }

    /// <summary>
    /// A handler's name as Dalamud builds it ("Type.Name::Method"), kept only if it looks like one. Anything else
    /// (Dalamud falls back to the object's own text when a method has no type) becomes "(unnamed)", so no stray
    /// text reaches the log.
    /// </summary>
    public static string CleanName(string key)
    {
        var cut = key.LastIndexOf("::", StringComparison.Ordinal);
        var owner = cut >= 0 ? key[..cut] : key;
        var method = cut >= 0 ? key[(cut + 2)..] : string.Empty;
        if (!LooksLikeCode(owner))
            owner = "(unnamed)";
        if (!LooksLikeCode(method))
            method = "(unnamed)";
        var name = cut >= 0 ? $"{owner}::{method}" : owner;
        return name.Length > 160 ? name[..160] : name;
    }

    private static bool LooksLikeCode(string text) =>
        text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '+' or '<' or '>' or '`' or '[' or ']' or ',' or '|' or '-');

    public sealed record Summary(SectionSummary? Framework, SectionSummary? Draw);

    /// <summary>
    /// <see cref="Seconds"/> counted, the average <see cref="FrameMs"/> in them, <see cref="MsPerFrame"/> all handlers
    /// or plugins together, <see cref="Count"/> of them, the most expensive in <see cref="Top"/> and the others
    /// together in <see cref="Rest"/> (per frame).
    /// </summary>
    public sealed record SectionSummary(int Seconds, double FrameMs, double MsPerFrame, int Count, IReadOnlyList<Row> Top, double Rest);

    /// <summary>
    /// <see cref="Ms"/>: per frame on average. <see cref="Peak"/>: the worst second, per call.
    /// <see cref="Longest"/>: the longest single call (framework handlers only).
    /// </summary>
    public sealed record Row(string Name, double Ms, double Peak, double? Longest);
}

/// <summary>Time per handler or plugin, summed over the seconds it was measured.</summary>
internal sealed class TimeTotals
{
    private readonly Dictionary<string, Totals> byName = new(StringComparer.Ordinal);

    /// <summary>Time counted, in seconds; a second can count with nothing in it.</summary>
    public double Seconds { get; private set; }

    public int Frames { get; private set; }

    /// <summary>One look counted: this many frames went by in this many seconds since the last one.</summary>
    public void Second(int frames, double seconds = 1)
    {
        if (frames <= 0 || !double.IsFinite(seconds) || seconds <= 0)
            return;
        Seconds += seconds;
        Frames += frames;
    }

    /// <summary>One second of one handler or plugin: all its time in that second, over how many calls.</summary>
    public void Add(string name, double ms, long calls, double? longest = null)
    {
        if (calls <= 0 || !double.IsFinite(ms) || ms < 0)
            return;
        if (!byName.TryGetValue(name, out var totals))
            byName[name] = totals = new Totals();
        totals.Ms += ms;
        totals.Peak = Math.Max(totals.Peak, ms / calls);
        if (longest is { } l && double.IsFinite(l))
            totals.Longest = Math.Max(totals.Longest ?? 0, l);
    }

    public void Clear()
    {
        byName.Clear();
        Seconds = 0;
        Frames = 0;
    }

    public PluginTimes.SectionSummary Summarize(bool withLongest)
    {
        var perFrame = Frames > 0 ? 1.0 / Frames : 0;
        var rows = byName
            .Select(e => new PluginTimes.Row(e.Key, e.Value.Ms * perFrame, e.Value.Peak, withLongest ? e.Value.Longest : null))
            .OrderByDescending(r => r.Ms)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .ToList();
        var top = rows.Take(PluginTimes.Listed)
            .Select(r => r with { Ms = Math.Round(r.Ms, 3), Peak = Math.Round(r.Peak, 3), Longest = r.Longest is { } l ? Math.Round(l, 2) : null })
            .ToList();
        return new PluginTimes.SectionSummary(
            (int)Math.Round(Seconds),
            Frames > 0 ? Math.Round(Seconds * 1000.0 / Frames, 2) : 0,
            Math.Round(rows.Sum(r => r.Ms), 3),
            rows.Count,
            top,
            Math.Round(rows.Skip(PluginTimes.Listed).Sum(r => r.Ms), 3));
    }

    private sealed class Totals
    {
        public double Ms;
        public double Peak;
        public double? Longest;
    }
}
