using Headroom.Core;

namespace Headroom.Tests;

public class FrameCostTests
{
    /// <summary>Frame time 5 ms plus 0.5 ms a drawn player, a second at each count from 10 to 30 in turn.</summary>
    private static FrameCost Learned(int seconds, double perPlayer = 0.5, int from = 10, int to = 30)
    {
        var c = new FrameCost();
        for (var i = 0; i < seconds; i++)
        {
            var drawn = from + i % (to - from + 1);
            c.Add(drawn, (float)(1000.0 / (5 + perPlayer * drawn)));
        }
        return c;
    }

    [Fact]
    public void A_clear_line_gives_the_cost_per_player()
    {
        var c = Learned(FrameCost.MinSeconds);
        Assert.Equal(0.5, c.PerPlayerMs!.Value, 3);
        var fit = c.Fit()!.Value;
        Assert.True(fit.Correlation > 0.99);
        Assert.True(fit.Clear);
    }

    [Fact]
    public void Too_few_seconds_isnt_clear()
    {
        var c = Learned(FrameCost.MinSeconds - 1);
        Assert.Null(c.PerPlayerMs);
        Assert.False(c.Fit()!.Value.Clear);
    }

    [Fact]
    public void Too_little_spread_in_players_drawn_isnt_clear()
    {
        // 40 to 44 players all night: the 10th to 90th percentile differ by 4.
        var c = Learned(1000, from: 40, to: 44);
        Assert.Null(c.PerPlayerMs);
    }

    [Fact]
    public void Frame_time_that_doesnt_follow_the_players_isnt_clear()
    {
        // The frame rate goes its own way (the graphics card is the limit, the camera turns).
        var c = new FrameCost();
        for (var i = 0; i < 1000; i++)
            c.Add(10 + i % 21, 30f + (i * 7919 % 17));
        Assert.Null(c.PerPlayerMs);
    }

    [Fact]
    public void Fewer_players_costing_more_isnt_a_cost()
    {
        var c = new FrameCost();
        for (var i = 0; i < 600; i++)
        {
            var drawn = 10 + i % 21;
            c.Add(drawn, (float)(1000.0 / (40 - 0.5 * drawn)));
        }
        Assert.Null(c.PerPlayerMs);
    }

    [Fact]
    public void After_hiding_follows_the_line_and_never_claims_more_than_half_the_frame()
    {
        var c = Learned(FrameCost.MinSeconds);
        // 30 fps is 33.3 ms; three players save 1.5 ms: 31.8 ms, 31.4 fps.
        Assert.Equal(31.4f, c.AfterHiding(30f, 3)!.Value, 1);
        // A hundred would save 50 ms: at most half the frame, so 60 fps.
        Assert.Equal(60f, c.AfterHiding(30f, 100)!.Value, 1);
        Assert.Null(new FrameCost().AfterHiding(30f, 3));
    }

    [Fact]
    public void After_showing_follows_the_line_and_never_claims_more_than_twice_the_frame()
    {
        var c = Learned(FrameCost.MinSeconds);
        // 30 fps is 33.3 ms; 20 players cost 10 ms: 43.3 ms, 23.1 fps.
        Assert.Equal(23.1f, c.AfterShowing(30f, 20)!.Value, 1);
        Assert.Equal(30f, c.AfterShowing(30f, 0)!.Value, 3);
        Assert.Equal(15f, c.AfterShowing(30f, 100)!.Value, 1);
        Assert.Null(new FrameCost().AfterShowing(30f, 3));
        Assert.Null(c.AfterShowing(0f, 3));
    }

    [Fact]
    public void Clear_forgets_the_line()
    {
        var c = Learned(FrameCost.MinSeconds);
        c.Clear();
        Assert.Equal(0, c.Seconds);
        Assert.Null(c.PerPlayerMs);
        Assert.Null(c.Fit());
    }
}

public class GpuWatchTests
{
    [Fact]
    public void Near_zero_for_every_program_while_the_game_draws_stops_counting()
    {
        var w = new GpuWatch();
        for (var i = 0; i < GpuWatch.DeadAfter - 1; i++)
            Assert.False(w.Feed(0.2, drawing: true));
        Assert.False(w.Dead);
        Assert.True(w.Feed(0.0, drawing: true));
        Assert.True(w.Dead);
    }

    [Fact]
    public void Seconds_the_game_doesnt_draw_dont_count()
    {
        var w = new GpuWatch();
        for (var i = 0; i < 100; i++)
            w.Feed(0.0, drawing: false);
        Assert.False(w.Dead);
        for (var i = 0; i < 100; i++)
            w.Feed(null, drawing: true);
        Assert.False(w.Dead);
    }

    [Fact]
    public void A_gap_starts_the_count_over()
    {
        // 15 s low, minimized for a while, 15 s low again: not 30 in a row.
        var w = new GpuWatch();
        for (var i = 0; i < 15; i++)
            w.Feed(0, drawing: true);
        w.Feed(0, drawing: false);
        for (var i = 0; i < 15; i++)
            w.Feed(0, drawing: true);
        Assert.False(w.Dead);
    }

    [Fact]
    public void A_real_reading_in_between_starts_the_count_over()
    {
        var w = new GpuWatch();
        for (var i = 0; i < 100; i++)
            w.Feed(i % 20 == 19 ? 60 : 1, drawing: true);
        Assert.False(w.Dead);
    }

    [Fact]
    public void Readings_count_again_once_they_look_real_for_a_few_seconds()
    {
        var w = new GpuWatch();
        for (var i = 0; i < GpuWatch.DeadAfter; i++)
            w.Feed(0, drawing: true);
        Assert.True(w.Dead);
        // On 2026-12-11 the dead counters still showed a stray 0.1 to 15%: that isn't real.
        w.Feed(15.3, drawing: true);
        w.Feed(70, drawing: true);
        w.Feed(70, drawing: true);
        Assert.True(w.Dead);
        Assert.True(w.Feed(70, drawing: true));
        Assert.False(w.Dead);
    }
}
