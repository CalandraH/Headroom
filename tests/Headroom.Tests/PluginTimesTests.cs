using Headroom.Core;
using Headroom.Game;

namespace Headroom.Tests;

public class PluginTimesTests
{
    [Fact]
    public void Fresh_calls_are_the_frames_since_last_time_at_most_what_is_kept()
    {
        Assert.Equal(60, PluginTimes.FreshCalls(1000, 1000, 60)); // full list: one in, one out per frame
        Assert.Equal(60, PluginTimes.FreshCalls(500, 440, 60)); // still filling up
        Assert.Equal(30, PluginTimes.FreshCalls(30, null, 60)); // new handler
        Assert.Equal(0, PluginTimes.FreshCalls(940, 1000, 60)); // no longer called: Dalamud drops one per frame
        Assert.Equal(0, PluginTimes.FreshCalls(20, 1000, 60)); // Reset in /xlstats: that second doesn't count
        Assert.Equal(0, PluginTimes.FreshCalls(1000, 1000, 0));
    }

    [Theory]
    [InlineData("OtherPlugin.Sync.SyncService::Tick", "OtherPlugin.Sync.SyncService::Tick")]
    [InlineData("Some.Plugin+<>c__DisplayClass12_0::<.ctor>b__0", "Some.Plugin+<>c__DisplayClass12_0::<.ctor>b__0")]
    [InlineData("frameworkThreadTaskScheduler", "frameworkThreadTaskScheduler")]
    [InlineData("Record { Name = Some One, World = Somewhere }::Run", "(unnamed)::Run")]
    [InlineData("Some One@World::Run", "(unnamed)::Run")]
    [InlineData("Plugin.Thing::Do it", "Plugin.Thing::(unnamed)")]
    public void Handler_names_keep_only_code_names(string key, string expected) =>
        Assert.Equal(expected, PluginTimes.CleanName(key));

    [Fact]
    public void A_minute_averages_per_frame_and_lists_the_most_expensive_first()
    {
        var times = new PluginTimes();
        for (var second = 0; second < 60; second++)
        {
            times.Framework.Add("Cheap::Tick", 0.05 * 50, 50, 0.1);
            times.Framework.Add("Heavy::Tick", second == 30 ? 10.0 * 50 : 1.0 * 50, 50, second == 30 ? 40 : 2);
            times.Framework.Second(50);
        }
        Assert.False(times.IsEmpty);

        var summary = times.Take();
        Assert.Null(summary.Draw);
        var framework = summary.Framework!;
        Assert.Equal(60, framework.Seconds);
        Assert.Equal(20.0, framework.FrameMs);
        Assert.Equal(2, framework.Count);
        Assert.Equal("Heavy::Tick", framework.Top[0].Name);
        Assert.Equal(1.15, framework.Top[0].Ms); // (59 * 1 + 10) / 60
        Assert.Equal(10.0, framework.Top[0].Peak);
        Assert.Equal(40.0, framework.Top[0].Longest);
        Assert.Equal(1.2, framework.MsPerFrame);
        Assert.Equal(0, framework.Rest);
        Assert.True(times.IsEmpty);
    }

    [Fact]
    public void A_plugin_that_drew_only_part_of_the_time_counts_per_frame_of_the_whole_minute()
    {
        var times = new PluginTimes();
        for (var second = 0; second < 10; second++)
        {
            if (second < 5)
                times.Draw.Add("Some Window", 2.0 * 60, 60);
            times.Draw.Second(60);
        }
        var draw = times.Take().Draw!;
        Assert.Equal(1.0, draw.Top[0].Ms);
        Assert.Equal(2.0, draw.Top[0].Peak);
        Assert.Null(draw.Top[0].Longest);
    }

    [Fact]
    public void A_late_look_counts_its_real_time()
    {
        var times = new PluginTimes();
        times.Framework.Add("Some::Tick", 600, 600);
        times.Framework.Second(600, 10); // ten seconds at 60 fps, after an error paused the tick
        var s = times.Take().Framework!;
        Assert.Equal(10, s.Seconds);
        Assert.Equal(16.67, s.FrameMs);
        Assert.Equal(1.0, s.Top[0].Ms);
    }

    [Fact]
    public void Only_the_most_expensive_are_named_the_rest_is_summed()
    {
        var times = new PluginTimes();
        for (var i = 0; i < PluginTimes.Listed + 5; i++)
            times.Draw.Add($"Plugin {i:00}", i + 1, 1);
        times.Draw.Second(1);
        var draw = times.Take().Draw!;
        Assert.Equal(PluginTimes.Listed, draw.Top.Count);
        Assert.Equal(PluginTimes.Listed + 5, draw.Count);
        Assert.Equal("Plugin 19", draw.Top[0].Name);
        Assert.Equal(1 + 2 + 3 + 4 + 5, draw.Rest);
    }

    [Fact]
    public void Seconds_without_tracking_write_nothing()
    {
        var times = new PluginTimes();
        times.Framework.Add("Ignored::Tick", double.NaN, 10);
        times.Framework.Add("Ignored::Tick", 1, 0);
        Assert.True(times.IsEmpty);
    }

    [Fact]
    public void Reads_the_names_of_the_dalamud_it_was_built_against()
    {
        var xl = new XlStats();
        Assert.Null(xl.FrameworkProblem);
        Assert.Null(xl.DrawProblem);
    }

    /// <summary>Against Dalamud's own Framework class, outside the game: only its static list, nothing else runs.</summary>
    [Fact]
    public void Reads_only_the_new_framework_times_and_only_while_tracking_is_on()
    {
        var dalamud = typeof(Dalamud.Plugin.IDalamudPluginInterface).Assembly;
        var framework = dalamud.GetType("Dalamud.Game.Framework")!;
        var enabled = framework.GetProperty("StatsEnabled")!;
        var history = (Dictionary<string, List<double>>)framework.GetProperty("StatsHistory")!.GetValue(null)!;
        var drawOn = dalamud.GetType("Dalamud.Interface.UiBuilder")!.GetProperty("DoStats", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        try
        {
            drawOn.SetValue(null, false);
            var xl = new XlStats();
            var times = new PluginTimes();
            history["Some.Plugin::Tick"] = Enumerable.Repeat(1.0, 100).ToList();

            xl.Sample(times, 60, 1);
            Assert.False(xl.FrameworkOn);
            Assert.True(times.IsEmpty);

            enabled.SetValue(null, true);
            xl.Sample(times, 60, 1); // the first look only sets the start
            Assert.True(xl.FrameworkOn);
            Assert.False(xl.DrawOn);
            Assert.True(times.IsEmpty);

            history["Some.Plugin::Tick"].AddRange(Enumerable.Repeat(2.0, 50));
            history["Other.Plugin::Update"] = [0.5, 0.5, 9.0];
            xl.Sample(times, 50, 1);
            var s = times.Take().Framework!;
            Assert.Equal(1, s.Seconds);
            Assert.Equal("Some.Plugin::Tick", s.Top[0].Name);
            Assert.Equal(2.0, s.Top[0].Ms); // only the 50 new ones
            Assert.Equal(9.0, s.Top[1].Longest);
        }
        finally
        {
            enabled.SetValue(null, false);
            history.Clear();
        }
    }
}
