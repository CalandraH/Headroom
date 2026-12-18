using System.Collections;
using System.Diagnostics;
using System.Reflection;
using Dalamud.Plugin;
using Headroom.Core;

namespace Headroom.Game;

/// <summary>
/// Reads what Dalamud's /xlstats measures, but only while you have it switched on there ("Enable Framework Update
/// Tracking", "Enable Draw Time Tracking"), and only reads: it never switches anything on or off. Dalamud has no API
/// for this, so it goes by Dalamud's internal names, checked against 15.0.4.2; if an update renames them, this part
/// just stays off and says so. Runs on the framework thread, where Dalamud fills these numbers too.
/// </summary>
internal sealed class XlStats
{
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    // Framework times: Framework.StatsEnabled and Framework.StatsHistory (handler name to its last 1000 times in ms).
    private readonly PropertyInfo? frameworkOn;
    private readonly PropertyInfo? frameworkHistory;

    // Draw times: UiBuilder.DoStats, the plugins from Service<PluginManager>, and per plugin
    // LocalPlugin.DalamudInterface.LocalUiBuilder with its FrameCount and PluginDrawStatistics.AverageDrawTime
    // (Stopwatch ticks, over its last 100 draws).
    private readonly PropertyInfo? drawOn;
    private readonly MethodInfo? pluginManager;
    private readonly PropertyInfo? installed;
    private readonly PropertyInfo? state;
    private readonly PropertyInfo? name;
    private readonly PropertyInfo? internalName;
    private readonly PropertyInfo? dalamudInterface;
    private readonly PropertyInfo? localUiBuilder;
    private readonly PropertyInfo? frameCount;
    private readonly PropertyInfo? drawStatistics;
    private readonly PropertyInfo? averageDrawTime;

    private readonly Dictionary<string, int> lastCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ulong> lastDraws = new(StringComparer.Ordinal);
    private bool frameworkWasOn;
    private bool drawWasOn;
    private bool frameworkBroken;
    private bool drawBroken;

    public XlStats()
    {
        var dalamud = typeof(IDalamudPluginInterface).Assembly;
        var framework = dalamud.GetType("Dalamud.Game.Framework");
        frameworkOn = framework?.GetProperty("StatsEnabled", Static);
        frameworkHistory = framework?.GetProperty("StatsHistory", Static);
        if (frameworkOn?.PropertyType != typeof(bool) || frameworkHistory?.PropertyType != typeof(Dictionary<string, List<double>>))
        {
            frameworkBroken = true;
            FrameworkProblem = "this Dalamud keeps them differently";
        }

        var uiBuilder = dalamud.GetType("Dalamud.Interface.UiBuilder");
        var managerType = dalamud.GetType("Dalamud.Plugin.Internal.PluginManager");
        var pluginType = dalamud.GetType("Dalamud.Plugin.Internal.Types.LocalPlugin");
        var interfaceType = dalamud.GetType("Dalamud.Plugin.DalamudPluginInterface");
        var statisticsType = dalamud.GetType("Dalamud.Interface.PluginDrawStatistics");
        drawOn = uiBuilder?.GetProperty("DoStats", Static);
        // GetAsync, not Get: Get waits until the service is up, and this runs on the framework thread.
        pluginManager = managerType == null ? null : dalamud.GetType("Dalamud.Service`1")?.MakeGenericType(managerType).GetMethod("GetAsync", Static, Type.EmptyTypes);
        installed = managerType?.GetProperty("InstalledPlugins", Instance);
        state = pluginType?.GetProperty("State", Instance);
        name = pluginType?.GetProperty("Name", Instance);
        internalName = pluginType?.GetProperty("InternalName", Instance);
        dalamudInterface = pluginType?.GetProperty("DalamudInterface", Instance);
        localUiBuilder = interfaceType?.GetProperty("LocalUiBuilder", Instance);
        frameCount = uiBuilder?.GetProperty("FrameCount", Instance);
        drawStatistics = uiBuilder?.GetProperty("PluginDrawStatistics", Instance);
        averageDrawTime = statisticsType?.GetProperty("AverageDrawTime", Instance);
        if (drawOn?.PropertyType != typeof(bool) || pluginManager == null || installed == null || state == null || name == null
            || internalName == null || dalamudInterface == null || localUiBuilder == null || frameCount?.PropertyType != typeof(ulong)
            || drawStatistics == null || averageDrawTime?.PropertyType != typeof(long))
        {
            drawBroken = true;
            DrawProblem = "this Dalamud keeps them differently";
        }
    }

    /// <summary>Framework Update Tracking was on at the last look.</summary>
    public bool FrameworkOn { get; private set; }

    /// <summary>Draw Time Tracking was on at the last look.</summary>
    public bool DrawOn { get; private set; }

    /// <summary>Why framework times can't be read, or null.</summary>
    public string? FrameworkProblem { get; private set; }

    /// <summary>Why draw times can't be read, or null.</summary>
    public string? DrawProblem { get; private set; }

    /// <summary>
    /// Once a second: adds what's new since the last call. <paramref name="frames"/> framework ticks went by since
    /// then, in <paramref name="seconds"/>. A look right after switching tracking on only sets the starting point.
    /// </summary>
    public void Sample(PluginTimes into, int frames, double seconds)
    {
        if (!frameworkBroken)
            Guard(() => SampleFramework(into, frames, seconds), framework: true);
        if (!drawBroken)
            Guard(() => SampleDraw(into, frames, seconds), framework: false);
    }

    private void Guard(Action read, bool framework)
    {
        try
        {
            read();
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            // The list changed under us (Reset in /xlstats): this second just doesn't count.
            if (framework)
                frameworkWasOn = false;
            else
                drawWasOn = false;
        }
        catch (Exception e)
        {
            if (framework)
            {
                frameworkBroken = true;
                FrameworkOn = false;
                FrameworkProblem = e.Message;
            }
            else
            {
                drawBroken = true;
                DrawOn = false;
                DrawProblem = e.Message;
            }
        }
    }

    private void SampleFramework(PluginTimes into, int frames, double seconds)
    {
        FrameworkOn = (bool)frameworkOn!.GetValue(null)!;
        if (!FrameworkOn)
        {
            frameworkWasOn = false;
            lastCounts.Clear();
            return;
        }
        var history = (Dictionary<string, List<double>>)frameworkHistory!.GetValue(null)!;
        var counts = new Dictionary<string, int>(history.Count, StringComparer.Ordinal);
        var found = new List<(string Name, double Ms, int Calls, double Longest)>();
        foreach (var (key, times) in history)
        {
            var count = times.Count;
            counts[key] = count;
            if (!frameworkWasOn)
                continue;
            var fresh = PluginTimes.FreshCalls(count, lastCounts.TryGetValue(key, out var last) ? last : null, frames);
            if (fresh == 0)
                continue;
            double sum = 0, longest = 0;
            for (var i = count - fresh; i < count; i++)
            {
                sum += times[i];
                longest = Math.Max(longest, times[i]);
            }
            found.Add((key, sum, fresh, longest));
        }
        // Only a second read in full counts.
        foreach (var (key, ms, calls, longest) in found)
            into.Framework.Add(PluginTimes.CleanName(key), ms, calls, longest);
        if (frameworkWasOn)
            into.Framework.Second(frames, seconds);
        lastCounts.Clear();
        foreach (var (key, count) in counts)
            lastCounts[key] = count;
        frameworkWasOn = true;
    }

    private void SampleDraw(PluginTimes into, int frames, double seconds)
    {
        DrawOn = (bool)drawOn!.GetValue(null)!;
        if (!DrawOn)
        {
            drawWasOn = false;
            lastDraws.Clear();
            return;
        }
        if (pluginManager!.Invoke(null, null) is not Task { IsCompletedSuccessfully: true } ready)
            return;
        var manager = ready.GetType().GetProperty("Result")?.GetValue(ready);
        if (manager == null || installed!.GetValue(manager) is not IEnumerable plugins)
            return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plugin in plugins)
        {
            if (plugin == null || state!.GetValue(plugin)?.ToString() != "Loaded")
                continue;
            if (internalName!.GetValue(plugin) is not string id || dalamudInterface!.GetValue(plugin) is not { } pi
                || localUiBuilder!.GetValue(pi) is not { } ui || drawStatistics!.GetValue(ui) is not { } statistics)
                continue;
            var draws = (ulong)frameCount!.GetValue(ui)!;
            var average = (long)averageDrawTime!.GetValue(statistics)!;
            seen.Add(id);
            // A plugin only draws while its UI shows; a reloaded one counts from 0 again.
            if (drawWasOn && lastDraws.TryGetValue(id, out var last) && draws > last && average >= 0)
            {
                var drawn = (long)(draws - last);
                var ms = average * 1000.0 / Stopwatch.Frequency;
                into.Draw.Add(name!.GetValue(plugin) as string ?? id, ms * drawn, drawn);
            }
            lastDraws[id] = draws;
        }
        foreach (var gone in lastDraws.Keys.Where(k => !seen.Contains(k)).ToList())
            lastDraws.Remove(gone);
        if (drawWasOn)
            into.Draw.Second(frames, seconds);
        drawWasOn = true;
    }
}
