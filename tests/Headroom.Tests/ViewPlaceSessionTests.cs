using Headroom.Core;
using Newtonsoft.Json;

namespace Headroom.Tests;

public class ViewRulesTests
{
    private static readonly DateTime T0 = new(2026, 12, 8, 20, 0, 0, DateTimeKind.Utc);
    private static readonly Level Medium = Level.Resolve("medium", 0, 0); // 45 fps, 93% memory
    private const ulong Gb = 1UL << 30;

    private static readonly ViewRules First = new(OutOfViewMode.First, false, TimeSpan.Zero);
    private static readonly ViewRules Only = new(OutOfViewMode.Only, false, TimeSpan.Zero);
    private static readonly ViewRules BackUnseen = new(OutOfViewMode.Same, true, TimeSpan.FromSeconds(20));

    /// <param name="outFor">Seconds off the screen; null: on screen.</param>
    private static Candidate Player(uint id, float distance, double? outFor = null, long triangles = 100_000, bool hidden = false) => new()
    {
        Id = id,
        Name = $"P{id}",
        Distance = distance,
        Hidden = hidden,
        Drawn = !hidden,
        Measured = true,
        Triangles = triangles,
        Bytes = 200L << 20,
        InView = outFor == null,
        OutOfViewFor = TimeSpan.FromSeconds(outFor ?? 0),
    };

    private static Snapshot At(DateTime now, float fps, params Candidate[] players) =>
        new(now, fps, BestFps: 80f, MemoryUsage: 4 * Gb, MemoryBudget: 8 * Gb, players);

    // On screen at 40 y: 160k × 5 = 800k. Behind you at 25 y: 160k × 3.5 = 560k, twice that out of view = 1.12M.
    private static readonly Candidate FarOnScreen = Player(1, 40);
    private static readonly Candidate CloserBehind = Player(2, 25, outFor: 5);

    [Fact]
    public void Without_view_rules_the_far_one_goes() =>
        Assert.Equal(1u, Assert.Single(new Governor().Step(At(T0, 30f, FarOnScreen, CloserBehind), Medium).Steps).Id);

    [Fact]
    public void Out_of_view_goes_first_when_the_cost_is_close() =>
        Assert.Equal(2u, Assert.Single(new Governor().Step(At(T0, 30f, FarOnScreen, CloserBehind), Medium, view: First).Steps).Id);

    [Fact]
    public void A_much_costlier_player_on_screen_still_goes_first()
    {
        var heavy = Player(1, 40, triangles: 600_000); // 660k × 5 = 3.3M
        Assert.Equal(1u, Assert.Single(new Governor().Step(At(T0, 30f, heavy, CloserBehind), Medium, view: First).Steps).Id);
    }

    [Fact]
    public void A_quick_turn_of_the_camera_doesnt_count()
    {
        var justTurned = Player(2, 25, outFor: 1);
        Assert.Equal(1u, Assert.Single(new Governor().Step(At(T0, 30f, FarOnScreen, justTurned), Medium, view: First).Steps).Id);
    }

    [Fact]
    public void Not_while_the_graphics_card_is_the_limit()
    {
        var snapshot = At(T0, 30f, FarOnScreen, CloserBehind) with { GpuBusy = true };
        Assert.Equal(1u, Assert.Single(new Governor().Step(snapshot, Medium, view: First).Steps).Id);
    }

    [Fact]
    public void Only_mode_hides_only_players_out_of_view()
    {
        var heavy = Player(1, 40, triangles: 600_000);
        var light = Player(2, 25, outFor: 5, triangles: 0);
        Assert.Equal(2u, Assert.Single(new Governor().Step(At(T0, 30f, heavy, light), Medium, view: Only).Steps).Id);
    }

    [Fact]
    public void Only_mode_waits_with_everyone_on_screen_and_doesnt_give_up_on_memory()
    {
        var g = new Governor();
        Outcome outcome = null!;
        for (var i = 0; i < 80; i++)
        {
            var s = At(T0.AddSeconds(i), 75f, Player(1, 40), Player(2, 30)) with { MemoryUsage = (ulong)(7.5 * Gb) };
            outcome = g.Step(s, Medium, view: Only);
            Assert.Empty(outcome.Steps);
        }
        Assert.Contains("out of view", outcome.Status);
        Assert.Equal(default, g.MemoryIgnoredUntil);
    }

    [Fact]
    public void Returns_prefer_someone_out_of_view()
    {
        var g = new Governor();
        var cheapOnScreen = Player(1, 30, hidden: true, triangles: 0);
        var pricierBehind = Player(2, 30, outFor: 0.5, hidden: true, triangles: 300_000);
        g.Step(At(T0, 75f, cheapOnScreen, pricierBehind), Medium, view: BackUnseen);
        var back = Assert.Single(g.Step(At(T0 + Governor.FirstCalm, 75f, cheapOnScreen, pricierBehind), Medium, view: BackUnseen).Steps);
        Assert.False(back.Hide);
        Assert.Equal(2u, back.Id);
    }

    [Fact]
    public void Returns_wait_for_a_look_away_then_come_anyway()
    {
        var g = new Governor();
        var a = Player(1, 30, hidden: true, triangles: 0);
        var b = Player(2, 30, hidden: true, triangles: 300_000);
        g.Step(At(T0, 75f, a, b), Medium, view: BackUnseen);
        var due = T0 + Governor.FirstCalm;
        var waiting = g.Step(At(due, 75f, a, b), Medium, view: BackUnseen);
        Assert.Empty(waiting.Steps);
        Assert.Contains("look away", waiting.Status);
        Assert.Empty(g.Step(At(due.AddSeconds(19), 75f, a, b), Medium, view: BackUnseen).Steps);
        Assert.Equal(1u, Assert.Single(g.Step(At(due.AddSeconds(20), 75f, a, b), Medium, view: BackUnseen).Steps).Id);
    }

    [Fact]
    public void The_wait_starts_over_when_the_room_goes()
    {
        var g = new Governor();
        var a = Player(1, 30, hidden: true);
        g.Step(At(T0, 75f, a), Medium, view: BackUnseen);
        var due = T0 + Governor.FirstCalm;
        Assert.Empty(g.Step(At(due, 75f, a), Medium, view: BackUnseen).Steps);
        Assert.Empty(g.Step(At(due.AddSeconds(15), 40f, a), Medium, view: BackUnseen).Steps); // no room for a moment
        // Room again: the calm wait first, then a fresh 20 s for a look away.
        var again = due.AddSeconds(16);
        Assert.Empty(g.Step(At(again, 75f, a), Medium, view: BackUnseen).Steps);
        Assert.Empty(g.Step(At(again + Governor.FirstCalm, 75f, a), Medium, view: BackUnseen).Steps);
        Assert.Single(g.Step(At(again + Governor.FirstCalm + TimeSpan.FromSeconds(20), 75f, a), Medium, view: BackUnseen).Steps);
    }

    [Fact]
    public void Turning_the_camera_never_brings_anyone_back_by_itself()
    {
        // 48 fps: above the target (45) but under the room bar (51), so it holds. The hidden player keeps
        // swinging in and out of view; that alone must not bring them back.
        var g = new Governor();
        for (var i = 0; i < 60; i++)
        {
            var swinging = Player(1, 30, outFor: i % 2 == 0 ? 5 : null, hidden: true);
            Assert.Empty(g.Step(At(T0.AddSeconds(i), 48f, swinging), Medium, view: BackUnseen).Steps);
        }
    }

    [Theory]
    [InlineData(OutOfViewMode.First)]
    [InlineData(OutOfViewMode.Only)]
    public void Turning_the_camera_never_hides_anyone_by_itself(OutOfViewMode mode)
    {
        // Enough frame rate: someone settled out of view every other second still isn't hidden.
        var g = new Governor();
        var rules = new ViewRules(mode, true, TimeSpan.FromSeconds(20));
        for (var i = 0; i < 60; i++)
        {
            var swinging = Player(1, 30, outFor: i % 2 == 0 ? 5 : null);
            Assert.Empty(g.Step(At(T0.AddSeconds(i), 75f, swinging), Medium, view: rules).Steps);
        }
    }

    [Fact]
    public void The_wait_doesnt_run_while_nobody_fits_in_memory()
    {
        var g = new Governor();
        var a = Player(1, 30, hidden: true) with { Bytes = 600L << 20 };
        g.Step(At(T0, 75f, a), Medium, view: BackUnseen);
        var due = T0 + Governor.FirstCalm;
        Assert.Empty(g.Step(At(due, 75f, a), Medium, view: BackUnseen).Steps); // the wait starts
        // 85% used: still room (under 93 - 6), but their 600 MB would take it to 92%, past the 91% return line, so
        // nobody fits for a minute.
        for (var i = 3; i < 60; i++)
            Assert.Empty(g.Step(At(due.AddSeconds(i), 75f, a) with { MemoryUsage = (ulong)(0.85 * 8 * Gb) }, Medium, view: BackUnseen).Steps);
        // They fit again: the wait starts now instead of counting the minute before.
        Assert.Empty(g.Step(At(due.AddSeconds(60), 75f, a), Medium, view: BackUnseen).Steps);
        Assert.Single(g.Step(At(due.AddSeconds(80), 75f, a), Medium, view: BackUnseen).Steps);
    }
}

public class PlaceRulesTests
{
    [Fact]
    public void A_new_place_starts_as_a_copy_and_keeps_its_changes()
    {
        var c = new Configuration { Level = "medium", NearRadius = 10f };
        PlaceRules.Remember(c, "house:1", "Venue");
        Assert.Equal("house:1", c.ActivePlace);
        c.Level = "mild";
        c.AroundRadius = 5f;

        Assert.True(PlaceRules.Arrive(c, "zone:129"));
        Assert.Null(c.ActivePlace);
        Assert.Equal("medium", c.Level);
        Assert.Equal(0f, c.AroundRadius);

        Assert.True(PlaceRules.Arrive(c, "house:1"));
        Assert.Equal("mild", c.Level);
        Assert.Equal(5f, c.AroundRadius);
    }

    [Fact]
    public void Changes_elsewhere_stay_elsewhere()
    {
        var c = new Configuration { Level = "medium" };
        PlaceRules.Remember(c, "house:1", "Venue");
        PlaceRules.Arrive(c, "zone:129");
        c.Level = "strong";
        PlaceRules.Arrive(c, "house:1");
        Assert.Equal("medium", c.Level);
        PlaceRules.Arrive(c, "zone:132");
        Assert.Equal("strong", c.Level);
    }

    [Fact]
    public void Between_places_without_their_own_settings_nothing_changes()
    {
        var c = new Configuration { Level = "strong" };
        Assert.False(PlaceRules.Arrive(c, "zone:129"));
        Assert.False(PlaceRules.Arrive(c, "zone:132"));
        Assert.Equal("strong", c.Level);
        Assert.Null(c.Elsewhere);
    }

    [Fact]
    public void Survives_a_save_and_load_like_Dalamuds()
    {
        var c = new Configuration { Level = "medium" };
        PlaceRules.Remember(c, "house:1", "Venue");
        c.Level = "mild";
        PlaceRules.Arrive(c, "zone:129");
        PlaceRules.Arrive(c, "house:1"); // in use: the venue's Mild; everywhere else: Medium
        // Dalamud saves with type names and loads without them.
        var json = JsonConvert.SerializeObject(c, Formatting.Indented,
            new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Objects, TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple });
        var loaded = JsonConvert.DeserializeObject<Configuration>(json)!;
        loaded.Clean();

        Assert.Equal("house:1", loaded.ActivePlace);
        Assert.Equal("mild", loaded.Level);
        var place = Assert.Single(loaded.Places);
        Assert.Equal("Venue", place.Name);
        // Back at the place after the restart: nothing changes. Then elsewhere: Medium again, the venue keeps Mild.
        Assert.False(PlaceRules.Arrive(loaded, "house:1"));
        Assert.True(PlaceRules.Arrive(loaded, "zone:129"));
        Assert.Equal("medium", loaded.Level);
        Assert.Equal("mild", place.Settings.Level);
    }

    [Fact]
    public void A_file_from_before_the_first_steps_counts_as_set_up()
    {
        var loaded = JsonConvert.DeserializeObject<Configuration>("""{ "Version": 1, "Enabled": true, "Level": "medium" }""")!;
        loaded.Clean();
        Assert.False(loaded.ShowFirstSteps);
        Assert.Equal("medium", loaded.Level);

        var fresh = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(Configuration.NewInstall()))!;
        Assert.True(fresh.ShowFirstSteps);
    }

    [Fact]
    public void Dj_notes_survive_a_save_and_load_and_drop_with_their_entry()
    {
        var c = new Configuration { AlwaysShow = ["Dj Name@Phoenix", "Host"] };
        c.AlwaysShowNotes["Dj Name@Phoenix"] = "DJ";
        c.AlwaysShowNotes["Left@Phoenix"] = "DJ";
        var json = JsonConvert.SerializeObject(c, new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Objects });
        var loaded = JsonConvert.DeserializeObject<Configuration>(json)!;
        loaded.Clean();
        Assert.Equal("DJ", Assert.Single(loaded.AlwaysShowNotes).Value);
        Assert.Equal("DJ", loaded.AlwaysShowNotes["dj name@phoenix"]);
    }

    [Fact]
    public void A_change_during_the_loading_screen_stays_out_of_the_place_you_left()
    {
        var c = new Configuration();
        PlaceRules.Remember(c, "house:1", "Venue");
        Assert.True(PlaceRules.Leave(c));
        c.Enabled = false; // switched off while the next place isn't known yet
        Assert.False(PlaceRules.Arrive(c, "zone:129"));
        Assert.False(c.Enabled);
        PlaceRules.Arrive(c, "house:1");
        Assert.True(c.Enabled);
    }

    [Fact]
    public void Leaving_and_coming_back_keeps_the_place()
    {
        var c = new Configuration { Level = "medium" };
        PlaceRules.Remember(c, "house:1", "Venue");
        c.Level = "mild";
        PlaceRules.Leave(c);
        Assert.Equal("medium", c.Level);
        Assert.False(PlaceRules.Leave(c));
        Assert.True(PlaceRules.Arrive(c, "house:1"));
        Assert.Equal("mild", c.Level);
    }

    [Fact]
    public void Forgetting_where_you_are_brings_back_your_other_settings()
    {
        var c = new Configuration { Level = "medium" };
        PlaceRules.Remember(c, "house:1", "Venue");
        c.Level = "mild";
        c.Enabled = false;
        PlaceRules.Forget(c, "house:1");
        Assert.Empty(c.Places);
        Assert.Null(c.ActivePlace);
        Assert.Equal("medium", c.Level);
        Assert.True(c.Enabled);
    }

    [Fact]
    public void Forgetting_another_place_leaves_the_settings_in_use()
    {
        var c = new Configuration();
        PlaceRules.Remember(c, "house:1", "Venue");
        PlaceRules.Arrive(c, "zone:129");
        c.Level = "strong";
        PlaceRules.Forget(c, "house:1");
        Assert.Equal("strong", c.Level);
        Assert.Null(c.ActivePlace);
    }

    [Fact]
    public void Clean_drops_a_missing_place_in_use_and_brings_back_the_others()
    {
        var c = new Configuration
        {
            Level = "mild",
            ActivePlace = "house:9",
            Elsewhere = new PlaceSettings { Level = "strong", Enabled = true },
            Enabled = false,
        };
        c.Clean();
        Assert.Null(c.ActivePlace);
        Assert.Equal("strong", c.Level);
        Assert.True(c.Enabled);
    }

    [Fact]
    public void Clean_fixes_places()
    {
        var c = new Configuration
        {
            Places =
            [
                new Place { Key = "house:1", Name = "", Settings = new PlaceSettings { NearRadius = 999f, Level = "turbo", MaxHidden = -4, Priority = (Priority)9 } },
                new Place { Key = "house:1", Name = "Twice", Settings = new PlaceSettings() },
                new Place { Key = " ", Name = "No key", Settings = new PlaceSettings() },
                new Place { Key = "zone:129", Name = "No settings", Settings = null! },
            ],
        };
        c.Clean();
        var place = Assert.Single(c.Places);
        Assert.Equal("house:1", place.Name);
        Assert.Equal(Configuration.MaxNear, place.Settings.NearRadius);
        Assert.Equal(Level.DefaultId, place.Settings.Level);
        Assert.Equal(0, place.Settings.MaxHidden);
        Assert.Equal(Priority.Balanced, place.Settings.Priority);
    }

    [Fact]
    public void The_priority_is_a_places_own_and_older_files_get_balanced()
    {
        var c = JsonConvert.DeserializeObject<Configuration>("""{ "Places": [ { "Key": "house:1", "Name": "Venue", "Settings": { "Level": "medium" } } ] }""")!;
        c.Clean();
        Assert.Equal(Priority.Balanced, c.Priority);
        Assert.Equal(Priority.Balanced, Assert.Single(c.Places).Settings.Priority);
        PlaceRules.Arrive(c, "house:1");
        c.Priority = Priority.People;
        PlaceRules.Arrive(c, "zone:129");
        Assert.Equal(Priority.Balanced, c.Priority);
        PlaceRules.Arrive(c, "house:1");
        Assert.Equal(Priority.People, c.Priority);
        c.Priority = (Priority)(-1);
        c.Clean();
        Assert.Equal(Priority.Balanced, c.Priority);
    }
}

public class SessionStatsTests
{
    private static readonly DateTime T0 = new(2026, 12, 8, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Adds_up_per_place_and_counts_the_target_only_while_at_work()
    {
        var s = new SessionStats(T0);
        s.Second("house:1", "Venue", 20f, 30f, 60, 8, true, [Keep.Near, Keep.Near, Keep.Friend]);
        s.Second("house:1", "Venue", 40f, 30f, 50, 6, true, [Keep.Near]);
        s.Second("house:1", "Venue", 10f, 30f, 40, 0, false, [Keep.Friend]); // off: no target, no rules
        s.Second("zone:129", "Limsa", null, 45f, 70, 3, true, []);

        var venue = s.Rows[0];
        Assert.Equal("Venue", venue.Name);
        Assert.Equal(3, venue.Seconds);
        Assert.Equal(70.0 / 3, venue.Fps!.Value, 3);
        Assert.Equal(0.5, venue.BelowShare!.Value, 3);
        Assert.Equal(50, venue.Players, 3);
        Assert.Equal(8, venue.MostHidden);

        var limsa = s.Rows[1];
        Assert.Null(limsa.Fps);
        Assert.Null(limsa.BelowShare);

        // Three seconds at work: near three times, a friend once (the friend in the second that was off doesn't count).
        var kept = s.Kept;
        Assert.Equal(Keep.Near, kept[0].Keep);
        Assert.Equal(1.0, kept[0].Average, 3);
        Assert.Equal(Keep.Friend, kept[1].Keep);
        Assert.Equal(1.0 / 3, kept[1].Average, 3);
    }

    [Fact]
    public void Median_gain_counts_measured_frame_rate_hides_only()
    {
        var s = new SessionStats(T0);
        s.Checked(new CheckResult(1, Pressure.FrameRate, 30, 34, CheckVerdict.Helped));
        s.Checked(new CheckResult(2, Pressure.FrameRate, 30, 30.6, CheckVerdict.TooLittle));
        s.Checked(new CheckResult(3, Pressure.FrameRate, 30, 20, CheckVerdict.Disturbed));
        s.Checked(new CheckResult(4, Pressure.Memory, 9e9, 8e9, CheckVerdict.Helped));
        Assert.Equal(2.3, s.MedianGain!.Value, 3);
        Assert.Equal(2, s.Helped);
        Assert.Equal(1, s.TooLittle);
        Assert.Equal(1, s.Disturbed);
        Assert.Contains($"{2.3:+0.0} fps (median)", s.ChecksLine()); // the PC's own decimal sign
    }

    [Fact]
    public void Start_over_clears_everything()
    {
        var s = new SessionStats(T0);
        s.Second("zone:129", "Limsa", 50f, 45f, 70, 3, true, [Keep.Near]);
        s.Hid(true);
        s.Returned();
        s.Reset(T0.AddHours(1));
        Assert.Empty(s.Rows);
        Assert.Empty(s.Kept);
        Assert.Equal(0, s.Hides + s.MemoryHides + s.Returns);
        Assert.Equal(T0.AddHours(1), s.Since);
        Assert.Equal("Nobody hidden yet.", s.HidesLine());
    }

    [Theory]
    [InlineData(45, "45 s")]
    [InlineData(12 * 60 + 5, "12 min")]
    [InlineData(3 * 3600 + 12 * 60, "3 h 12 min")]
    public void Duration_reads_well(int seconds, string expected) => Assert.Equal(expected, SessionStats.Duration(TimeSpan.FromSeconds(seconds)));
}
