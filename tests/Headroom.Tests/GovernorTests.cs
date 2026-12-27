using Headroom.Core;

namespace Headroom.Tests;

public class GovernorTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 20, 0, 0, DateTimeKind.Utc);
    private static readonly Level Medium = Level.Resolve("medium", 0, 0); // 45 fps, 93% memory
    private const ulong Gb = 1UL << 30;

    private static Candidate Player(uint id, float distance, long triangles = 100_000, long bytes = 200L << 20,
        bool hidden = false, Keep keep = Keep.None, bool measured = true, DateTime? lastShown = null) => new()
    {
        Id = id,
        Name = $"P{id}",
        Distance = distance,
        Hidden = hidden,
        Drawn = !hidden,
        Keep = keep,
        Measured = measured,
        Triangles = triangles,
        Bytes = bytes,
        LastShown = lastShown ?? DateTime.MinValue,
    };

    private static Snapshot At(DateTime now, float? fps, params Candidate[] players) =>
        new(now, fps, BestFps: 80f, MemoryUsage: 4 * Gb, MemoryBudget: 8 * Gb, players);

    private static Snapshot WithMemory(Snapshot s, ulong usage, ulong budget = 8 * Gb) => s with { MemoryUsage = usage, MemoryBudget = budget };

    [Fact]
    public void Keeps_up_without_steps()
    {
        var g = new Governor();
        var outcome = g.Step(At(T0, 70f, Player(1, 30)), Medium);
        Assert.Empty(outcome.Steps);
        Assert.Contains("All fine", outcome.Status);
    }

    [Fact]
    public void Low_frame_rate_hides_the_costliest_far_player()
    {
        var g = new Governor();
        var near = Player(1, 12, triangles: 400_000);  // heavy but close: (460k) × 2.2 ≈ 1.0M
        var far = Player(2, 40, triangles: 150_000);   // (210k) × 5 = 1.05M
        var light = Player(3, 45, triangles: 0);       // (60k) × 5.5 = 0.33M
        var outcome = g.Step(At(T0, 30f, near, far, light), Medium);
        var step = Assert.Single(outcome.Steps);
        Assert.True(step.Hide);
        Assert.Equal(2u, step.Id);
        Assert.Equal("frame rate", step.Why);
    }

    [Fact]
    public void Hides_one_player_per_gap()
    {
        var g = new Governor();
        var a = Player(1, 40);
        var b = Player(2, 30);
        Assert.Single(g.Step(At(T0, 30f, a, b), Medium).Steps);
        var hiddenA = a with { Hidden = true, Drawn = false };
        Assert.Empty(g.Step(At(T0.AddSeconds(1), 30f, hiddenA, b), Medium).Steps);
        var third = g.Step(At(T0 + Governor.HideGapFrameRate, 30f, hiddenA, b), Medium);
        Assert.Equal(2u, Assert.Single(third.Steps).Id);
    }

    [Fact]
    public void Never_hides_kept_undrawn_or_recently_shown_players_for_frame_rate()
    {
        var g = new Governor();
        var kept = Player(1, 50, keep: Keep.Friend);
        var loading = Player(2, 50) with { Drawn = false };
        var justBack = Player(3, 50, lastShown: T0.AddSeconds(-10));
        var outcome = g.Step(At(T0, 20f, kept, loading, justBack), Medium);
        Assert.Empty(outcome.Steps);
        Assert.Contains("nobody is left to hide right now", outcome.Status);
    }

    [Fact]
    public void Memory_pressure_may_hide_a_recently_shown_player()
    {
        var g = new Governor();
        var justBack = Player(3, 50, lastShown: T0.AddSeconds(-10));
        Assert.Empty(g.Step(WithMemory(At(T0, 70f, justBack), (ulong)(7.5 * Gb)), Medium).Steps);
        var outcome = g.Step(WithMemory(At(T0 + Governor.MemoryPersist, 70f, justBack), (ulong)(7.5 * Gb)), Medium);
        var step = Assert.Single(outcome.Steps);
        Assert.True(step.Hide);
        Assert.Equal("graphics memory", step.Why);
    }

    [Fact]
    public void Memory_pressure_ranks_by_freeable_texture_bytes()
    {
        var g = new Governor();
        var sharedOutfit = Player(1, 40, bytes: 0);            // all their textures are worn by someone else too
        var uniqueOutfit = Player(2, 30, bytes: 900L << 20);
        g.Step(WithMemory(At(T0, 70f, sharedOutfit, uniqueOutfit), (ulong)(7.5 * Gb)), Medium);
        var outcome = g.Step(WithMemory(At(T0 + Governor.MemoryPersist, 70f, sharedOutfit, uniqueOutfit), (ulong)(7.5 * Gb)), Medium);
        Assert.Equal(2u, Assert.Single(outcome.Steps).Id);
    }

    [Fact]
    public void A_short_dip_of_the_memory_budget_hides_nobody()
    {
        // Windows lowers the budget for a moment: 9.5 of 11.1 GB is over the 87% limit, 9.5 of 15.4 GB isn't.
        var g = new Governor();
        var p = Player(1, 40);
        for (var i = 0; i < 14; i++)
            Assert.Empty(g.Step(WithMemory(At(T0.AddSeconds(i), 70f, p), (ulong)(9.5 * Gb), (ulong)(11.1 * Gb)), Medium).Steps);
        for (var i = 14; i < 40; i++)
            Assert.Empty(g.Step(WithMemory(At(T0.AddSeconds(i), 70f, p), (ulong)(9.5 * Gb), (ulong)(15.4 * Gb)), Medium).Steps);
    }

    [Fact]
    public void Returns_need_the_steady_ten_second_average_too()
    {
        // The camera turns to the sea: 60 fps for a moment, but the last 10 seconds averaged 48.
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        for (var i = 0; i < 30; i++)
            Assert.Empty(g.Step(At(T0.AddSeconds(i), 60f, a) with { SteadyFps = 48f }, Medium).Steps);
        // Once the steady average is above the bar too, the calm wait starts and they come back.
        var back = Enumerable.Range(30, 15).SelectMany(i => g.Step(At(T0.AddSeconds(i), 60f, a) with { SteadyFps = 58f }, Medium).Steps).ToList();
        Assert.Single(back);
    }

    [Fact]
    public void A_hidden_player_who_becomes_kept_is_shown_at_once()
    {
        var g = new Governor();
        var targeted = Player(1, 40, hidden: true, keep: Keep.Target);
        var outcome = g.Step(At(T0, 20f, targeted), Medium);
        var step = Assert.Single(outcome.Steps);
        Assert.False(step.Hide);
        Assert.Equal("your target", step.Why);
    }

    [Fact]
    public void Brings_players_back_only_after_the_calm_wait_and_one_at_a_time()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        var b = Player(2, 20, hidden: true);
        Assert.Empty(g.Step(At(T0, 75f, a, b), Medium).Steps);
        Assert.Empty(g.Step(At(T0.AddSeconds(5), 75f, a, b), Medium).Steps);
        var first = Assert.Single(g.Step(At(T0 + Governor.FirstCalm, 75f, a, b), Medium).Steps);
        Assert.False(first.Hide);
        Assert.Equal(2u, first.Id); // the cheaper, nearer one first
        var bBack = b with { Hidden = false, Drawn = true };
        Assert.Empty(g.Step(At(T0 + Governor.FirstCalm + TimeSpan.FromSeconds(2), 75f, a, bBack), Medium).Steps);
    }

    [Fact]
    public void No_return_without_a_clear_margin()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        // Target 45, room needs min(45 + 6, 80 - 2) = 51 fps.
        for (var i = 0; i < 30; i++)
            Assert.Empty(g.Step(At(T0.AddSeconds(i), 50f, a), Medium).Steps);
    }

    [Theory]
    [InlineData(30f, 60f, 36f)] // the target above the cap's bar: 6 fps over it
    [InlineData(45f, 60f, 51f)]
    [InlineData(54f, 60f, 58f)] // Strong at a 60 cap (target 90% of the best): 2 fps under the best
    [InlineData(45f, 0f, 51f)] // best not known yet
    [InlineData(9f, 10f, 9.5f)] // a best under 20 fps: halfway, never under the target
    public void Room_is_a_fixed_distance_in_fps(float target, float best, float bar) =>
        Assert.Equal(bar, Governor.RoomBar(target, best), 3);

    [Fact]
    public void Room_comes_at_the_bar_and_not_before()
    {
        // Target 45, best 80: the bar is 51. At 50.9 nobody comes back; at 51 the calm wait runs and someone returns.
        var below = new Governor();
        var a = Player(1, 40, hidden: true);
        for (var i = 0; i <= 20; i++)
            Assert.Empty(below.Step(At(T0.AddSeconds(i), 50.9f, a), Medium).Steps);
        var at = new Governor();
        var returned = Enumerable.Range(0, 21).Any(i => at.Step(At(T0.AddSeconds(i), 51f, a), Medium).Steps.Any(s => !s.Hide));
        Assert.True(returned);
    }

    [Fact]
    public void No_return_while_the_window_is_in_the_background()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        Outcome outcome = null!;
        for (var i = 0; i < 30; i++)
        {
            outcome = g.Step(At(T0.AddSeconds(i), null, a), Medium);
            Assert.Empty(outcome.Steps);
        }
        Assert.Contains("doesn't count", outcome.Status);
    }

    [Fact]
    public void A_return_that_wouldnt_fit_in_memory_is_skipped()
    {
        var g = new Governor();
        var heavy = Player(1, 10, triangles: 0, bytes: 5L << 29, hidden: true);
        var light = Player(2, 40, triangles: 500_000, bytes: 10L << 20, hidden: true);
        g.Step(WithMemory(At(T0, 75f, heavy, light), 5 * Gb), Medium);
        var step = Assert.Single(g.Step(WithMemory(At(T0 + Governor.FirstCalm, 75f, heavy, light), 5 * Gb), Medium).Steps);
        // 5 GB + 2.5 GB would pass the 91% return line of an 8 GB budget (93% limit, 2 points left); the light one fits.
        Assert.Equal(2u, step.Id);
    }

    [Fact]
    public void Hiding_right_after_a_return_doubles_the_calm_wait()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        var b = Player(2, 50);
        g.Step(At(T0, 75f, a, b), Medium);
        Assert.Single(g.Step(At(T0 + Governor.FirstCalm, 75f, a, b), Medium).Steps); // returned
        var aBack = a with { Hidden = false, Drawn = true, LastShown = T0 + Governor.FirstCalm };
        var hide = g.Step(At(T0 + Governor.FirstCalm + Governor.ReturnGrace, 30f, aBack, b), Medium);
        Assert.Equal(2u, Assert.Single(hide.Steps).Id);
        Assert.Equal(Governor.FirstCalm * 2, g.CalmWait);
        Assert.Equal(Flip.Counted, g.HideFlip);
    }

    [Fact]
    public void Hiding_after_a_return_doesnt_double_the_wait_when_people_arrived()
    {
        // In Limsa on 2026-12-09 arrivals right after returns doubled the wait three times, to 80 s.
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        var b = Player(2, 50);
        g.Step(At(T0, 75f, a, b), Medium);
        Assert.Single(g.Step(At(T0 + Governor.FirstCalm, 75f, a, b), Medium).Steps); // returned
        var aBack = a with { Hidden = false, Drawn = true, LastShown = T0 + Governor.FirstCalm };
        var newcomers = new[] { Player(3, 60), Player(4, 70) };
        var hide = g.Step(At(T0 + Governor.FirstCalm + TimeSpan.FromSeconds(8), 30f, [aBack, b, .. newcomers]), Medium);
        var hidden = Assert.Single(hide.Steps);
        Assert.True(hidden.Hide);
        Assert.Equal(Governor.FirstCalm, g.CalmWait);
        Assert.Equal(Flip.PeopleArrived, g.HideFlip);
        // The next hide in the same dip, with the newcomers gone again, doesn't double it either: one per return.
        var again = g.Step(At(T0 + Governor.FirstCalm + TimeSpan.FromSeconds(8) + Governor.HideGapFrameRate, 30f, aBack, b), Medium);
        Assert.Equal(2u, Assert.Single(again.Steps).Id);
        Assert.Equal(Governor.FirstCalm, g.CalmWait);
        Assert.Equal(Flip.None, g.HideFlip);
    }

    [Fact]
    public void Nobody_is_hidden_for_the_frame_rate_while_a_returned_player_loads_in()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        var b = Player(2, 50);
        g.Step(At(T0, 75f, a, b), Medium);
        var back = T0 + Governor.FirstCalm;
        Assert.Single(g.Step(At(back, 75f, a, b), Medium).Steps); // returned
        var aBack = a with { Hidden = false, Drawn = true, LastShown = back };
        // Their model loads and the frame rate dips: nobody is hidden for that.
        for (var i = 1; i < Governor.ReturnGrace.TotalSeconds; i++)
        {
            var loading = g.Step(At(back.AddSeconds(i), 30f, aBack, b), Medium);
            Assert.Empty(loading.Steps);
            Assert.Contains("loading in", loading.Status);
        }
        Assert.Equal(Governor.FirstCalm, g.CalmWait);
        // Still low after the grace: that's the real frame rate.
        Assert.Equal(2u, Assert.Single(g.Step(At(back + Governor.ReturnGrace, 30f, aBack, b), Medium).Steps).Id);
    }

    [Fact]
    public void A_player_shown_because_they_are_kept_gets_the_grace_too()
    {
        var g = new Governor();
        var targeted = Player(1, 40, hidden: true, keep: Keep.Target);
        var other = Player(2, 50);
        var outcome = g.Step(At(T0, 30f, targeted, other), Medium);
        var step = Assert.Single(outcome.Steps);
        Assert.False(step.Hide);
        Assert.Contains("loading in", outcome.Status);
        var shown = targeted with { Hidden = false, Drawn = true };
        Assert.Empty(g.Step(At(T0.AddSeconds(3), 30f, shown, other), Medium).Steps);
        Assert.Equal(2u, Assert.Single(g.Step(At(T0 + Governor.ReturnGrace, 30f, shown, other), Medium).Steps).Id);
    }

    [Fact]
    public void A_stream_of_kept_players_cant_hold_off_hiding_for_long()
    {
        // In a hub, hidden people walk up or mount every few seconds. Each would start the grace again; without a
        // gap nobody would be hidden for the frame rate at all.
        var g = new Governor();
        var hidden = Enumerable.Range(1, 8).Select(i => Player((uint)i, 40 + i, hidden: true)).ToList();
        var visible = Enumerable.Range(11, 10).Select(i => Player((uint)i, 30 + i)).ToList();
        var hiddenByUs = new HashSet<uint>();
        var shownSoFar = 0;
        var hides = 0;
        for (var t = 0; t <= 30; t++)
        {
            if (t % 4 == 0 && shownSoFar < hidden.Count)
                hidden[shownSoFar] = hidden[shownSoFar++] with { Keep = Keep.Near };
            var players = hidden.Concat(visible.Select(p => hiddenByUs.Contains(p.Id) ? p with { Hidden = true, Drawn = false } : p)).ToArray();
            // Each hide lifts the frame rate a little, so the checks say it helped and it keeps going.
            var outcome = g.Step(At(T0.AddSeconds(t), 20f + 2f * hiddenByUs.Count, players), Medium);
            foreach (var s in outcome.Steps)
            {
                if (s.Hide)
                {
                    hiddenByUs.Add(s.Id);
                    hides++;
                }
                else
                {
                    var i = hidden.FindIndex(p => p.Id == s.Id);
                    if (i >= 0)
                        hidden[i] = hidden[i] with { Hidden = false, Drawn = true };
                }
            }
        }
        Assert.True(hides >= 5, $"only {hides} hides in 30 s");
    }

    [Fact]
    public void Memory_hides_go_on_during_the_grace_at_their_own_pace()
    {
        var g = new Governor();
        var targeted = Player(1, 40, hidden: true);
        var visible = Enumerable.Range(2, 5).Select(i => Player((uint)i, 30 + i * 5)).ToList();
        var hiddenByUs = new HashSet<uint>();
        Snapshot Second(int t, Candidate first) => WithMemory(At(T0.AddSeconds(t), t < 0 ? 75f : 30f,
            visible.Select(p => hiddenByUs.Contains(p.Id) ? p with { Hidden = true, Drawn = false } : p).Prepend(first).ToArray()),
            (ulong)((7.8 - 0.1 * hiddenByUs.Count) * Gb));
        var hideTimes = new List<int>();
        for (var t = -15; t < Governor.ReturnGrace.TotalSeconds; t++)
        {
            // At 0 the hidden one becomes your target and comes back: the frame rate is low, but they're loading in.
            var first = t < 0 ? targeted : t == 0 ? targeted with { Keep = Keep.Target } : targeted with { Hidden = false, Drawn = true, Keep = Keep.Target };
            foreach (var s in g.Step(Second(t, first), Medium).Steps.Where(s => s.Hide))
            {
                Assert.Equal("graphics memory", s.Why);
                hiddenByUs.Add(s.Id);
                hideTimes.Add(t);
            }
        }
        // Memory has been over the limit since -15 (97.5 % of 8 GB): while the frame rate waits out the grace, memory
        // hides go on at their own 2 s gap, each freeing 100 MB.
        Assert.Equal([0, 2, 4], hideTimes);
    }

    [Fact]
    public void A_short_dip_doesnt_start_the_calm_wait_over()
    {
        // Seconds 4 and 5 dip under the 51 bar, but the last 10 seconds stay above it.
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        DateTime? returned = null;
        for (var i = 0; i <= 20 && returned == null; i++)
        {
            var fps = i is 4 or 5 ? 48f : 75f;
            if (g.Step(At(T0.AddSeconds(i), fps, a) with { SteadyFps = 70f }, Medium).Steps.Any(s => !s.Hide))
                returned = T0.AddSeconds(i);
        }
        Assert.Equal(T0 + Governor.FirstCalm, returned);
    }

    [Fact]
    public void A_steady_drop_starts_the_calm_wait_over()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        DateTime? returned = null;
        for (var i = 0; i <= 30 && returned == null; i++)
        {
            var steady = i == 5 ? 50f : 70f;
            if (g.Step(At(T0.AddSeconds(i), 75f, a) with { SteadyFps = steady }, Medium).Steps.Any(s => !s.Hide))
                returned = T0.AddSeconds(i);
        }
        Assert.Equal(T0.AddSeconds(6) + Governor.FirstCalm, returned);
    }

    [Fact]
    public void No_return_during_a_dip_even_after_the_calm_wait()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        for (var i = 0; i < Governor.FirstCalm.TotalSeconds; i++)
            g.Step(At(T0.AddSeconds(i), 75f, a), Medium);
        var dip = g.Step(At(T0 + Governor.FirstCalm, 48f, a) with { SteadyFps = 70f }, Medium);
        Assert.Empty(dip.Steps);
        Assert.Contains("once this dip passes", dip.Status);
        Assert.Single(g.Step(At(T0 + Governor.FirstCalm + TimeSpan.FromSeconds(1), 75f, a), Medium).Steps);
    }

    [Fact]
    public void The_status_counts_down_the_calm_wait()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        Assert.Contains("waiting 6 s before bringing someone back", g.Step(At(T0, 75f, a), Medium).Status);
        Assert.Contains("waiting 2 s before", g.Step(At(T0.AddSeconds(4), 75f, a), Medium).Status);
    }

    /// <summary>Runs the governor second by second and applies its steps, like the plugin does.</summary>
    private sealed class Sim(int players)
    {
        public readonly Governor Governor = new();
        public readonly HashSet<uint> Hidden = [];
        public readonly List<(DateTime When, Step Step)> Log = [];
        private readonly Dictionary<uint, DateTime> lastShown = [];
        private readonly List<Candidate> all = Enumerable.Range(1, players).Select(i => Player((uint)i, 20 + i * 5)).ToList();
        public DateTime Now = T0;
        public int MaxHidden;
        public Priority Priority = Priority.Balanced;

        /// <summary>Who must stay visible from now on (walked up, became your target).</summary>
        public readonly Dictionary<uint, Keep> Kept = [];

        /// <summary>How players off the screen count; those up to <see cref="OutOfView"/> are off it.</summary>
        public ViewRules? View;
        public int OutOfView;
        public bool InFront = true;
        public long Bytes = 200L << 20;
        public float NearRadius;

        /// <summary>The best frame rate seen here, which caps the target.</summary>
        public float Best = 80f;

        /// <summary>The frame rate over the last 10 seconds, if it isn't simply the one of this second.</summary>
        public float? Steady;

        /// <summary>What else is different about someone.</summary>
        public Func<Candidate, Candidate> Shape = p => p;

        public void Arrive(int more = 1)
        {
            for (var i = 0; i < more; i++)
                all.Add(Player((uint)all.Count + 1, 20 + all.Count * 5));
        }

        /// <summary>A second where the frame rate depends on how many are hidden.</summary>
        public Outcome Second(Func<int, float> fpsWithHidden) => Second(fpsWithHidden(Hidden.Count));

        public Outcome Second(float? fps, ulong usage = 4 * Gb)
        {
            var seen = all.Select(p => p with
            {
                Keep = Kept.GetValueOrDefault(p.Id, Keep.None),
                Bytes = Bytes,
                InView = p.Id > OutOfView,
                OutOfViewFor = p.Id > OutOfView ? TimeSpan.Zero : TimeSpan.FromMinutes(1),
            }).Select(p => Hidden.Contains(p.Id)
                    ? p with { Hidden = true, Drawn = false, LastShown = lastShown.GetValueOrDefault(p.Id, DateTime.MinValue) }
                    : p with { LastShown = lastShown.GetValueOrDefault(p.Id, DateTime.MinValue) })
                .Select(Shape).ToArray();
            var outcome = Governor.Step(new Snapshot(Now, fps, Best, usage, 8 * Gb, seen, SteadyFps: Steady, MemoryCanHide: InFront, NearRadius: NearRadius), Medium, MaxHidden, View, Priority);
            foreach (var s in outcome.Steps)
            {
                Log.Add((Now, s));
                if (s.Hide)
                {
                    Hidden.Add(s.Id);
                }
                else
                {
                    Hidden.Remove(s.Id);
                    lastShown[s.Id] = Now;
                }
            }
            Now += TimeSpan.FromSeconds(1);
            return outcome;
        }
    }

    [Fact]
    public void Four_frame_rate_hides_that_dont_help_stop_watching_the_frame_rate()
    {
        var sim = new Sim(5);
        DateTime? ignoredAt = null;
        for (var i = 0; i < 30 && ignoredAt == null; i++)
        {
            var at = sim.Now;
            sim.Second(30f); // the frame rate never moves
            if (sim.Governor.FrameRateIgnoredUntil > at)
                ignoredAt = at;
        }
        // Hides at 0, 6, 12 and 18 s, each checked 6 s later: the fourth miss is at 24 s, before a fifth hide.
        Assert.Equal(T0.AddSeconds(24), ignoredAt);
        Assert.Equal(Governor.Backoff(Governor.PauseFirstMinutes, Governor.PauseCapMinutes, 0), sim.Governor.FrameRateIgnoredUntil - ignoredAt!.Value);
        Assert.Equal(4, sim.Log.Count(l => l.Step.Hide));
    }

    /// <summary>At a venue on 2026-12-08 the window said all was fine at 26 fps while the frame rate didn't count.</summary>
    [Fact]
    public void A_low_frame_rate_that_doesnt_count_right_now_is_not_called_keeping_up()
    {
        var sim = new Sim(5);
        var statuses = new List<string>();
        for (var i = 0; i < 90; i++)
            statuses.Add(sim.Second(30f).Status);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Empty(sim.Hidden);
        Assert.DoesNotContain(statuses, s => s.Contains("All fine") || s.Contains("Headroom to spare"));
        Assert.Contains(statuses, s => s.StartsWith("Hiding didn't lift the frame rate, so people come back."));
        // Given up at 24 s for 9 minutes; at 89 s that leaves 7.9.
        Assert.Equal("Frame rate is low, but hiding didn't lift it. It counts again in 8 min.", statuses[^1]);
    }

    [Fact]
    public void Players_whose_hiding_didnt_help_come_back_first()
    {
        var sim = new Sim(5);
        for (var i = 0; i < 60; i++)
            sim.Second(30f);
        var returns = sim.Log.Where(l => !l.Step.Hide).ToList();
        Assert.True(returns.Count >= 3);
        Assert.All(returns.Take(3), r => Assert.Equal("hiding gained too little", r.Step.Why));
        // One every few seconds, not all at once.
        Assert.True(returns[1].When - returns[0].When >= Governor.ShowGap);
    }

    /// <summary>
    /// At a venue on 2026-12-08 the first hides helped, the later ones each brought too little, and giving up brought
    /// all 13 back: 40 fps fell to 34. With the frame rate first, only those whose hiding didn't help come back.
    /// </summary>
    [Fact]
    public void Giving_up_keeps_the_hides_that_helped()
    {
        // The two costliest bring 3 fps each, everyone after them 0.1.
        var sim = new Sim(8) { Priority = Priority.FrameRate };
        var statuses = new List<string>();
        for (var i = 0; i < 90; i++)
            statuses.Add(sim.Second(hidden => 30f + 3f * Math.Min(hidden, 2) + 0.1f * Math.Max(0, hidden - 2)).Status);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Equal([7u, 8u], sim.Hidden.Order());
        var returns = sim.Log.Where(l => !l.Step.Hide).ToList();
        Assert.Equal(4, returns.Count);
        Assert.All(returns, r => Assert.Equal("hiding gained too little", r.Step.Why));
        Assert.Contains(statuses, s => s.StartsWith("Hiding didn't lift the frame rate, so people come back."));
        Assert.StartsWith("Hiding more didn't lift the frame rate, so nobody else is hidden for now.", statuses[^1]);
    }

    /// <summary>
    /// Behind another window the frame rate may count, but Windows lowers the game's memory budget: that alone hides
    /// nobody, yet a return still has to fit.
    /// </summary>
    [Fact]
    public void Behind_another_window_memory_hides_nobody_but_still_decides_returns()
    {
        var g = new Governor();
        var visible = Player(1, 40);
        var hidden = Player(2, 40, bytes: 300L << 20, hidden: true);
        Outcome last = null!;
        for (var i = 0; i < 40; i++)
        {
            last = g.Step(WithMemory(At(T0.AddSeconds(i), 75f, visible, hidden), (ulong)(7.5 * Gb)) with { MemoryCanHide = false }, Medium);
            Assert.Empty(last.Steps);
        }
        Assert.Contains("graphics memory", last.Status);
    }

    [Fact]
    public void Two_memory_hides_that_free_nothing_stop_watching_memory()
    {
        var sim = new Sim(6);
        DateTime? ignoredAt = null;
        for (var i = 0; i < 60 && ignoredAt == null; i++)
        {
            var at = sim.Now;
            sim.Second(70f, (ulong)(7.6 * Gb)); // 95% full and it never drops
            if (sim.Governor.MemoryIgnoredUntil > at)
                ignoredAt = at;
        }
        // Memory counts after 15 s over the limit; then hides every 2 s from 15, each checked 2 s later: misses at 17 and 19 s.
        Assert.Equal(T0.AddSeconds(19), ignoredAt);
        Assert.Equal(Governor.Backoff(Governor.PauseFirstMinutes, Governor.PauseCapMinutes, 0), sim.Governor.MemoryIgnoredUntil - ignoredAt!.Value);
        Assert.Equal(2, sim.Log.Count(l => l.Step.Hide));
    }

    [Fact]
    public void Small_gains_count_together()
    {
        // 0.8 fps per hidden player: each check alone sees too little, the eight judged together at 20 fps are enough.
        var sim = new Sim(30);
        var outcomes = new List<Outcome>();
        for (var i = 0; i < 60; i++)
            outcomes.Add(sim.Second(hidden => 20f + 0.8f * hidden));
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.True(sim.Hidden.Count >= 9);
        Assert.StartsWith("8 hides together: 20.0 to 26.4 fps. That helps", Assert.Single(outcomes.SelectMany(o => o.Notes)).Replace(',', '.'));
    }

    [Fact]
    public void A_frame_rate_that_falls_for_another_reason_doesnt_count_as_a_miss()
    {
        // The first hide happens while the frame rate is still falling (the camera turned to the crowd).
        var sim = new Sim(30);
        var results = new List<CheckResult>();
        for (var i = 0; i < 70; i++)
        {
            var second = i;
            results.AddRange(sim.Second(hidden => second < 2 ? 40f : 20f + 0.8f * hidden).Results);
        }
        Assert.Equal(CheckVerdict.Disturbed, results[0].Verdict);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.True(sim.Hidden.Count >= 10);
    }

    [Fact]
    public void Tiny_gains_together_still_stop_it()
    {
        // At 20 fps eight are judged together: hides at 0, 6 and so on, the eighth checked at 48 s.
        var sim = new Sim(30);
        for (var i = 0; i < 49; i++)
        {
            Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
            sim.Second(hidden => 20f + 0.1f * hidden);
        }
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Equal(8, sim.Log.Count(l => l.Step.Hide));
    }

    [Theory]
    [InlineData(60f, 4)]
    [InlineData(30f, 4)]
    [InlineData(28f, 5)]
    [InlineData(24f, 6)]
    [InlineData(20f, 8)]
    [InlineData(16f, 12)]
    [InlineData(5f, 12)]
    [InlineData(0f, 4)]
    public void The_lower_the_frame_rate_the_more_hides_are_judged_together(float fps, int hides) =>
        Assert.Equal(hides, Governor.MissLimit(fps));

    /// <summary>Half a millisecond a player: four bring 0.8 fps at 20, so judging four there always gave up.</summary>
    [Fact]
    public void Half_a_millisecond_a_player_is_enough_at_20_fps_too()
    {
        var sim = new Sim(40);
        var notes = new List<string>();
        for (var i = 0; i < 180; i++)
            notes.AddRange(sim.Second(hidden => 1000f / (50f - 0.5f * hidden)).Notes);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.Contains(notes, n => n.StartsWith("8 hides together") && n.Contains("That helps"));
        Assert.True(sim.Hidden.Count >= 25);
    }

    [Theory]
    [InlineData(5, 0)] // nobody else there
    [InlineData(20, 5)] // "Hide at most" 5
    public void With_nobody_left_to_hide_a_shorter_run_is_judged_too(int players, int maxHidden)
    {
        var sim = new Sim(players) { MaxHidden = maxHidden };
        DateTime? ignoredAt = null;
        for (var i = 0; i < 100; i++)
        {
            var at = sim.Now;
            sim.Second(20f);
            if (ignoredAt == null && sim.Governor.FrameRateIgnoredUntil > at)
                ignoredAt = at;
        }
        // Five hides, the fifth checked at 30 s, and eight would be judged together at 20 fps.
        Assert.Equal(T0.AddSeconds(30), ignoredAt);
        Assert.Empty(sim.Hidden);
    }

    [Fact]
    public void A_shorter_run_with_nobody_left_needs_only_its_share()
    {
        // Half a millisecond a player: five at 20 fps bring 1.05 fps. Eight would bring the 1.7.
        var sim = new Sim(5);
        var notes = new List<string>();
        for (var i = 0; i < 100; i++)
            notes.AddRange(sim.Second(hidden => 1000f / (50f - 0.5f * hidden)).Notes);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.Equal(5, sim.Hidden.Count);
        Assert.Contains("5 hides together", Assert.Single(notes));
    }

    /// <summary>
    /// The frame rate swings by 2 fps on its own, so every other hide seems to help and no run of misses gets anywhere;
    /// all hides together still show that hiding does nothing.
    /// </summary>
    [Fact]
    public void A_swinging_frame_rate_doesnt_keep_useless_hiding_going()
    {
        var sim = new Sim(60) { Priority = Priority.FrameRate };
        DateTime? ignoredAt = null;
        for (var i = 0; i < 200 && ignoredAt == null; i++)
        {
            var at = sim.Now;
            var notes = sim.Second(Swing(i)).Notes;
            if (sim.Governor.FrameRateIgnoredUntil > at)
            {
                ignoredAt = at;
                var note = Assert.Single(notes).Replace(',', '.');
                Assert.StartsWith("24 hides together: 20.0 to 20.0 fps. That isn't enough", note);
                Assert.EndsWith("and those that didn't help on their own come back.", note);
            }
        }
        // Three times the eight that are judged together at 20 fps, one every 6 s.
        Assert.Equal(T0.AddSeconds(144), ignoredAt);
        for (var i = 0; i < 200; i++)
            sim.Second(20f);
        Assert.Equal(12, sim.Hidden.Count);
    }

    /// <summary>20 fps that swing to 22 and back every 6 s, whoever is hidden.</summary>
    private static float Swing(int second, float low = 20f) => second / 6 % 2 == 0 ? low : low + 2f;

    [Theory]
    [InlineData(6, false)] // more may go once they're out of view, so it waits for the eight judged at 20 fps
    [InlineData(8, true)]
    public void With_more_to_come_hides_that_werent_all_misses_wait_for_a_full_run(int outOfView, bool givenUp)
    {
        var sim = new Sim(40) { View = new ViewRules(OutOfViewMode.Only, false, TimeSpan.FromSeconds(20)), OutOfView = outOfView };
        for (var i = 0; i < 70; i++)
            sim.Second(Swing(i));
        Assert.Equal(givenUp, sim.Governor.FrameRateIgnoredUntil != default);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)] // the game doesn't draw them: nobody to wait for
    public void Someone_who_just_came_back_is_more_to_come(bool drawn, bool givenUp)
    {
        // Six hides that weren't all misses and nobody else but one who came back 10 s ago.
        var sim = new Sim(7);
        sim.Shape = p => p.Id == 7 ? p with { LastShown = sim.Now.AddSeconds(-10), Drawn = drawn } : p;
        for (var i = 0; i < 40; i++)
            sim.Second(Swing(i));
        Assert.Equal(6, sim.Log.Count(l => l.Step.Hide));
        Assert.Equal(givenUp, sim.Governor.FrameRateIgnoredUntil != default);
    }

    [Fact]
    public void With_nobody_left_to_hide_hides_that_werent_all_misses_are_judged_too()
    {
        var sim = new Sim(6);
        for (var i = 0; i < 40; i++)
            sim.Second(Swing(i));
        Assert.NotEqual(default, sim.Governor.FrameRateIgnoredUntil);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Three_hides_are_too_few_to_judge(bool swinging)
    {
        var sim = new Sim(20) { MaxHidden = 3 };
        for (var i = 0; i < 100; i++)
            sim.Second(swinging ? Swing(i) : 20f);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.Equal(3, sim.Hidden.Count);
    }

    [Fact]
    public void A_scene_change_during_a_check_starts_all_hides_together_over()
    {
        // 30 to 32 fps, and after 40 s only 20 to 22. The check from 36 to 42 s falls by 8 fps, so the 21 hides judged
        // together (three times seven at 22 fps) start after it.
        var sim = new Sim(60) { Priority = Priority.FrameRate };
        var notes = new List<string>();
        for (var i = 0; i < 220; i++)
            notes.AddRange(sim.Second(Swing(i, i < 40 ? 30f : 20f)).Notes);
        Assert.StartsWith("21 hides together: 22.0 to 20.0 fps. That isn't enough", Assert.Single(notes).Replace(',', '.'));
        Assert.Equal(7 + 21, sim.Log.Count(l => l.Step.Hide));
    }

    /// <summary>
    /// Fewer than four to hide, and someone new now and then: each hide does nothing, and together that must show, or
    /// everyone who arrives would stay hidden for good.
    /// </summary>
    [Theory]
    [InlineData(5f, false)]
    [InlineData(20f, false)]
    [InlineData(20f, true)] // hidden only once out of view, one more a minute
    public void Hides_a_minute_apart_are_judged_together(float fps, bool onlyOutOfView)
    {
        var sim = new Sim(onlyOutOfView ? 60 : 3);
        if (onlyOutOfView)
            sim.View = new ViewRules(OutOfViewMode.Only, false, TimeSpan.FromSeconds(20));
        for (var i = 0; i < 1800; i++)
        {
            if (i % 60 == 0 && onlyOutOfView)
                sim.OutOfView++;
            else if (i % 60 == 59)
                sim.Arrive();
            sim.Second(fps);
        }
        Assert.NotEqual(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.True(sim.Hidden.Count < 12, $"{sim.Hidden.Count} hidden");
    }

    [Fact]
    public void Full_memory_in_between_doesnt_end_the_run()
    {
        // All six are hidden for the frame rate when memory gets full. Once memory is given up on (nobody left to hide
        // for 30 s), the six hides are still judged, and bring nobody back into full memory.
        var sim = new Sim(6);
        for (var i = 0; i < 100; i++)
            sim.Second(20f, i < 21 ? 4 * Gb : (ulong)(7.8 * Gb));
        Assert.True(sim.Governor.MemoryStuck);
        Assert.NotEqual(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.Equal(6, sim.Hidden.Count);
    }

    [Fact]
    public void A_group_that_arrives_between_two_checks_isnt_held_against_the_hides()
    {
        // Three hidden at 0.5 fps each and nobody left. Ten seconds later 15 people arrive and take 6 fps, while hiding
        // still helps.
        var sim = new Sim(3);
        for (var i = 0; i < 28; i++)
            sim.Second(hidden => 30f + 0.5f * hidden);
        sim.Arrive(15);
        var notes = new List<string>();
        for (var i = 0; i < 40; i++)
            notes.AddRange(sim.Second(hidden => 24f + 0.5f * hidden).Notes);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        // Six at about 25 fps: three before they came, three after.
        Assert.StartsWith("6 hides together: 24.0 to 27.0 fps. That helps", notes[0].Replace(',', '.'));
    }

    [Theory]
    [InlineData(4, 28f)] // a run of misses, one short of the five judged together at 28 fps
    [InlineData(6, 20f)]
    public void Waiting_for_someone_out_of_view_judges_the_hides_so_far(int outOfView, float fps)
    {
        var sim = new Sim(40) { View = new ViewRules(OutOfViewMode.Only, false, TimeSpan.FromSeconds(20)), OutOfView = outOfView };
        for (var i = 0; i < 120; i++)
            sim.Second(fps);
        Assert.Equal(outOfView, sim.Log.Count(l => l.Step.Hide));
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Empty(sim.Hidden);
    }

    [Theory]
    [InlineData(20f, 8, 1.7f)]
    [InlineData(20f, 12, 1.7f)]
    [InlineData(20f, 4, 0.815f)] // half of the 3.9 ms that 1.7 fps are at 20 fps
    [InlineData(30f, 4, 1.7f)]
    [InlineData(0f, 4, 1.7f)]
    public void Fewer_hides_need_their_share_of_the_bar(float fps, int hides, float bar) =>
        Assert.Equal(bar, Governor.TogetherBar(fps, hides), 0.01f);

    [Fact]
    public void What_happens_during_a_break_isnt_held_against_the_hides()
    {
        // Three weak hides and a fourth not checked yet, then a minute behind another window where the frame rate
        // doesn't count, and meanwhile people came.
        var sim = new Sim(30);
        for (var i = 0; i < 19; i++)
            sim.Second(hidden => 30f + 0.8f * Math.Min(hidden, 3));
        for (var i = 0; i < 60; i++)
            sim.Second((float?)null);
        for (var i = 0; i < 60; i++)
            sim.Second(hidden => 24f + 0.8f * hidden);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.True(sim.Hidden.Count >= 12);
    }

    [Fact]
    public void Hides_that_just_reached_the_target_are_not_given_up_on()
    {
        // The fourth hide lifts it to the target of 45, 1.2 fps in all. If that holds, hiding did what it was for.
        var sim = new Sim(30);
        for (var i = 0; i < 120; i++)
            sim.Second(hidden => 44f + 0.3f * hidden);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.Equal(4, sim.Hidden.Count);
    }

    /// <summary>
    /// On 2026-12-20 six of eight pauses judged a run that was minutes old: three weak hides reached the target, and
    /// much later one more was compared with the frame rate before the first of them.
    /// </summary>
    [Fact]
    public void A_run_of_weak_hides_ends_once_the_target_held()
    {
        // Target 45. Three hides that bring 0.3 fps each reach it, and it holds for 12 s.
        var sim = new Sim(30) { Priority = Priority.FrameRate };
        for (var i = 0; i < 30; i++)
            sim.Second(hidden => 44.1f + 0.3f * hidden);
        Assert.Equal(3, sim.Hidden.Count);
        // Then people arrive, and the next hide brings 0.3 fps too: the first of a new run, not the fourth of the old.
        var notes = new List<string>();
        for (var i = 0; i < 10; i++)
            notes.AddRange(sim.Second(hidden => 42f + 0.3f * hidden).Notes);
        Assert.Equal(5, sim.Hidden.Count);
        Assert.Empty(notes);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
    }

    [Fact]
    public void Five_seconds_at_the_target_dont_end_the_run()
    {
        // Hiding brings nothing; the frame rate reaches the target for 5 s in every 12 on its own.
        var sim = new Sim(30);
        for (var i = 0; i < 60; i++)
            sim.Second(i % 12 < 5 ? 45f : 44f);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
    }

    [Fact]
    public void All_hides_so_far_are_history_once_the_target_held_too()
    {
        // Three hides just under the target of 45, then it holds for 12 s. Then the place gets heavier.
        var sim = new Sim(60) { Priority = Priority.FrameRate };
        for (var i = 0; i < 30; i++)
            sim.Second(i < 18 ? 44.9f : 45.1f);
        Assert.Equal(3, sim.Hidden.Count);
        for (var i = 0; i < 200 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i));
        // Given up after 24 more, not with those three among the 24.
        Assert.Equal(3 + 24, sim.Log.Count(l => l.Step.Hide));
    }

    [Fact]
    public void A_hide_undone_before_its_check_is_not_judged()
    {
        // Everyone hidden becomes your target 2 s later and is shown again: nothing was tested.
        var sim = new Sim(10);
        var results = new List<CheckResult>();
        for (var i = 0; i < 120; i++)
        {
            results.AddRange(sim.Second(30f).Results);
            foreach (var hide in sim.Log.Where(l => l.Step.Hide && sim.Now - l.When >= TimeSpan.FromSeconds(2)))
                sim.Kept[hide.Step.Id] = Keep.Target;
        }
        Assert.True(sim.Log.Count(l => l.Step.Hide) >= 8);
        Assert.Empty(results);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
    }

    [Fact]
    public void Players_shown_again_take_their_share_of_the_bar_with_them()
    {
        // 0.5 fps a player: four hidden bring 2. The first one walks up again early on, and the three left bring 1.5:
        // less than the 1.7 for four, but more than their share.
        var sim = new Sim(30);
        var notes = new List<string>();
        for (var i = 0; i < 40 && notes.Count == 0; i++)
        {
            if (i == 7)
                sim.Kept[sim.Log[0].Step.Id] = Keep.Near;
            notes.AddRange(sim.Second(hidden => 30f + 0.5f * hidden).Notes);
        }
        Assert.StartsWith("4 hides together: 30.0 to 31.5 fps. That helps", Assert.Single(notes).Replace(',', '.'));
    }

    [Fact]
    public void With_nearly_all_shown_again_half_the_bar_is_left()
    {
        // The first three walk up again before the fourth goes. The frame rate rose by 0.6 fps on its own: more than
        // one player's share (0.4), less than half of the 1.7.
        var sim = new Sim(30);
        var notes = new List<string>();
        for (var i = 0; i < 40 && notes.Count == 0; i++)
        {
            if (i == 18)
            {
                foreach (var hide in sim.Log.Take(3))
                    sim.Kept[hide.Step.Id] = Keep.Near;
            }
            notes.AddRange(sim.Second(30f + 0.02f * i).Notes);
        }
        Assert.StartsWith("4 hides together: 30.0 to 30.6 fps. That isn't enough", Assert.Single(notes).Replace(',', '.'));
    }

    [Fact]
    public void Players_shown_again_take_their_share_with_them_when_all_are_judged()
    {
        // The frame rate swings by 2 fps and rises by 1 over all twelve hides. Eleven walk up again before the last
        // one goes: 1 fps is more than half of the bar, but less than all of it.
        var sim = new Sim(60) { Priority = Priority.FrameRate };
        var notes = new List<string>();
        for (var i = 0; i < 90 && notes.Count == 0; i++)
        {
            if (i == 66)
            {
                foreach (var id in sim.Hidden)
                    sim.Kept[id] = Keep.Near;
            }
            notes.AddRange(sim.Second(Swing(i, 30f) + 0.013f * i).Notes);
        }
        Assert.StartsWith("12 hides together: 30.0 to 31.0 fps. That helps", Assert.Single(notes).Replace(',', '.'));
    }

    [Fact]
    public void What_the_last_run_brought_doesnt_count_for_the_next()
    {
        // The first four bring 1.2 fps each, everyone after them nothing.
        var sim = new Sim(30);
        var notes = new List<string>();
        for (var i = 0; i < 80 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            notes.AddRange(sim.Second(hidden => 30f + 1.2f * Math.Min(hidden, 4)).Notes);
        Assert.Equal(2, notes.Count);
        Assert.Contains("That helps", notes[0]);
        Assert.StartsWith("4 hides together: 34.8 to 34.8 fps. That isn't enough", notes[1].Replace(',', '.'));
    }

    /// <summary>
    /// You walk through a crowd: someone hidden walks past every so often, is shown again and dips the frame rate while
    /// loading in. The nearest goes last, so that's also the one hidden last, often still being checked.
    /// </summary>
    private static Sim WalkThroughACrowd(int seconds, int every, float dip, Func<int, float> fpsWithHidden)
    {
        float[] shape = [0f, 0.2f, 0.5f, 0.9f, 1f, 0.9f, 0.6f, 0.3f];
        var sim = new Sim(60);
        for (var i = 0; i < seconds && sim.Governor.FrameRateIgnoredUntil == default; i++)
        {
            if (i % every == every - 1 && sim.Hidden.Count > 0)
                sim.Kept[sim.Hidden.Min()] = Keep.Near;
            var loading = sim.Log.Where(l => !l.Step.Hide).Select(l => (int)(sim.Now - l.When).TotalSeconds).Where(s => s < shape.Length);
            sim.Second(fpsWithHidden(sim.Hidden.Count) - dip * loading.Sum(s => shape[s]));
        }
        return sim;
    }

    [Theory]
    [InlineData(13, 0f)]
    [InlineData(13, 1.8f)]
    [InlineData(15, 0.8f)]
    [InlineData(15, 1.8f)]
    [InlineData(20, 1.8f)]
    [InlineData(25, 1.8f)]
    public void Walking_through_a_crowd_doesnt_keep_useless_hiding_going(int every, float dip) =>
        Assert.NotEqual(default, WalkThroughACrowd(120, every, dip, _ => 20f).Governor.FrameRateIgnoredUntil);

    [Theory]
    [InlineData(15)]
    [InlineData(20)]
    [InlineData(25)]
    public void Walking_through_a_crowd_doesnt_stop_hiding_that_helps(int every)
    {
        // 0.8 fps a player, from 20 fps up to the target.
        var sim = WalkThroughACrowd(400, every, 1.8f, hidden => 20f + 0.8f * hidden);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.True(sim.Hidden.Count >= 20);
    }

    [Fact]
    public void With_a_friend_around_theres_still_nobody_left_to_hide()
    {
        var sim = new Sim(7);
        sim.Kept[7] = Keep.Friend;
        for (var i = 0; i < 40; i++)
            sim.Second(Swing(i));
        Assert.NotEqual(default, sim.Governor.FrameRateIgnoredUntil);
    }

    [Fact]
    public void At_your_limit_hides_that_werent_all_misses_are_judged_too()
    {
        var sim = new Sim(20) { MaxHidden = 6 };
        for (var i = 0; i < 40; i++)
            sim.Second(Swing(i));
        Assert.NotEqual(default, sim.Governor.FrameRateIgnoredUntil);
    }

    [Fact]
    public void Hides_from_the_last_zone_dont_count_in_the_next()
    {
        var sim = new Sim(20);
        for (var i = 0; i < 19; i++)
            sim.Second(30f);
        sim.Governor.Reset();
        sim.Hidden.Clear(); // everyone is visible there
        var notes = new List<string>();
        for (var i = 0; i < 20; i++)
            notes.AddRange(sim.Second(30f).Notes);
        Assert.Empty(notes);
    }

    [Fact]
    public void A_fall_during_a_check_starts_the_row_over()
    {
        // From 30 to 27.5 fps during the fourth check. Then five misses in a row at 27.5, not one more.
        var sim = new Sim(30) { Priority = Priority.FrameRate };
        DateTime? at = null;
        for (var i = 0; i < 80 && at == null; i++)
        {
            var now = sim.Now;
            if (sim.Second(i < 20 ? 30f : 27.5f).Notes.Count > 0)
                at = now;
        }
        Assert.Equal(T0.AddSeconds(24 + 5 * 6), at);
    }

    [Fact]
    public void Each_hide_reports_what_it_did()
    {
        var sim = new Sim(5);
        var results = new List<CheckResult>();
        for (var i = 0; i < 8; i++)
            results.AddRange(sim.Second(hidden => 30f + 2f * hidden).Results);
        var first = results[0];
        Assert.Equal(Pressure.FrameRate, first.Pressure);
        Assert.Equal(30.0, first.Before, 3);
        Assert.True(first.After > first.Before);
        Assert.True(first.Helped);
    }

    [Fact]
    public void Never_hides_more_than_the_limit()
    {
        var sim = new Sim(20) { MaxHidden = 4 };
        Outcome last = null!;
        for (var i = 0; i < 60; i++)
            last = sim.Second(hidden => 20f + 1.5f * hidden);
        Assert.Equal(4, sim.Hidden.Count);
        Assert.Contains("limit", last.Status);
    }

    [Fact]
    public void Lowering_the_limit_brings_the_cheapest_back_at_once()
    {
        var g = new Governor();
        var hidden = Enumerable.Range(1, 5).Select(i => Player((uint)i, 15 + i * 5, triangles: i * 50_000, hidden: true)).ToArray();
        var outcome = g.Step(At(T0, 20f, hidden), Medium, maxHidden: 2);
        Assert.Equal([1u, 2u, 3u], outcome.Steps.Select(s => s.Id).Order());
        Assert.All(outcome.Steps, s => Assert.Equal("over your limit", s.Why));
    }

    [Fact]
    public void Several_hides_after_one_return_double_the_wait_only_once()
    {
        var g = new Governor();
        var a = Player(1, 40, hidden: true);
        var others = Enumerable.Range(2, 5).Select(i => Player((uint)i, 30 + i)).ToList();
        g.Step(At(T0, 75f, [a, .. others]), Medium);
        Assert.Single(g.Step(At(T0 + Governor.FirstCalm, 75f, [a, .. others]), Medium).Steps);
        var back = T0 + Governor.FirstCalm;
        var aBack = a with { Hidden = false, Drawn = true, LastShown = back };
        var hidden = new HashSet<uint>();
        for (var s = 5; s <= 26; s++)
        {
            // Past RecentlyShown the returned player may go again too.
            var first = hidden.Contains(aBack.Id) ? aBack with { Hidden = true, Drawn = false } : aBack;
            var players = others.Select(p => hidden.Contains(p.Id) ? p with { Hidden = true, Drawn = false } : p).Prepend(first).ToArray();
            foreach (var step in g.Step(At(back.AddSeconds(s), 30f, players), Medium).Steps.Where(x => x.Hide))
                hidden.Add(step.Id);
        }
        Assert.True(hidden.Count >= 4);
        Assert.Equal(Governor.FirstCalm * 2, g.CalmWait);
    }

    [Fact]
    public void After_the_calm_wait_players_return_every_show_gap()
    {
        var sim = new Sim(3);
        for (var i = 0; i < 3; i++)
            sim.Hidden.Add((uint)(i + 1));
        for (var i = 0; i < 40; i++)
            sim.Second(75f);
        var returns = sim.Log.Where(l => !l.Step.Hide).Select(l => l.When).ToList();
        Assert.Equal([T0 + Governor.FirstCalm, T0 + Governor.FirstCalm + Governor.ShowGap, T0 + Governor.FirstCalm + 2 * Governor.ShowGap], returns);
    }

    /// <summary>
    /// Not counting memory only stops more hiding. On 2026-12-20, 16 players came back during such pauses with memory
    /// over the limit, up to 119 % of the budget.
    /// </summary>
    [Fact]
    public void Memory_that_stays_high_with_nobody_left_to_hide_stops_counting()
    {
        var g = new Governor();
        var hiddenOne = Player(1, 40, hidden: true);
        var friend = Player(2, 40, keep: Keep.Friend);
        DateTime? ignoredAt = null;
        DateTime? returnedAt = null;
        var statuses = new List<string>();
        for (var i = 0; i < 180; i++)
        {
            var now = T0.AddSeconds(i);
            var players = returnedAt != null ? new[] { hiddenOne with { Hidden = false, Drawn = true }, friend } : new[] { hiddenOne, friend };
            // 95% full for two minutes (the limit is 93%), then half empty.
            var outcome = g.Step(WithMemory(At(now, 75f, players), (ulong)((i < 120 ? 7.6 : 4) * Gb)), Medium);
            if (ignoredAt == null && g.MemoryIgnoredUntil > now)
                ignoredAt = now;
            if (outcome.Steps.Any(s => !s.Hide && s.Id == 1))
                returnedAt = now;
            if (ignoredAt != null && i < 120)
                statuses.Add(outcome.Status);
        }
        Assert.Equal(T0 + Governor.MemoryPersist + Governor.StuckLimit, ignoredAt);
        Assert.Equal(Governor.Backoff(Governor.PauseFirstMinutes, Governor.PauseCapMinutes, 0), g.MemoryIgnoredUntil - ignoredAt!.Value);
        Assert.True(g.MemoryStuck);
        // Full: they stay hidden. Room again: back, though memory still doesn't count.
        Assert.Equal(T0.AddSeconds(120) + Governor.FirstCalm, returnedAt);
        Assert.All(statuses.Skip(1), s => Assert.StartsWith("Holding: graphics memory is full, but hiding couldn't fix that. It counts again in ", s));
    }

    /// <summary>On 2026-12-20 two players whose hiding freed nothing stayed hidden for 51 and 58 minutes.</summary>
    [Theory]
    [InlineData(70f)] // room for everyone
    [InlineData(48f)] // over the target of 45, but no room for returns
    public void Memory_hides_that_freed_nothing_come_back_though_memory_is_full(float fps)
    {
        var sim = new Sim(6);
        var statuses = new List<string>();
        for (var i = 0; i < 60; i++)
        {
            var status = sim.Second(fps, (ulong)(7.6 * Gb)).Status;
            if (sim.Governor.MemoryIgnoredUntil > sim.Now)
                statuses.Add(status);
        }
        Assert.False(sim.Governor.MemoryStuck);
        Assert.Empty(sim.Hidden);
        var returns = sim.Log.Where(l => !l.Step.Hide).ToList();
        Assert.Equal(2, returns.Count);
        Assert.All(returns, r => Assert.Equal("hiding gained too little", r.Step.Why));
        Assert.True(returns[1].When - returns[0].When >= Governor.ShowGap);
        // Full is not fine. Given up at 19 s for 9 minutes; at 59 s that leaves 8.3.
        Assert.DoesNotContain(statuses, s => s.Contains("All fine") || s.Contains("Headroom to spare") || s.Contains("Room again"));
        Assert.Equal("Graphics memory is full, but hiding couldn't fix that. It counts again in 9 min.", statuses[^1]);
    }

    [Fact]
    public void Useless_frame_rate_hides_wait_while_memory_is_full()
    {
        // Memory is full and given up on, and the two hidden for it are back.
        var sim = new Sim(12);
        for (var i = 0; i < 60; i++)
            sim.Second(70f, (ulong)(7.6 * Gb));
        Assert.True(sim.Governor.MemoryIgnoredUntil > sim.Now);
        Assert.Empty(sim.Hidden);
        // Now the frame rate is low, and hiding doesn't lift it either. Their textures may still be freed memory.
        for (var i = 0; i < 60; i++)
            sim.Second(30f, (ulong)(7.6 * Gb));
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Equal(4, sim.Hidden.Count);
        for (var i = 0; i < 60; i++)
            sim.Second(30f);
        Assert.Empty(sim.Hidden);
    }

    [Fact]
    public void A_low_frame_rate_that_doesnt_count_is_named_with_memory_close_to_the_limit()
    {
        // Two hides help, the rest doesn't: given up, the rest comes back. Then memory is at 90%, the limit at 93%.
        var sim = new Sim(8) { Priority = Priority.FrameRate };
        var status = string.Empty;
        for (var i = 0; i < 120; i++)
            status = sim.Second(30f + 3f * Math.Min(sim.Hidden.Count, 2), i < 100 ? 4 * Gb : (ulong)(7.2 * Gb)).Status;
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Equal(2, sim.Hidden.Count);
        Assert.StartsWith("Hiding more didn't lift the frame rate, so nobody else is hidden for now.", status);
    }

    [Theory]
    [InlineData(200, true, 4)] // their textures may be what they freed
    [InlineData(2, true, 0)] // nothing to fill memory with
    [InlineData(0, false, 4)] // not measured yet: could be anything
    public void Useless_frame_rate_hides_come_back_into_full_memory_only_without_textures(int megabytes, bool measured, int stay)
    {
        // Behind another window memory hides nobody, but 95% is over the limit of 93%.
        var sim = new Sim(12) { InFront = false, Bytes = (long)megabytes << 20, Shape = p => p with { Measured = measured } };
        var notes = new List<string>();
        var status = string.Empty;
        for (var i = 0; i < 120; i++)
        {
            var outcome = sim.Second(30f, (ulong)(7.6 * Gb));
            notes.AddRange(outcome.Notes);
            status = outcome.Status;
        }
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.EndsWith("everyone hidden for it comes back once graphics memory has room.", Assert.Single(notes));
        Assert.Equal(stay, sim.Hidden.Count);
        Assert.StartsWith(stay > 0
            ? "Hiding didn't lift the frame rate, but graphics memory is too full to bring people back. It counts again in "
            : "Frame rate is low, but hiding didn't lift it. It counts again in ", status);
    }

    [Fact]
    public void Memory_hides_that_freed_nothing_wait_while_the_frame_rate_is_just_at_the_target()
    {
        // Hidden for memory, but they may be what holds the target of 45.
        var sim = new Sim(6);
        var notes = new List<string>();
        for (var i = 0; i < 60; i++)
            notes.AddRange(sim.Second(45.5f, (ulong)(7.6 * Gb)).Notes);
        Assert.Equal("2 hides in a row freed less than 8 MB each, so nobody is hidden for graphics memory for 9 minutes, "
            + "and they come back once the frame rate has some room.", Assert.Single(notes));
        Assert.True(sim.Governor.MemoryIgnoredUntil > sim.Now);
        Assert.Equal(2, sim.Hidden.Count);
        for (var i = 0; i < 30; i++)
            sim.Second(47f, (ulong)(7.6 * Gb));
        Assert.Empty(sim.Hidden);
    }

    [Fact]
    public void After_a_pause_memory_tries_others_first()
    {
        // The furthest two freed nothing and came back. Nine minutes later two others go.
        var sim = new Sim(6);
        for (var i = 0; i < 600; i++)
            sim.Second(48f, (ulong)(7.6 * Gb));
        var hides = sim.Log.Where(l => l.Step.Hide).Select(l => l.Step.Id).ToList();
        Assert.Equal([6u, 5u, 4u, 3u], hides);
        // In a new zone everyone is untried.
        sim.Governor.Reset();
        sim.Log.Clear();
        for (var i = 0; i < 20; i++)
            sim.Second(48f, (ulong)(7.6 * Gb));
        Assert.Equal([6u, 5u], sim.Log.Where(l => l.Step.Hide).Select(l => l.Step.Id).Take(2));
    }

    [Fact]
    public void Memory_takes_the_edge_of_near_once_those_further_out_freed_nothing()
    {
        // Two far away with hardly any textures of their own, ten heavy ones just outside "near".
        var sim = new Sim(12) { NearRadius = 10f };
        sim.Shape = p => p.Id <= 2 ? p with { Distance = 30f + p.Id, Bytes = 1 << 20 } : p with { Distance = 13f, Bytes = 300L << 20 };
        for (var i = 0; i < 700; i++)
            sim.Second(70f, (ulong)(7.6 * Gb) - (ulong)sim.Hidden.Count(id => id > 2) * (300UL << 20));
        var hides = sim.Log.Where(l => l.Step.Hide).Select(l => l.Step.Id).ToList();
        Assert.Equal([2u, 1u], hides.Take(2));
        Assert.True(hides[2] > 2);
    }

    [Theory]
    [InlineData(15f)]
    [InlineData(18f)]
    [InlineData(60f)]
    public void Memory_hides_that_freed_nothing_come_back_on_a_slow_pc_too(float best)
    {
        // Under 20 fps there is no frame rate 1.7 fps over the target.
        var sim = new Sim(6) { Best = best };
        for (var i = 0; i < 120; i++)
            sim.Second(best - 0.3f, i < 60 ? (ulong)(7.6 * Gb) : 4 * Gb);
        Assert.Equal(2, sim.Log.Count(l => l.Step.Hide));
        Assert.Empty(sim.Hidden);
    }

    [Fact]
    public void Memory_hides_that_freed_nothing_come_back_while_the_frame_rate_doesnt_count()
    {
        // Low for good, so it is given up on. Then memory is full too, and hiding frees nothing.
        var sim = new Sim(12);
        for (var i = 0; i < 100; i++)
            sim.Second(30f);
        Assert.NotEqual(default, sim.Governor.FrameRateIgnoredUntil);
        for (var i = 0; i < 60; i++)
            sim.Second(30f, (ulong)(7.6 * Gb));
        Assert.NotEqual(default, sim.Governor.MemoryIgnoredUntil);
        Assert.Empty(sim.Hidden);
    }

    [Fact]
    public void Nobody_returns_until_memory_is_well_under_the_limit()
    {
        // Six points under 93 %: at 88 % even someone without textures stays hidden.
        var sim = new Sim(1) { Bytes = 1 };
        sim.Hidden.Add(1);
        for (var i = 0; i < 40; i++)
            sim.Second(75f, (ulong)(0.88 * 8 * Gb));
        Assert.Single(sim.Hidden);
        for (var i = 0; i < 40; i++)
            sim.Second(75f, (ulong)(0.86 * 8 * Gb));
        Assert.Empty(sim.Hidden);
    }

    [Fact]
    public void An_old_memory_miss_doesnt_bring_back_someone_hidden_for_the_frame_rate()
    {
        // P6 frees nothing for memory; you switch to another window, so nobody else is tried. Then they become your
        // target and are shown.
        var sim = new Sim(6);
        for (var i = 0; i < 17; i++)
            sim.Second(70f, (ulong)(7.6 * Gb));
        Assert.Equal([6u], sim.Hidden);
        sim.InFront = false;
        Assert.Equal(CheckVerdict.TooLittle, Assert.Single(sim.Second(70f, (ulong)(7.6 * Gb)).Results).Verdict);
        sim.InFront = true;
        sim.Kept[6] = Keep.Target;
        sim.Second(70f);
        sim.Kept.Clear();
        for (var i = 0; i < 30; i++)
            sim.Second(70f);
        // Later their hiding lifts the frame rate from 40 to 47, over the target of 45.
        for (var i = 0; i < 60; i++)
            sim.Second(sim.Hidden.Contains(6) ? 47f : 40f);
        Assert.Equal([6u], sim.Hidden);
        // Then memory is full, and someone else frees nothing either: one miss, not two in a row.
        for (var i = 0; i < 18; i++)
            sim.Second(47f, (ulong)(7.6 * Gb));
        Assert.Equal(default, sim.Governor.MemoryIgnoredUntil);
        Assert.Contains(6u, sim.Hidden);
    }

    [Theory]
    [InlineData(true, "Graphics memory is full: hiding starts if it stays that way.")]
    [InlineData(false, "Graphics memory is full, but nobody is hidden for that while the game is in the background.")]
    public void Full_memory_is_never_called_fine(bool inFront, string status)
    {
        var sim = new Sim(6) { InFront = inFront };
        for (var i = 0; i < 10; i++)
            Assert.Equal(status, sim.Second(70f, (ulong)(7.6 * Gb)).Status);
    }

    [Fact]
    public void A_pause_keeps_what_it_learned_and_a_reset_forgets_it()
    {
        var sim = new Sim(5);
        for (var i = 0; i < 30; i++)
            sim.Second(30f);
        var ignoredUntil = sim.Governor.FrameRateIgnoredUntil;
        Assert.True(ignoredUntil > sim.Now);
        sim.Governor.Pause();
        Assert.Equal(ignoredUntil, sim.Governor.FrameRateIgnoredUntil);
        Assert.Empty(sim.Governor.DidNotHelp);
        sim.Governor.Reset();
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
    }

    [Fact]
    public void The_governor_ranks_unmeasured_players_as_the_median()
    {
        var g = new Governor();
        var light = Player(1, 40, triangles: 100_000);
        var heavy = Player(2, 40, triangles: 300_000);
        var unknown = Player(3, 60, triangles: 0, measured: false); // counts as 300k (median of two picks the upper)
        var step = Assert.Single(g.Step(At(T0, 30f, light, heavy, unknown), Medium).Steps);
        Assert.Equal(3u, step.Id);
    }

    [Theory]
    [InlineData(10f, false, true)]
    [InlineData(11.5f, false, true)]
    [InlineData(12.5f, false, false)]
    [InlineData(10f, true, true)]
    [InlineData(11f, true, false)]
    public void Near_has_a_margin_for_visible_players(float distance, bool hidden, bool near) =>
        Assert.Equal(near, NearRule.IsNear(distance, 10f, hidden));

    [Fact]
    public void Unmeasured_players_count_as_the_median()
    {
        var measured = new[] { Player(1, 10, triangles: 100), Player(2, 10, triangles: 300), Player(3, 10, triangles: 200) };
        var unknown = Player(4, 10, triangles: 0, measured: false);
        var median = ModFiles.Median(measured.Select(p => p.Triangles), 0);
        Assert.Equal(200, median);
        Assert.Equal(Governor.Score(measured[2], Pressure.FrameRate, 0, median),
            Governor.Score(unknown, Pressure.FrameRate, 0, median));
    }

    [Fact]
    public void Reset_forgets_everything()
    {
        var g = new Governor();
        g.Step(At(T0, 30f, Player(1, 40)), Medium);
        g.Reset();
        Assert.Equal(Governor.FirstCalm, g.CalmWait);
        Assert.Empty(g.DidNotHelp);
        Assert.Single(g.Step(At(T0.AddSeconds(1), 30f, Player(2, 40)), Medium).Steps);
    }

    [Theory]
    [InlineData(0, 9)]
    [InlineData(1, 18)]
    [InlineData(2, 36)]
    [InlineData(3, 63)]
    [InlineData(40, 63)]
    public void Backoff_doubles_up_to_the_cap(int round, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), Governor.Backoff(Governor.PauseFirstMinutes, Governor.PauseCapMinutes, round));

    // The edge of "near" (2026-12-11: those hidden just outside it walked back in and came back, 47 times an hour).

    private static Snapshot Near10(Snapshot s) => s with { NearRadius = 10f };

    [Fact]
    public void Players_at_the_edge_of_near_go_last()
    {
        var g = new Governor();
        var edgeHeavy = Player(1, 14, triangles: 900_000);
        var farLight = Player(2, 25, triangles: 0);
        var step = Assert.Single(g.Step(Near10(At(T0, 30f, edgeHeavy, farLight)), Medium).Steps);
        Assert.Equal(2u, step.Id);
    }

    [Fact]
    public void Without_a_near_radius_the_edge_counts_like_anywhere()
    {
        var g = new Governor();
        var edgeHeavy = Player(1, 14, triangles: 900_000);
        var farLight = Player(2, 25, triangles: 0);
        Assert.Equal(1u, Assert.Single(g.Step(At(T0, 30f, edgeHeavy, farLight), Medium).Steps).Id);
    }

    [Fact]
    public void With_nobody_further_out_the_edge_goes_too()
    {
        var g = new Governor();
        var step = Assert.Single(g.Step(Near10(At(T0, 30f, Player(1, 14), Player(2, 18))), Medium).Steps);
        Assert.True(step.Hide);
        Assert.Equal(2u, step.Id);
    }

    [Fact]
    public void Without_a_near_radius_someone_who_just_came_back_isnt_held()
    {
        var g = new Governor();
        var back = Player(1, 14, lastShown: T0.AddMinutes(-1));
        Assert.True(Assert.Single(g.Step(At(T0, 30f, back), Medium).Steps).Hide);
    }

    [Fact]
    public void With_only_they_go_someone_further_out_on_screen_is_waited_for_not_the_edge()
    {
        var g = new Governor();
        var onlyOut = new ViewRules(OutOfViewMode.Only, false, TimeSpan.Zero);
        var farOnScreen = Player(1, 30);
        var edgeBehind = Player(2, 14) with { InView = false, OutOfViewFor = TimeSpan.FromSeconds(10) };
        var outcome = g.Step(Near10(At(T0, 30f, farOnScreen, edgeBehind)), Medium, view: onlyOut);
        Assert.Empty(outcome.Steps);
        Assert.Contains("waiting until someone is out of view", outcome.Status);
    }

    [Fact]
    public void Memory_doesnt_stop_counting_while_the_edge_is_only_held()
    {
        var g = new Governor();
        var back = Player(1, 14, lastShown: T0);
        for (var i = 0; i < 60; i++)
        {
            var outcome = g.Step(Near10(WithMemory(At(T0.AddSeconds(i), 70f, back), (ulong)(7.6 * Gb))), Medium);
            Assert.Empty(outcome.Steps);
        }
        Assert.Equal(default, g.MemoryIgnoredUntil);
    }

    [Fact]
    public void At_the_edge_someone_who_just_came_back_stays_a_while()
    {
        // Came back "near you" a minute ago and stepped out to 14 y again.
        var g = new Governor();
        var back = Player(1, 14, lastShown: T0.AddMinutes(-1));
        var outcome = g.Step(Near10(At(T0, 30f, back)), Medium);
        Assert.Empty(outcome.Steps);
        Assert.Equal("Your game is struggling: the players left just came back close to you, so they stay a moment.", outcome.Status);
        var later = g.Step(Near10(At(T0.AddMinutes(1), 30f, back)), Medium);
        Assert.True(Assert.Single(later.Steps).Hide);
    }

    [Fact]
    public void Memory_hides_take_those_further_out_first_too()
    {
        var g = new Governor();
        var edgeBig = Player(1, 14, bytes: 900L << 20);
        var farSmall = Player(2, 30, bytes: 50L << 20);
        g.Step(Near10(WithMemory(At(T0, 70f, edgeBig, farSmall), (ulong)(7.5 * Gb))), Medium);
        var outcome = g.Step(Near10(WithMemory(At(T0 + Governor.MemoryPersist, 70f, edgeBig, farSmall), (ulong)(7.5 * Gb))), Medium);
        Assert.Equal(2u, Assert.Single(outcome.Steps).Id);
    }

    // What matters more while hiding brings little (Priority).

    /// <summary>
    /// The frame rate swings by 2 fps on its own, so every other hide seems to help. In 0.5.0 those stayed hidden after
    /// giving up, for nothing.
    /// </summary>
    [Theory]
    [InlineData(Priority.People, 12)] // twice the six judged together at most
    [InlineData(Priority.Balanced, 16)] // twice the eight judged together at 20 fps
    public void Giving_up_brings_back_everyone_hidden_for_the_frame_rate(Priority priority, int hides)
    {
        var sim = new Sim(60) { Priority = priority };
        var notes = new List<string>();
        for (var i = 0; i < 200 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            notes.AddRange(sim.Second(Swing(i)).Notes);
        var note = Assert.Single(notes).Replace(',', '.');
        Assert.StartsWith($"{hides} hides together: 20.0 to 20.0 fps. That isn't enough", note);
        Assert.EndsWith("for 9 minutes and everyone hidden for it comes back.", note);
        Assert.Equal(hides, sim.Log.Count(l => l.Step.Hide));
        for (var i = 0; i < 200; i++)
            sim.Second(20f);
        Assert.Empty(sim.Hidden);
        Assert.All(sim.Log.Where(l => !l.Step.Hide), l => Assert.Equal("hiding gained too little", l.Step.Why));
    }

    [Theory]
    [InlineData(Priority.People)]
    [InlineData(Priority.Balanced)]
    public void Giving_up_on_the_frame_rate_leaves_those_hidden_for_memory(Priority priority)
    {
        // Memory is over the limit of 93% until three are hidden (each frees 200 MB), and stays 3 points under it.
        var sim = new Sim(30) { Priority = priority };
        for (var i = 0; i < 60 && sim.Hidden.Count < 3; i++)
            sim.Second(60f, (ulong)(7.9 * Gb) - (ulong)sim.Hidden.Count * (200UL << 20));
        var forMemory = sim.Hidden.ToHashSet();
        Assert.Equal(3, forMemory.Count);
        // Then the frame rate falls, and hiding doesn't lift it.
        for (var i = 0; i < 40; i++)
            sim.Second(30f, (ulong)(7.2 * Gb));
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Equal(7, sim.Hidden.Count);
        // Once memory has room, those four come back, not the three.
        for (var i = 0; i < 60; i++)
            sim.Second(30f, 4 * Gb);
        Assert.Equal(forMemory.Order(), sim.Hidden.Order());
    }

    /// <summary>
    /// Three hides that bring little, the frame rate at the target for a while, then another one: a frame rate that
    /// hovers around the target must not start over each time, or useless hiding would never end.
    /// </summary>
    [Theory]
    [InlineData(Priority.FrameRate, 12, false)]
    [InlineData(Priority.Balanced, 12, true)]
    [InlineData(Priority.People, 12, true)]
    [InlineData(Priority.Balanced, 40, false)]
    [InlineData(Priority.People, 40, false)]
    public void A_short_time_at_the_target_doesnt_wipe_the_misses(Priority priority, int held, bool givesUp)
    {
        var sim = new Sim(60) { Priority = priority };
        for (var i = 0; i < 18; i++)
            sim.Second(44.9f);
        Assert.Equal(3, sim.Hidden.Count);
        for (var i = 0; i < held; i++)
            sim.Second(45.1f);
        for (var i = 0; i < 8; i++)
            sim.Second(44.9f);
        Assert.Equal(givesUp, sim.Governor.FrameRateIgnoredUntil != default);
    }

    [Theory]
    [InlineData(Priority.People, 6)]
    [InlineData(Priority.Balanced, 8)]
    [InlineData(Priority.FrameRate, 8)]
    public void At_a_low_frame_rate_people_first_gives_up_sooner(Priority priority, int hides)
    {
        var sim = new Sim(60) { Priority = priority };
        for (var i = 0; i < 100 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(20f);
        Assert.Equal(hides, sim.Log.Count(l => l.Step.Hide));
    }

    [Theory]
    [InlineData(Priority.People, 50f, true)] // 5 fps above the target of 45
    [InlineData(Priority.Balanced, 50f, false)]
    [InlineData(Priority.FrameRate, 50f, false)]
    [InlineData(Priority.People, 48f, false)]
    [InlineData(Priority.Balanced, 52f, true)]
    [InlineData(Priority.FrameRate, 52f, true)]
    public void People_first_brings_people_back_with_less_room(Priority priority, float fps, bool back)
    {
        var sim = new Sim(20) { Priority = priority };
        sim.Second(40f);
        Assert.Single(sim.Hidden);
        for (var i = 0; i < 60; i++)
            sim.Second(fps);
        Assert.Equal(back ? 0 : 1, sim.Hidden.Count);
    }

    [Theory]
    [InlineData(Priority.People)]
    [InlineData(Priority.Balanced)]
    public void The_cost_alone_carries_on_only_once(Priority priority)
    {
        var g = Stayed(600);
        var (notes, hidden, _) = Crowd(g, 600, 200, priority: priority);
        Assert.Single(notes, CarriesOn);
        var giveUp = Assert.Single(notes, n => n.Contains("isn't enough"));
        Assert.EndsWith("and everyone hidden for it comes back.", giveUp);
        Assert.Empty(hidden);
    }

    /// <summary>Where hiding clearly helps, the priority changes nothing: the target is reached and held with the same players.</summary>
    [Theory]
    [InlineData(Priority.People)]
    [InlineData(Priority.Balanced)]
    [InlineData(Priority.FrameRate)]
    public void Hiding_that_helps_goes_on_with_every_priority(Priority priority)
    {
        var sim = new Sim(40) { Priority = priority };
        for (var i = 0; i < 600; i++)
            sim.Second(hidden => 30f + 1f * hidden);
        Assert.Equal(15, sim.Hidden.Count);
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
    }

    // What a player costs over the stay (2026-12-11: three hides at a time looked like no help 16 times in 21).

    /// <summary>
    /// A stay where frame time is 5 ms plus 0.5 ms a drawn player, 10 to 30 drawn, always above the target (45 of a
    /// best of 120), so nobody is hidden yet; <paramref name="fps"/> replaces that frame rate.
    /// </summary>
    private static Governor Stayed(int seconds, Func<int, int, float>? fps = null)
    {
        var g = new Governor();
        for (var i = 0; i < seconds; i++)
        {
            var drawn = 10 + i % 21;
            var players = Enumerable.Range(1, drawn).Select(id => Player((uint)id, 50)).ToArray();
            var rate = fps?.Invoke(i, drawn) ?? (float)(1000.0 / (5 + 0.5 * drawn));
            Assert.Empty(g.Step(new Snapshot(T0.AddSeconds(i), rate, 120f, 4 * Gb, 8 * Gb, players), Medium).Steps);
        }
        return g;
    }

    /// <summary>
    /// Then a crowd of 60 at 30 fps (or <paramref name="fps"/> by second): hiding one at a time shows nothing within the
    /// check. Returns the notes, who is hidden at the end and every step.
    /// </summary>
    private static (List<string> Notes, HashSet<uint> Hidden, List<Step> Steps) Crowd(Governor g, int fromSecond, int seconds, Func<int, float>? fps = null, Priority priority = Priority.FrameRate)
    {
        var hidden = new HashSet<uint>();
        var notes = new List<string>();
        var steps = new List<Step>();
        for (var i = 0; i < seconds; i++)
        {
            var players = Enumerable.Range(1, 60).Select(id => Player((uint)id, 50, hidden: hidden.Contains((uint)id))).ToArray();
            var outcome = g.Step(new Snapshot(T0.AddSeconds(fromSecond + i), fps?.Invoke(i) ?? 30f, 120f, 4 * Gb, 8 * Gb, players), Medium, priority: priority);
            notes.AddRange(outcome.Notes);
            steps.AddRange(outcome.Steps);
            foreach (var step in outcome.Steps)
            {
                if (step.Hide)
                    hidden.Add(step.Id);
                else
                    hidden.Remove(step.Id);
            }
        }
        return (notes, hidden, steps);
    }

    private static bool CarriesOn(string note) => note.Contains("but here each player costs about") && note.EndsWith("so it carries on.");

    [Fact]
    public void A_clear_cost_carries_on_while_hides_now_and_then_show_a_real_rise()
    {
        // Every 54 s one check catches a rise of 2 fps (in a crowd some do); the rest show nothing.
        var g = Stayed(600);
        Assert.Equal(0.5, g.Cost.PerPlayerMs!.Value, 1);
        var (notes, hidden, _) = Crowd(g, 600, 200, i => i > 0 && i % 54 == 0 ? 32f : 30f);
        Assert.Equal(default, g.FrameRateIgnoredUntil);
        Assert.True(notes.Count(CarriesOn) > Insistence.Of(Priority.FrameRate).CarryOn);
        Assert.True(hidden.Count >= 30);
    }

    /// <summary>
    /// The slowdown has another cause, but every other hide seems to help by chance. Judged all together, the cost may
    /// overrule that once, not again and again until everyone is hidden.
    /// </summary>
    [Fact]
    public void All_hides_together_carry_on_by_the_cost_only_once()
    {
        var g = Stayed(600);
        var (notes, _, steps) = Crowd(g, 600, 146, i => Swing(i, 30f));
        Assert.Equal(2, notes.Count);
        Assert.StartsWith("12 hides together", notes[0]);
        Assert.True(CarriesOn(notes[0]));
        Assert.StartsWith("12 hides together", notes[1]);
        // Those that seemed to help stay with this priority anyway; the cost says what they are worth.
        Assert.EndsWith("and those that didn't help on their own come back, with the 6 hidden before on what a player costs here. "
                        + "The other 12 stay hidden: without them it would be about 25 fps.", notes[1]);
        Assert.Equal(12, g.DidNotHelp.Count + steps.Count(s => !s.Hide));
    }

    [Fact]
    public void Hides_that_helped_together_renew_that()
    {
        // Carried on after 72 s; then four hides that bring 0.6 fps each; then it swings again.
        var g = Stayed(600);
        var (notes, _, _) = Crowd(g, 600, 170, i => i is > 72 and <= 96 ? 30f + 0.1f * (i - 72) : Swing(i, 30f));
        Assert.Equal(3, notes.Count);
        Assert.True(CarriesOn(notes[0]));
        Assert.EndsWith("That helps, so it carries on.", notes[1]);
        Assert.True(CarriesOn(notes[2]));
        Assert.Equal(default, g.FrameRateIgnoredUntil);
    }

    /// <summary>
    /// The line is learned over the stay and barely moves when the frame rate stays low for another reason: twice in
    /// a row at most, then it gives up as before, and those hidden on the cost come back too.
    /// </summary>
    [Fact]
    public void Without_a_real_rise_the_cost_carries_on_twice_and_then_all_come_back()
    {
        var g = Stayed(600);
        var (notes, _, steps) = Crowd(g, 600, 80);
        Assert.Equal(Insistence.Of(Priority.FrameRate).CarryOn, notes.Count(CarriesOn));
        Assert.True(g.FrameRateIgnoredUntil > T0.AddSeconds(600));
        var giveUp = Assert.Single(notes, n => n.Contains("isn't enough"));
        Assert.EndsWith("and they come back, with the 8 hidden before on what a player costs here.", giveUp);
        // Four judged last, eight carried on: back already, or waiting their turn.
        Assert.True(g.DidNotHelp.Count + steps.Count(s => !s.Hide) >= 12);
    }

    [Fact]
    public void After_giving_up_those_hidden_on_the_cost_come_back_one_by_one()
    {
        var g = Stayed(600);
        var (_, hidden, steps) = Crowd(g, 600, 220);
        var returns = steps.Where(s => !s.Hide).ToList();
        Assert.True(returns.Count >= 12);
        Assert.All(returns, r => Assert.Equal("hiding gained too little", r.Why));
        Assert.Empty(hidden);
    }

    /// <summary>
    /// A crowd of 60 where a drawn player costs 0.6 ms, until something else keeps the frame rate at 43 fps, 2 under the
    /// target: from 17 hidden on, hiding more shows nothing.
    /// </summary>
    private static float UpTo43(int hidden) => (float)Math.Min(43, 1000 / (1000.0 / 30 - 0.6 * hidden));

    /// <summary>Runs until it gives up; returns the note that says so.</summary>
    private static string RunUntilGivenUp(Sim sim, Func<int, float> fps, ulong usage = 4 * Gb)
    {
        for (var i = 0; i < 2000; i++)
        {
            var notes = sim.Second(fps(sim.Hidden.Count), usage).Notes;
            if (notes.SingleOrDefault(n => n.Contains("isn't enough")) is { } note)
                return note.Replace(',', '.');
        }
        throw new InvalidOperationException("Never gave up.");
    }

    /// <summary>
    /// At a party on 2026-12-27 the last 4 hides brought nothing at 29 fps, one under the target, so all 70 came back, and
    /// the frame rate fell to 18 for 36 minutes. Those before them stay hidden now.
    /// </summary>
    [Theory]
    [InlineData(Priority.People)]
    [InlineData(Priority.Balanced)]
    [InlineData(Priority.FrameRate)]
    public void When_only_the_last_hides_bring_nothing_the_others_stay_hidden(Priority priority)
    {
        // People walk by for six minutes first, so what one costs is clear. Nobody can be hidden yet.
        var sim = new Sim(60) { Priority = priority, Shape = p => p with { Keep = Keep.Friend } };
        for (var i = 0; i < 360; i++)
        {
            var drawn = 40 + i % 21;
            sim.Shape = p => p with { Keep = Keep.Friend, Drawn = p.Id <= drawn };
            sim.Second((float)(1000 / (1000.0 / 30 - 0.6 * (60 - drawn))));
        }
        Assert.Equal(0.6, sim.Governor.Cost.PerPlayerMs!.Value, 1);
        Assert.Empty(sim.Hidden);
        sim.Shape = p => p;
        var note = RunUntilGivenUp(sim, UpTo43);
        var before = sim.Hidden.Count;
        Assert.Matches(@"for 9 minutes and (they|those that didn't help on their own) come back.*\. The other \d+ stay hidden: without them it would be about 3\d fps\.$", note);
        var statuses = new List<string>();
        for (var i = 0; i < 480; i++)
            statuses.Add(sim.Second(UpTo43).Status);
        // Only the last few came back, one at a time, and the frame rate held.
        Assert.InRange(sim.Hidden.Count, 14, before - 4);
        Assert.InRange(UpTo43(sim.Hidden.Count), 40f, 43f);
        Assert.StartsWith("Hiding more didn't lift the frame rate, so nobody else is hidden for now.", statuses[^1]);
    }

    /// <summary>Where players clearly cost frame rate, the pause doesn't double: hiding will help again.</summary>
    [Fact]
    public void With_a_clear_cost_every_pause_is_the_first_one()
    {
        var clear = Stayed(600);
        var (notes, _, _) = Crowd(clear, 600, 3000);
        var pauses = notes.Where(n => n.Contains("isn't enough")).ToList();
        Assert.True(pauses.Count >= 3);
        Assert.All(pauses, n => Assert.Contains("doesn't count for 9 minutes", n));

        // The frame rate never moves, so nothing says what a player costs.
        var (others, _, _) = Crowd(new Governor(), 0, 4500);
        Assert.Equal(["9", "18", "36"], others.Where(n => n.Contains("isn't enough")).Take(3).Select(n => n.Split("count for ")[1].Split(' ')[0]));
    }

    /// <summary>Gives up at 20 fps on 16 hides that only seemed to help now and then, before a player's cost is clear.</summary>
    private static Sim GivenUpAt20(Priority priority = Priority.Balanced)
    {
        var sim = new Sim(60) { Priority = priority };
        for (var i = 0; i < 200 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i));
        Assert.Null(sim.Governor.Cost.PerPlayerMs);
        return sim;
    }

    private static int Back(Sim sim) => sim.Log.Count(l => !l.Step.Hide);

    /// <summary>Runs at 20 fps until this many came back.</summary>
    private static void UntilBack(Sim sim, int back, float fps = 20f)
    {
        for (var i = 0; i < 200 && Back(sim) < back; i++)
            sim.Second(fps);
        Assert.Equal(back, Back(sim));
    }

    /// <summary>The note that stops the returns within this time at this frame rate, or null.</summary>
    private static string? StopNote(Sim sim, float fps, int seconds = 30, ulong usage = 4 * Gb)
    {
        for (var i = 0; i < seconds; i++)
        {
            if (sim.Second(fps, usage).Notes.SingleOrDefault(n => n.Contains("came back:")) is { } note)
                return note.Replace(',', '.');
        }
        return null;
    }

    [Theory]
    [InlineData(3.5f, true)]
    [InlineData(3.3f, false)] // the frame rate wobbles that much on its own
    public void A_fall_while_people_come_back_keeps_the_rest_hidden(float loss, bool stops)
    {
        var sim = GivenUpAt20();
        UntilBack(sim, 5);
        var note = StopNote(sim, 20f - loss);
        Assert.Equal(stops, sim.Governor.FrameRateIgnoredUntil <= sim.Now);
        if (!stops)
        {
            Assert.Null(note);
            Assert.NotEmpty(sim.Governor.DidNotHelp);
            return;
        }
        // One more came back until ten seconds without anyone loading in had shown it.
        Assert.Equal("6 came back: 20.0 to 16.5 fps. So hiding seems to help: the other 10 stay hidden, and the frame rate counts again.".Replace(',', '.'), note);
        Assert.Equal(6, Back(sim));
        // Nobody else comes back, and hiding goes on once the last one has loaded in. That isn't back and forth.
        Assert.Empty(sim.Governor.DidNotHelp);
        var log = sim.Log.Count;
        for (var i = 0; i < 30; i++)
            sim.Second(20f - loss);
        Assert.NotEmpty(sim.Log.Skip(log));
        Assert.All(sim.Log.Skip(log), l => Assert.True(l.Step.Hide));
        Assert.Equal(Governor.FirstCalm, sim.Governor.CalmWait);
    }

    /// <summary>With only four back, it is something else, however far the frame rate falls.</summary>
    [Fact]
    public void A_fall_isnt_judged_before_five_are_back()
    {
        var sim = GivenUpAt20();
        UntilBack(sim, 4);
        while (Back(sim) < 5)
            Assert.Empty(sim.Second(10f).Notes);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.StartsWith("5 came back", StopNote(sim, 10f, 9));
    }

    /// <summary>Everyone who comes back loads in with a short dip: that says nothing about hiding.</summary>
    [Fact]
    public void Loading_dips_while_people_come_back_arent_a_fall()
    {
        var sim = GivenUpAt20();
        var shown = DateTime.MinValue;
        for (var i = 0; i < 300 && sim.Hidden.Count > 0; i++)
        {
            if (sim.Log.LastOrDefault(l => !l.Step.Hide) is { Step: not null } last)
                shown = last.When;
            Assert.Empty(sim.Second(sim.Now - shown < TimeSpan.FromSeconds(5) ? 8f : 20f).Notes);
        }
        Assert.Empty(sim.Hidden);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
    }

    /// <summary>One bad second isn't a fall.</summary>
    [Fact]
    public void One_bad_second_while_people_come_back_changes_nothing()
    {
        var sim = GivenUpAt20();
        UntilBack(sim, 6);
        for (var i = 0; i < 7; i++)
            sim.Second(20f);
        Assert.Empty(sim.Second(8f).Notes);
        Assert.Null(StopNote(sim, 20f));
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
    }

    /// <summary>
    /// After the window was minimised, the 10-second frame rate is 0 until there are 10 seconds again. That is neither a
    /// fall nor a frame rate to measure one from.
    /// </summary>
    [Fact]
    public void A_steady_frame_rate_not_known_yet_is_no_fall()
    {
        var sim = GivenUpAt20();
        UntilBack(sim, 6);
        for (var i = 0; i < 5; i++)
            sim.Second((float?)null);
        sim.Steady = 0f;
        Assert.Null(StopNote(sim, 20f, 8));
        sim.Steady = null;
        Assert.Null(StopNote(sim, 20f));
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
    }

    [Fact]
    public void Given_up_on_right_after_the_window_was_minimised_a_fall_still_counts()
    {
        var sim = new Sim(60) { Steady = 0f };
        for (var i = 0; i < 200 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i));
        for (var i = 0; i < 100 && Back(sim) < 5; i++)
            sim.Second(20f);
        sim.Steady = null;
        Assert.Contains("came back", StopNote(sim, 14f));
    }

    /// <summary>The same while full graphics memory holds everyone: the last known frame rate stays the one to fall from.</summary>
    [Fact]
    public void Minimised_before_the_first_return_a_fall_still_counts()
    {
        const ulong full = (ulong)(7.2 * Gb);
        var sim = new Sim(60);
        for (var i = 0; i < 200 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i), full);
        sim.Steady = 20f;
        sim.Second(20f, full);
        sim.Steady = 0f;
        sim.Second(20f, full);
        Assert.Equal(0, Back(sim));
        UntilBack(sim, 5);
        Assert.Contains("came back: 20.0 to", StopNote(sim, 14f));
    }

    /// <summary>Graphics memory held everyone for minutes while the frame rate fell: nobody was back, so it wasn't them.</summary>
    [Fact]
    public void A_fall_before_the_first_return_isnt_theirs()
    {
        const ulong full = (ulong)(7.2 * Gb);
        var sim = new Sim(60);
        for (var i = 0; i < 200 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i), full);
        sim.Steady = 15f;
        for (var i = 0; i < 60; i++)
            sim.Second(15f, full);
        Assert.Equal(0, Back(sim));
        for (var i = 0; i < 250 && sim.Hidden.Count > 0; i++)
            Assert.Empty(sim.Second(15f).Notes);
        Assert.Empty(sim.Hidden);
    }

    [Fact]
    public void A_fall_while_people_come_back_leaves_those_hidden_for_memory_to_come_back()
    {
        // Two hides that freed nothing: they come back whatever the frame rate says.
        var sim = new Sim(60);
        for (var i = 0; i < 16; i++)
            sim.Second(60f, (ulong)(7.9 * Gb));
        for (var i = 0; i < 6 && sim.Governor.MemoryIgnoredUntil == default; i++)
            sim.Second(44f, (ulong)(7.9 * Gb));
        Assert.True(sim.Governor.MemoryIgnoredUntil > sim.Now);
        var forMemory = sim.Governor.DidNotHelp.ToHashSet();
        Assert.Equal(2, forMemory.Count);
        for (var i = 0; i < 300 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i), (ulong)(7.9 * Gb));
        // Memory gets room only now, and those furthest away come back last: these two are among them.
        for (var i = 0; i < 400 && sim.Governor.FrameRateIgnoredUntil > sim.Now; i++)
            sim.Second(20f - 0.8f * sim.Log.Count(l => !l.Step.Hide), 4 * Gb);
        Assert.Equal(forMemory.Except(sim.Log.Where(l => !l.Step.Hide).Select(l => l.Step.Id)).Order(), sim.Governor.DidNotHelp.Order());
        Assert.NotEmpty(sim.Governor.DidNotHelp);
    }

    [Fact]
    public void Returns_from_before_a_break_dont_count_as_a_fall()
    {
        var sim = GivenUpAt20();
        for (var i = 0; i < 60; i++)
            sim.Second(20f);
        sim.Governor.Pause();
        Assert.Empty(sim.Second(10f).Notes);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
    }

    [Fact]
    public void Without_a_clear_cost_a_few_hides_that_show_nothing_still_stop_it()
    {
        // The frame rate went its own way during the stay.
        var g = Stayed(600, (i, _) => 46f + i * 7919 % 17);
        Assert.Null(g.Cost.PerPlayerMs);
        Crowd(g, 600, 30);
        Assert.True(g.FrameRateIgnoredUntil > T0.AddSeconds(600));
    }

    [Fact]
    public void A_cost_too_small_for_the_bar_still_stops_it()
    {
        // 0.1 ms a player: four bring 0.4 ms, about 0.4 fps at 30, under the bar of 1.7.
        var g = Stayed(600, (_, drawn) => (float)(1000.0 / (15 + 0.1 * drawn)));
        Assert.Equal(0.1, g.Cost.PerPlayerMs!.Value, 2);
        Crowd(g, 600, 30);
        Assert.True(g.FrameRateIgnoredUntil > T0.AddSeconds(600));
    }

    [Fact]
    public void Seconds_at_the_best_or_while_someone_loads_in_dont_teach_the_cost()
    {
        var g = new Governor();
        var p = Player(1, 50);
        g.Step(new Snapshot(T0, 119f, 120f, 4 * Gb, 8 * Gb, [p]), Medium);
        Assert.Equal(0, g.Cost.Seconds);
        g.Step(new Snapshot(T0.AddSeconds(1), 60f, 120f, 4 * Gb, 8 * Gb, [p]), Medium);
        Assert.Equal(1, g.Cost.Seconds);
        // Someone becomes your target and comes back: the next seconds are their loading.
        var kept = Player(2, 50, hidden: true, keep: Keep.Target);
        g.Step(new Snapshot(T0.AddSeconds(2), 60f, 120f, 4 * Gb, 8 * Gb, [p, kept]), Medium);
        g.Step(new Snapshot(T0.AddSeconds(3), 60f, 120f, 4 * Gb, 8 * Gb, [p, kept with { Hidden = false, Drawn = true }]), Medium);
        Assert.Equal(1, g.Cost.Seconds);
    }

    [Fact]
    public void A_new_place_forgets_the_cost()
    {
        var g = Stayed(FrameCost.MinSeconds);
        Assert.NotNull(g.Cost.PerPlayerMs);
        g.Pause();
        Assert.NotNull(g.Cost.PerPlayerMs);
        g.Reset();
        Assert.Equal(0, g.Cost.Seconds);
    }


    /// <summary>
    /// Gives up at 30 fps on hides that bring nothing, with this many hidden before them who did what they were for (the
    /// target held for 30 seconds since); a drawn player costs 0.5 ms here. Returns the note.
    /// </summary>
    private static (Sim Sim, string Note) GivenUpWithOthers(Priority priority, int others)
    {
        var sim = new Sim(60) { Priority = priority, Best = 120f };
        // People walk by first, so what one costs is clear: 60 drawn are 44.9 fps, 0.1 under the target.
        for (var i = 0; i < 1200; i++)
        {
            var drawn = 40 + i % 21;
            sim.Shape = p => p with { Keep = Keep.Friend, Drawn = p.Id <= drawn };
            sim.Second((float)(1000 / (1000 / 44.9 - 0.5 * (60 - drawn))));
        }
        sim.Shape = p => p;
        for (var i = 0; i < 1000 && sim.Hidden.Count < others; i++)
        {
            sim.Second(44.9f);
            // Every two hides the target is reached and held, but without room to bring anyone back.
            for (var held = 0; held < 40 && sim.Hidden.Count % 2 == 0; held++)
                sim.Second(46f);
        }
        Assert.Equal(others, sim.Hidden.Count);
        return (sim, RunUntilGivenUp(sim, _ => 30f));
    }

    /// <summary>What those hidden before must be worth together to stay (<see cref="Insistence.StayWorth"/>).</summary>
    [Theory]
    [InlineData(Priority.Balanced, 2, 0.5f, 1.6f, false)]
    [InlineData(Priority.Balanced, 6, 1.8f, 3.3f, true)]
    [InlineData(Priority.People, 6, 1.8f, 3.3f, false)]
    [InlineData(Priority.People, 12, 3.5f, 5f, true)]
    public void The_others_stay_only_if_they_are_worth_enough_together(Priority priority, int others, float from, float to, bool stay)
    {
        var (sim, note) = GivenUpWithOthers(priority, others);
        Assert.InRange(30f - sim.Governor.Cost.AfterShowing(30f, others)!.Value, from, to);
        if (stay)
            Assert.Contains($"The other {others} stay hidden", note);
        else
            Assert.EndsWith("and everyone hidden for it comes back.", note);
        for (var i = 0; i < 300; i++)
            sim.Second(30f);
        Assert.Equal(stay ? others : 0, sim.Hidden.Count);
    }

    /// <summary>With "Frame rate" the others stay anyway, but nothing is claimed about them when they are worth little.</summary>
    [Fact]
    public void Frame_rate_first_keeps_the_others_without_claiming_they_are_worth_it()
    {
        var (sim, note) = GivenUpWithOthers(Priority.FrameRate, 2);
        Assert.DoesNotContain("stay hidden", note);
        for (var i = 0; i < 300; i++)
            sim.Second(30f);
        Assert.Equal(2, sim.Hidden.Count);
    }

    /// <summary>The returns after the last giving up count, not those after the one before.</summary>
    [Fact]
    public void Every_giving_up_counts_its_own_returns()
    {
        var sim = GivenUpAt20();
        while (sim.Governor.FrameRateIgnoredUntil > sim.Now)
            sim.Second(20f);
        Assert.Empty(sim.Hidden);
        for (var i = 0; i < 200 && sim.Governor.FrameRateIgnoredUntil <= sim.Now; i++)
            sim.Second(Swing(i));
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        // Too few are back from this one yet (one in the second it gave up): whatever pulls the frame rate down, it isn't them.
        var earlier = Back(sim) - 1;
        while (Back(sim) < earlier + 5)
            Assert.Empty(sim.Second(12f).Notes);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.NotEmpty(sim.Governor.DidNotHelp);
    }

    /// <summary>Everyone is back already: a later fall is no reason to start over before the pause ends.</summary>
    [Fact]
    public void A_fall_after_everyone_is_back_doesnt_end_the_pause()
    {
        var sim = GivenUpAt20();
        for (var i = 0; i < 300 && sim.Hidden.Count > 0; i++)
            sim.Second(20f);
        Assert.Empty(sim.Hidden);
        for (var i = 0; i < 60; i++)
            Assert.Empty(sim.Second(12f).Notes);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Empty(sim.Hidden);
    }

    /// <summary>A fall is measured from the 10-second frame rate at giving up, not from the 3 seconds that were judged.</summary>
    [Theory]
    [InlineData(24f, 20.5f, true)] // it was just swinging down when it gave up: the steady one fell by 3.5
    [InlineData(16f, 16f, false)] // just swinging up: nothing fell
    public void A_fall_is_measured_from_the_steady_frame_rate_at_giving_up(float steady, float later, bool stops)
    {
        var g = new Governor();
        var hidden = new HashSet<uint>();
        var now = T0;
        var back = 0;
        var fps = 20f;
        void Second(float steadyFps)
        {
            var players = Enumerable.Range(1, 60).Select(i => Player((uint)i, 20 + i * 5, hidden: hidden.Contains((uint)i))).ToArray();
            var outcome = g.Step(new Snapshot(now, fps, 80f, 4 * Gb, 8 * Gb, players, SteadyFps: steadyFps), Medium);
            foreach (var step in outcome.Steps)
            {
                if (step.Hide)
                    hidden.Add(step.Id);
                else if (hidden.Remove(step.Id))
                    back++;
            }
            now += TimeSpan.FromSeconds(1);
        }
        for (var i = 0; i < 200 && g.FrameRateIgnoredUntil == default; i++)
            Second(steady);
        for (var i = 0; i < 100 && back < 5; i++)
            Second(steady);
        Assert.Equal(5, back);
        fps = later;
        for (var i = 0; i < 30 && g.FrameRateIgnoredUntil > now; i++)
            Second(later);
        Assert.Equal(stops, g.FrameRateIgnoredUntil <= now);
    }

    /// <summary>Those hidden for memory in vain come back too, but say nothing about hiding for the frame rate.</summary>
    [Fact]
    public void Only_returns_of_those_hidden_for_the_frame_rate_count_toward_a_fall()
    {
        // Memory picks the two nearest, since their textures are by far the largest; they come back first.
        var sim = new Sim(60) { Shape = p => p.Id <= 2 ? p with { Bytes = 4L << 30 } : p };
        for (var i = 0; i < 16; i++)
            sim.Second(60f, (ulong)(7.9 * Gb));
        for (var i = 0; i < 6 && sim.Governor.MemoryIgnoredUntil == default; i++)
            sim.Second(44f, (ulong)(7.9 * Gb));
        Assert.Equal([1u, 2u], sim.Governor.DidNotHelp.Order());
        for (var i = 0; i < 300 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i), (ulong)(7.9 * Gb));
        UntilBack(sim, 5);
        Assert.DoesNotContain(1u, sim.Hidden);
        Assert.DoesNotContain(2u, sim.Hidden);
        // Five are back, but only three of them had been hidden for the frame rate.
        while (Back(sim) < 7)
            Assert.Empty(sim.Second(12f).Notes);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.StartsWith("5 came back", StopNote(sim, 12f, 9));
    }

    /// <summary>Once the pause is over, a fall says nothing about those who came back minutes ago.</summary>
    [Fact]
    public void Returns_are_no_longer_watched_once_the_frame_rate_counts_again()
    {
        var sim = GivenUpAt20();
        for (var i = 0; i < 100 && sim.Hidden.Count > 10; i++)
            sim.Second(20f);
        // Six are back; then graphics memory is too full for the other ten until the pause is over.
        while (sim.Governor.FrameRateIgnoredUntil > sim.Now)
            sim.Second(20f, (ulong)(7.2 * Gb));
        sim.Second(20f, (ulong)(7.2 * Gb));
        Assert.Equal(10, sim.Governor.DidNotHelp.Count);
        // At the target nobody new is hidden, and memory lets nobody back.
        sim.Steady = 12f;
        Assert.Null(StopNote(sim, 12f, 20, (ulong)(7.2 * Gb)));
        Assert.Equal(10, sim.Governor.DidNotHelp.Count(sim.Hidden.Contains));
    }

    /// <summary>
    /// Given up on before the cost was clear, with memory too full to bring anyone back; the next time the cost is clear.
    /// Then those from the first time stay too, as the note says.
    /// </summary>
    [Fact]
    public void Being_worth_it_together_overrules_an_earlier_verdict()
    {
        const ulong full = (ulong)(7.2 * Gb); // under the limit, but without room for returns
        var sim = new Sim(60) { Best = 120f };
        for (var i = 0; i < 200 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i), full);
        Assert.Null(sim.Governor.Cost.PerPlayerMs);
        var first = sim.Governor.DidNotHelp.ToHashSet();
        Assert.Equal(16, first.Count);
        // During the pause some of the others come and go: now it's clear what one costs.
        for (var i = 0; sim.Governor.FrameRateIgnoredUntil > sim.Now; i++)
        {
            var gone = i % 30;
            sim.Shape = p => p.Id <= gone ? p with { Drawn = false } : p;
            sim.Second((float)(1000 / (50 - 0.6 * gone)), full);
        }
        sim.Shape = p => p;
        Assert.Equal(16, sim.Hidden.Count);
        Assert.NotNull(sim.Governor.Cost.PerPlayerMs);
        var note = RunUntilGivenUp(sim, _ => 20f, full);
        Assert.Contains("The other 16 stay hidden", note);
        Assert.Empty(first.Intersect(sim.Governor.DidNotHelp));
        for (var i = 0; i < 300; i++)
            sim.Second(20f);
        Assert.Equal(first.Order(), sim.Hidden.Order());
    }

    /// <summary>That is about the frame rate only: those hidden for memory in vain still come back.</summary>
    [Fact]
    public void Being_worth_it_together_doesnt_keep_those_hidden_for_memory_in_vain()
    {
        const ulong high = (ulong)(7.9 * Gb);
        var sim = new Sim(60) { Best = 120f };
        for (var i = 0; i < 400; i++)
        {
            var drawn = 40 + i % 21;
            sim.Shape = p => p with { Keep = Keep.Friend, Drawn = p.Id <= drawn };
            sim.Second((float)(1000 / (1000.0 / 30 - 0.6 * (60 - drawn))));
        }
        sim.Shape = p => p;
        for (var i = 0; i < 40 && sim.Governor.MemoryIgnoredUntil == default; i++)
            sim.Second(46f, high);
        var forMemory = sim.Governor.DidNotHelp.ToHashSet();
        Assert.Equal(2, forMemory.Count);
        var note = RunUntilGivenUp(sim, UpTo43, high);
        Assert.Contains("stay hidden: without them", note);
        for (var i = 0; i < 300; i++)
            sim.Second(UpTo43);
        Assert.Empty(forMemory.Intersect(sim.Hidden));
        Assert.NotEmpty(sim.Hidden);
    }

    /// <summary>Not worth it, so nothing is overruled: those the first try showed to be useless still come back.</summary>
    [Fact]
    public void Without_a_clear_cost_an_earlier_verdict_stands()
    {
        const ulong full = (ulong)(7.2 * Gb);
        var sim = new Sim(60) { Priority = Priority.FrameRate };
        RunUntilGivenUp(sim, _ => 20f, full);
        var first = sim.Governor.DidNotHelp.ToHashSet();
        Assert.Equal(8, first.Count);
        while (sim.Governor.FrameRateIgnoredUntil > sim.Now)
            sim.Second(20f, full);
        RunUntilGivenUp(sim, _ => 20f, full);
        Assert.Null(sim.Governor.Cost.PerPlayerMs);
        Assert.Equal(16, sim.Governor.DidNotHelp.Count);
        for (var i = 0; i < 300; i++)
            sim.Second(20f);
        Assert.Empty(sim.Hidden);
    }

    /// <summary>The returns are watched with every priority, and also when the others stay because they are worth it.</summary>
    [Theory]
    [InlineData(Priority.People)]
    [InlineData(Priority.Balanced)]
    [InlineData(Priority.FrameRate)]
    public void A_fall_while_people_come_back_counts_with_every_priority(Priority priority)
    {
        var sim = GivenUpAt20(priority);
        UntilBack(sim, 5);
        var note = StopNote(sim, 14f)!;
        Assert.Matches("^[56] came back", note);
        Assert.Matches(@"the other \d+ stay hidden", note);
        Assert.Empty(sim.Governor.DidNotHelp);
        Assert.True(sim.Governor.FrameRateIgnoredUntil <= sim.Now);
    }

    [Fact]
    public void A_fall_counts_too_when_the_others_were_worth_it()
    {
        var (sim, note) = GivenUpWithOthers(Priority.Balanced, 6);
        Assert.Contains("The other 6 stay hidden", note);
        UntilBack(sim, 5, 30f);
        var waiting = sim.Governor.DidNotHelp.Count;
        var fall = StopNote(sim, 20f)!;
        Assert.Matches("^[56] came back", fall);
        waiting -= Back(sim) - 5;
        Assert.InRange(waiting, 1, 10);
        Assert.Contains($"the other {waiting} stay hidden", fall);
        // The next one may already be hidden in the same second.
        Assert.InRange(sim.Hidden.Count, 6 + waiting, 7 + waiting);
        Assert.Empty(sim.Governor.DidNotHelp);
    }

    /// <summary>With only those hidden for memory in vain left, nobody is kept hidden: they come back anyway.</summary>
    [Fact]
    public void A_fall_with_only_those_hidden_for_memory_left_doesnt_end_the_pause()
    {
        var sim = new Sim(60);
        for (var i = 0; i < 16; i++)
            sim.Second(60f, (ulong)(7.9 * Gb));
        for (var i = 0; i < 6 && sim.Governor.MemoryIgnoredUntil == default; i++)
            sim.Second(44f, (ulong)(7.9 * Gb));
        var forMemory = sim.Governor.DidNotHelp.ToHashSet();
        Assert.Equal(2, forMemory.Count);
        for (var i = 0; i < 300 && sim.Governor.FrameRateIgnoredUntil == default; i++)
            sim.Second(Swing(i), (ulong)(7.9 * Gb));
        // The furthest come back last, and these two are the furthest still hidden.
        for (var i = 0; i < 400 && sim.Hidden.Except(forMemory).Any(); i++)
            sim.Second(20f);
        Assert.NotEmpty(sim.Hidden);
        Assert.Subset(forMemory, sim.Hidden);
        Assert.Null(StopNote(sim, 5f, 9));
        Assert.NotEmpty(sim.Hidden);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
    }

    /// <summary>A pause with a clear cost doesn't make the next one without it longer.</summary>
    [Fact]
    public void Pauses_with_a_clear_cost_dont_count_toward_the_doubling()
    {
        var g = Stayed(600);
        var (first, _, _) = Crowd(g, 600, 200);
        Assert.Contains("doesn't count for 9 minutes", Assert.Single(first, n => n.Contains("isn't enough")));
        // Then the frame rate goes its own way for an hour, whoever is there.
        var now = 800;
        for (; now < 4400; now++)
        {
            var drawn = 10 + now % 21;
            var players = Enumerable.Range(1, drawn).Select(id => Player((uint)id, 50, keep: Keep.Friend)).ToArray();
            g.Step(new Snapshot(T0.AddSeconds(now), 15f + now * 7919 % 97, 120f, 4 * Gb, 8 * Gb, players), Medium);
        }
        Assert.Null(g.Cost.PerPlayerMs);
        var (second, _, _) = Crowd(g, now, 60);
        Assert.Contains("doesn't count for 9 minutes", Assert.Single(second, n => n.Contains("isn't enough")));
    }

    /// <summary>
    /// The cost is learned over hours and hardly notices when it ends. So the others stay for it only three times in a
    /// row; then everyone comes back once, which shows whether hiding still helps.
    /// </summary>
    [Fact]
    public void The_others_stay_for_the_cost_only_three_times_in_a_row()
    {
        var (sim, first) = GivenUpWithOthers(Priority.Balanced, 6);
        var notes = new List<string> { first };
        for (var i = 0; i < 3; i++)
            notes.Add(RunUntilGivenUp(sim, _ => 30f));
        Assert.All(notes.Take(3), n => Assert.Contains("stay hidden", n));
        Assert.EndsWith("for 9 minutes and everyone hidden for it comes back.", notes[3]);
        for (var i = 0; i < 480 && sim.Hidden.Count > 0; i++)
            sim.Second(30f);
        Assert.Empty(sim.Hidden);
    }

    /// <summary>Hides that helped together show that hiding still works, so the three start over.</summary>
    [Fact]
    public void Hides_that_help_together_let_the_others_stay_for_the_cost_again()
    {
        var (sim, _) = GivenUpWithOthers(Priority.Balanced, 6);
        for (var i = 0; i < 2; i++)
            Assert.Contains("stay hidden", RunUntilGivenUp(sim, _ => 30f));
        while (sim.Governor.FrameRateIgnoredUntil > sim.Now)
            sim.Second(30f);
        var start = sim.Hidden.Count;
        var helped = false;
        for (var i = 0; i < 100 && !helped; i++)
            helped = sim.Second(h => 30f + 0.6f * (h - start)).Notes.Any(n => n.Contains("That helps"));
        Assert.True(helped);
        var fps = 30f + 0.6f * (sim.Hidden.Count - start);
        Assert.Contains("stay hidden", RunUntilGivenUp(sim, _ => fps));
    }

    /// <summary>It was given up on because hiding even more brought nothing. After a group pose nobody is hidden.</summary>
    [Fact]
    public void After_a_break_the_frame_rate_counts_again_where_players_clearly_cost()
    {
        var (sim, _) = GivenUpWithOthers(Priority.Balanced, 6);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        sim.Governor.Pause();
        Assert.True(sim.Governor.FrameRateIgnoredUntil <= sim.Now);
    }

    /// <summary>Clear, but too little to matter: trying again every 9 minutes would only make people come and go.</summary>
    [Fact]
    public void With_a_small_cost_the_pauses_still_double()
    {
        var sim = new Sim(60) { Best = 120f };
        for (var i = 0; i < 1200; i++)
        {
            var drawn = 40 + i % 21;
            sim.Shape = p => p with { Keep = Keep.Friend, Drawn = p.Id <= drawn };
            sim.Second((float)(1000 / (1000.0 / 30 - 0.15 * (60 - drawn))));
        }
        sim.Shape = p => p;
        Assert.Equal(0.15, sim.Governor.Cost.PerPlayerMs!.Value, 2);
        Assert.Contains("for 9 minutes", RunUntilGivenUp(sim, _ => 30f));
        Assert.Contains("for 18 minutes", RunUntilGivenUp(sim, _ => 30f));
        Assert.InRange(sim.Governor.Cost.PerPlayerMs!.Value, 0.05, 0.24);
    }

    /// <summary>A night at a limit of 5 fps says nothing about what a player costs.</summary>
    [Fact]
    public void A_frame_rate_limited_to_a_crawl_isnt_what_players_cost()
    {
        var sim = new Sim(20);
        for (var i = 0; i < 400; i++)
            sim.Second(5f);
        Assert.Equal(0, sim.Governor.Cost.Seconds);
        sim.Second(20f);
        Assert.Equal(1, sim.Governor.Cost.Seconds);
    }
}
