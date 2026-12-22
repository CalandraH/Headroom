using System.Buffers.Binary;
using Headroom.Core;
using Newtonsoft.Json;

namespace Headroom.Tests;

public class FrameRateTrackerTests
{
    [Fact]
    public void Ready_after_three_samples_and_averages_them()
    {
        var t = new FrameRateTracker();
        t.Add(60f);
        t.Add(30f);
        Assert.False(t.Ready);
        t.Add(30f);
        Assert.True(t.Ready);
        Assert.Equal(40f, t.Average, 3);
        t.Add(90f); // the oldest drops out
        Assert.Equal(50f, t.Average, 3);
    }

    [Fact]
    public void Best_keeps_the_highest_average_however_long_it_stays_busy()
    {
        var t = new FrameRateTracker();
        for (var i = 0; i < 3; i++)
            t.Add(60f);
        Assert.Equal(60f, t.Best, 3);
        for (var i = 0; i < 4 * 3600; i++)
            t.Add(20f);
        Assert.Equal(60f, t.Best, 3);
    }

    [Fact]
    public void Steady_is_the_ten_second_average()
    {
        var t = new FrameRateTracker();
        for (var i = 0; i < 9; i++)
            t.Add(40f);
        Assert.Null(t.Steady);
        t.Add(40f);
        Assert.Equal(40f, t.Steady!.Value, 3);
        for (var i = 0; i < 3; i++)
            t.Add(60f); // a glance at the sea
        Assert.Equal(60f, t.Average, 3);
        Assert.Equal(46f, t.Steady!.Value, 3);
        t.Clear();
        Assert.Null(t.Steady);
    }

    [Fact]
    public void Paused_samples_dont_count_for_the_best()
    {
        var t = new FrameRateTracker();
        for (var i = 0; i < 3; i++)
            t.Add(144f, countsForBest: false);
        Assert.Equal(0f, t.Best);
        Assert.True(t.Ready);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(0f)]
    [InlineData(-5f)]
    [InlineData(5000f)]
    public void Ignores_nonsense(float fps)
    {
        var t = new FrameRateTracker();
        for (var i = 0; i < 3; i++)
            t.Add(fps);
        Assert.False(t.Ready);
    }

    [Fact]
    public void Clear_keeps_the_best()
    {
        var t = new FrameRateTracker();
        for (var i = 0; i < 3; i++)
            t.Add(70f);
        t.Clear();
        Assert.False(t.Ready);
        Assert.Equal(70f, t.Best, 3);
    }

    [Theory]
    [InlineData(45f, 0f, 45f)]
    [InlineData(45f, 100f, 45f)]
    [InlineData(45f, 40f, 36f)]
    [InlineData(60f, 60f, 54f)]
    public void Target_is_never_above_90_percent_of_the_best(float level, float best, float expected) =>
        Assert.Equal(expected, FrameRateTracker.Target(level, best), 3);

    /// <summary>The venue on 2026-12-08: an update in the crowd made the best start at 41, and the target fell to 37.</summary>
    [Fact]
    public void A_kept_best_survives_a_reload_in_the_crowd()
    {
        var t = new FrameRateTracker();
        t.RestoreBest(60f);
        for (var i = 0; i < 5; i++)
            t.Add(41f);
        Assert.Equal(60f, t.Best, 3);
        Assert.Equal(45f, FrameRateTracker.Target(45f, t.Best), 3);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(1000f)]
    public void A_nonsense_kept_best_is_ignored(float best)
    {
        var t = new FrameRateTracker();
        t.RestoreBest(best);
        Assert.Equal(0f, t.Best);
    }

    [Fact]
    public void A_kept_best_lower_than_now_changes_nothing()
    {
        var t = new FrameRateTracker();
        for (var i = 0; i < 3; i++)
            t.Add(70f);
        t.RestoreBest(50f);
        Assert.Equal(70f, t.Best, 3);
    }
}

public class FrameRateSourceTests
{
    [Theory]
    // In front it always counts, unless minimized or slowed down for being away.
    [InlineData(true, true, false, false, true)]
    [InlineData(true, false, false, false, true)]
    [InlineData(true, false, false, true, false)]
    // Behind another window only if the game doesn't slow down there (12-08: 33 to 36 fps, as in front).
    [InlineData(false, false, false, false, true)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    public void Counts_when_the_frame_rate_is_the_one_you_see(bool active, bool limitedInBackground, bool minimized, bool afkLimited, bool counts)
    {
        Assert.Equal(counts, FrameRateSource.Counts(active, limitedInBackground, minimized, afkLimited));
        Assert.Equal(counts, FrameRateSource.NotCounted(active, limitedInBackground, minimized, afkLimited) == null);
    }
}

public class ModelHeaderTests
{
    private static byte[] Header(uint version, uint indexBytesLod0)
    {
        var bytes = new byte[ModelHeader.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, version);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), indexBytesLod0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56), 999_999); // LOD 1 doesn't count
        return bytes;
    }

    [Fact]
    public void Three_16_bit_indices_make_a_triangle() =>
        Assert.Equal(100_000, ModelHeader.Triangles(Header(0x01000005, 600_000)));

    [Fact]
    public void Not_a_model_file() => Assert.Equal(0, ModelHeader.Triangles(Header(0x44445358, 600_000)));

    [Fact]
    public void Too_short() => Assert.Equal(0, ModelHeader.Triangles(new byte[10]));

    [Fact]
    public void Reads_a_file_on_disk()
    {
        var path = Path.Combine(Path.GetTempPath(), $"headroom-test-{Guid.NewGuid():N}.mdl");
        try
        {
            File.WriteAllBytes(path, Header(0x01000006, 60));
            Assert.Equal(10, ModelHeader.TrianglesOfFile(path));
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Equal(0, ModelHeader.TrianglesOfFile(path)); // gone: no exception
    }
}

public class ModFilesTests
{
    private static IReadOnlyList<ModFile> Files(params (string Path, long Bytes)[] files) =>
        files.Select(f => new ModFile(f.Path, f.Bytes, 0)).ToList();

    [Fact]
    public void Shared_textures_free_nothing()
    {
        var visible = new Dictionary<string, IReadOnlyList<ModFile>>
        {
            ["A"] = Files(("C:/mods/dress.tex", 100), ("C:/mods/hair_a.tex", 30)),
            ["B"] = Files(("C:/mods/DRESS.tex", 100), ("C:/mods/hair_b.tex", 20)),
            ["C"] = Files(("C:/mods/shoes.tex", 5), ("C:/mods/shoes.tex", 5)),
        };
        var freeable = ModFiles.Freeable(visible);
        Assert.Equal(30, freeable["A"]);
        Assert.Equal(20, freeable["B"]);
        Assert.Equal(5, freeable["C"]); // listed twice, counted once
    }

    [Fact]
    public void Showing_adds_only_what_nobody_visible_loads()
    {
        var loaded = ModFiles.Loaded([Files(("C:/mods/dress.tex", 100))]);
        var hidden = Files(("C:/mods/Dress.tex", 100), ("C:/mods/cape.tex", 40));
        Assert.Equal(40, ModFiles.Added(hidden, loaded));
    }

    [Fact]
    public void Triangles_count_per_player()
    {
        var files = new List<ModFile> { new("C:/m/body.mdl", 0, 50_000), new("C:/m/BODY.mdl", 0, 50_000), new("C:/m/top.mdl", 0, 20_000) };
        Assert.Equal(70_000, ModFiles.Triangles(files));
    }

    [Fact]
    public void Median_and_fallback()
    {
        Assert.Equal(7, ModFiles.Median([], 7));
        Assert.Equal(5, ModFiles.Median([9, 1, 5], 0));
        Assert.Equal(9, ModFiles.Median([9, 1, 5, 12], 0));
    }
}

public class LevelTests
{
    [Fact]
    public void Unknown_ids_give_the_default() => Assert.Equal(Level.DefaultId, Level.Resolve("turbo", 0, 0).Id);

    [Fact]
    public void The_default_is_mild()
    {
        var level = Level.Resolve(Level.DefaultId, 0, 0);
        Assert.Equal("mild", level.Id);
        Assert.Equal(30f, level.TargetFps);
        Assert.Equal(0.96f, level.MemoryLimit, 3);
    }

    [Theory]
    [InlineData("gentle", "mild")]      // the ids before 0.4.8
    [InlineData("balanced", "medium")]
    [InlineData("smooth", "strong")]
    [InlineData("mild", "mild")]
    [InlineData("medium", "medium")]
    [InlineData("strong", "strong")]
    [InlineData("custom", "custom")]
    [InlineData("whatever", "mild")]
    [InlineData(null, "mild")]
    public void Saved_level_ids_are_cleaned(string? saved, string expected) => Assert.Equal(expected, Configuration.CleanLevel(saved));

    [Fact]
    public void Presets_get_stricter()
    {
        var p = Level.Presets;
        Assert.True(p[0].TargetFps < p[1].TargetFps && p[1].TargetFps < p[2].TargetFps);
        Assert.True(p[0].MemoryLimit > p[1].MemoryLimit && p[1].MemoryLimit > p[2].MemoryLimit);
    }

    [Theory]
    [InlineData(5f, 0.1f, Level.MinFps, Level.MinMemory)]
    [InlineData(500f, 2f, Level.MaxFps, Level.MaxMemory)]
    [InlineData(float.NaN, float.PositiveInfinity, 45f, 0.93f)]
    [InlineData(72f, 0.8f, 72f, 0.8f)]
    public void Custom_values_are_clamped(float fps, float memory, float expectedFps, float expectedMemory)
    {
        var level = Level.Resolve(Level.CustomId, fps, memory);
        Assert.Equal(expectedFps, level.TargetFps, 3);
        Assert.Equal(expectedMemory, level.MemoryLimit, 3);
    }
}

public class ConfigurationTests
{
    [Fact]
    public void Clean_fixes_odd_values()
    {
        var c = new Configuration
        {
            Level = "nonsense",
            NearRadius = float.NaN,
            CustomTargetFps = 1000f,
            CustomMemoryLimit = -1f,
            AlwaysShow = [" Cala Ndra@Phoenix ", "cala ndra@phoenix", "", "   "],
        };
        c.Clean();
        Assert.Equal(Level.DefaultId, c.Level);
        Assert.Equal(10f, c.NearRadius);
        Assert.Equal(Level.MaxFps, c.CustomTargetFps);
        Assert.Equal(Level.MinMemory, c.CustomMemoryLimit);
        Assert.Equal(["Cala Ndra@Phoenix"], c.AlwaysShow);
    }

    [Fact]
    public void Only_a_new_install_shows_the_first_steps()
    {
        // A file from before 0.4.9 has no entry for it, so it loads with the property's default.
        Assert.False(new Configuration().ShowFirstSteps);
        var fresh = Configuration.NewInstall();
        Assert.True(fresh.ShowFirstSteps);
        Assert.Equal("mild", fresh.Level);
        Assert.True(fresh.Enabled);
    }

    [Fact]
    public void Defaults()
    {
        var c = new Configuration();
        Assert.True(c.Enabled);
        Assert.Equal(Level.DefaultId, c.CurrentLevel.Id);
        Assert.True(c.KeepFriends && c.KeepFreeCompany && c.KeepAlliance);
        Assert.False(c.HideNames);
        Assert.True(c.KeepTargetingMe && c.KeepPerformers && c.KeepMateriaIcon && c.ContextMenu);
        Assert.Equal(0f, c.AroundRadius);
        Assert.True(c.AroundFriends && c.AroundParty);
        Assert.False(c.AroundFreeCompany || c.AroundAlwaysShow || c.AroundTarget);
        Assert.False(c.ServerInfoAlways || c.ServerInfoLeftClickToggles);
        Assert.Equal(Priority.Balanced, c.Priority);
        Assert.Equal(OutOfViewMode.First, c.OutOfView);
        Assert.True(c.ReturnOutOfView);
        Assert.Equal(20, c.ReturnWaitSeconds);
        Assert.Empty(c.Places);
        Assert.Null(c.Elsewhere);
        Assert.Null(c.ActivePlace);
        Assert.False(c.WriteLog || c.LogPluginTimes);
    }

    [Fact]
    public void A_saved_log_setting_stays_and_plugin_times_start_off()
    {
        // A settings file from 0.4.6: the log was on by default then and saved as on; plugin times didn't exist yet.
        var loaded = JsonConvert.DeserializeObject<Configuration>("{\"Version\":1,\"WriteLog\":true}")!;
        loaded.Clean();
        Assert.True(loaded.WriteLog);
        Assert.False(loaded.LogPluginTimes);
        Assert.False(JsonConvert.DeserializeObject<Configuration>("{\"Version\":1}")!.WriteLog);
    }

    [Theory]
    [InlineData(float.NaN, 0f)]
    [InlineData(-3f, 0f)]
    [InlineData(500f, AroundRule.MaxRadius)]
    [InlineData(5f, 5f)]
    public void Clean_clamps_the_around_radius(float radius, float expected)
    {
        var c = new Configuration { AroundRadius = radius };
        c.Clean();
        Assert.Equal(expected, c.AroundRadius);
    }

    [Fact]
    public void Clean_tidies_bare_names_and_worlds()
    {
        var c = new Configuration { AlwaysShow = ["  Dj   Name  ", "dj name", "Some One @ Phoenix", "Some One@", "@Phoenix"] };
        c.Clean();
        Assert.Equal(["Dj Name", "Some One@Phoenix", "Some One"], c.AlwaysShow);
    }
}
