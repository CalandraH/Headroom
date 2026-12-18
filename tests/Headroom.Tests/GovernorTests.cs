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
        Assert.Contains("they all always stay", outcome.Status);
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

        /// <summary>A second where the frame rate depends on how many are hidden.</summary>
        public Outcome Second(Func<int, float> fpsWithHidden) => Second(fpsWithHidden(Hidden.Count));

        public Outcome Second(float? fps, ulong usage = 4 * Gb)
        {
            var seen = all.Select(p => Hidden.Contains(p.Id)
                    ? p with { Hidden = true, Drawn = false, LastShown = lastShown.GetValueOrDefault(p.Id, DateTime.MinValue) }
                    : p with { LastShown = lastShown.GetValueOrDefault(p.Id, DateTime.MinValue) })
                .ToArray();
            var outcome = Governor.Step(new Snapshot(Now, fps, 80f, usage, 8 * Gb, seen), Medium, MaxHidden);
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
        Assert.All(returns.Take(3), r => Assert.Equal("hiding them gained nothing", r.Step.Why));
        // One every few seconds, not all at once.
        Assert.True(returns[1].When - returns[0].When >= Governor.ShowGap);
    }

    /// <summary>
    /// At a venue on 2026-12-08 the first hides helped, the later ones each brought too little, and giving up brought
    /// all 13 back: 40 fps fell to 34. Now only those whose hiding didn't help come back.
    /// </summary>
    [Fact]
    public void Giving_up_keeps_the_hides_that_helped()
    {
        // The two costliest bring 3 fps each, everyone after them 0.1.
        var sim = new Sim(8);
        var statuses = new List<string>();
        for (var i = 0; i < 90; i++)
            statuses.Add(sim.Second(hidden => 30f + 3f * Math.Min(hidden, 2) + 0.1f * Math.Max(0, hidden - 2)).Status);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
        Assert.Equal([7u, 8u], sim.Hidden.Order());
        var returns = sim.Log.Where(l => !l.Step.Hide).ToList();
        Assert.Equal(4, returns.Count);
        Assert.All(returns, r => Assert.Equal("hiding them gained nothing", r.Step.Why));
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
        // 0.8 fps per hidden player: each check alone sees too little, four together are enough (1.7 fps).
        var sim = new Sim(30);
        var outcomes = new List<Outcome>();
        for (var i = 0; i < 60; i++)
            outcomes.Add(sim.Second(hidden => 20f + 0.8f * hidden));
        Assert.Equal(default, sim.Governor.FrameRateIgnoredUntil);
        Assert.True(sim.Hidden.Count >= 9);
        Assert.Contains(outcomes.SelectMany(o => o.Notes), n => n.Contains("That helps"));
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
        var sim = new Sim(30);
        for (var i = 0; i < 30; i++)
            sim.Second(hidden => 20f + 0.1f * hidden);
        Assert.True(sim.Governor.FrameRateIgnoredUntil > sim.Now);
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

    [Fact]
    public void Memory_that_stays_high_with_nobody_left_to_hide_stops_counting()
    {
        var g = new Governor();
        var hiddenOne = Player(1, 40, hidden: true);
        var friend = Player(2, 40, keep: Keep.Friend);
        DateTime? ignoredAt = null;
        var returned = false;
        for (var i = 0; i < 60; i++)
        {
            var now = T0.AddSeconds(i);
            var players = returned ? new[] { hiddenOne with { Hidden = false, Drawn = true }, friend } : new[] { hiddenOne, friend };
            var outcome = g.Step(WithMemory(At(now, 75f, players), (ulong)(7.6 * Gb)), Medium);
            if (ignoredAt == null && g.MemoryIgnoredUntil > now)
                ignoredAt = now;
            if (outcome.Steps.Any(s => !s.Hide && s.Id == 1))
                returned = true;
        }
        Assert.Equal(T0 + Governor.MemoryPersist + Governor.StuckLimit, ignoredAt);
        Assert.Equal(Governor.Backoff(Governor.PauseFirstMinutes, Governor.PauseCapMinutes, 0), g.MemoryIgnoredUntil - ignoredAt!.Value);
        Assert.True(returned);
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
    private static (List<string> Notes, HashSet<uint> Hidden, List<Step> Steps) Crowd(Governor g, int fromSecond, int seconds, Func<int, float>? fps = null)
    {
        var hidden = new HashSet<uint>();
        var notes = new List<string>();
        var steps = new List<Step>();
        for (var i = 0; i < seconds; i++)
        {
            var players = Enumerable.Range(1, 60).Select(id => Player((uint)id, 50, hidden: hidden.Contains((uint)id))).ToArray();
            var outcome = g.Step(new Snapshot(T0.AddSeconds(fromSecond + i), fps?.Invoke(i) ?? 30f, 120f, 4 * Gb, 8 * Gb, players), Medium);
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
        // Every 30 s one check catches a rise of 2 fps (in a crowd some do); the rest show nothing.
        var g = Stayed(600);
        Assert.Equal(0.5, g.Cost.PerPlayerMs!.Value, 1);
        var (notes, hidden, _) = Crowd(g, 600, 100, i => i > 0 && i % 30 == 0 ? 32f : 30f);
        Assert.Equal(default, g.FrameRateIgnoredUntil);
        Assert.Contains(notes, CarriesOn);
        Assert.True(hidden.Count >= 15);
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
        Assert.Equal(Governor.MaxCarryOn, notes.Count(CarriesOn));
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
        Assert.All(returns, r => Assert.Equal("hiding them gained nothing", r.Why));
        Assert.Empty(hidden);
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
}
