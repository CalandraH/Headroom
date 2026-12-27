namespace Headroom.Core;

/// <summary>
/// What one visible player costs the frame in this place, learned over the whole stay: a straight line through the
/// frame time (ms) against the number of players drawn, one point a second. At a party on 2026-12-11 (95 players, the
/// main thread the limit) it came to about 0.5 ms a player. Hiding three of them brought about 1.5 fps, less than the
/// frame rate wobbles from one second to the next, so three hides together looked like no help 16 times in 21, and the
/// frame rate stopped counting for 28% of the night. The line over hours sees what a few seconds can't.
/// It counts only when the line is clear: enough seconds, players drawn over a spread of counts, and frame time
/// rising with them. Seconds at or near the best frame rate don't count (there the frame rate cap is the limit, not
/// the players).
/// </summary>
internal sealed class FrameCost
{
    /// <summary>Seconds of samples before the line counts.</summary>
    public const int MinSeconds = 300;

    /// <summary>From the 10th to the 90th percentile, the drawn players must differ by this many.</summary>
    public const int MinSpread = 6;

    /// <summary>How closely frame time must follow the players drawn (Pearson r).</summary>
    public const double MinCorrelation = 0.4;

    private readonly Dictionary<int, int> counts = [];
    private long n;
    private double sx, sy, sxx, syy, sxy;

    /// <summary>The last <see cref="Fit"/>, until the next sample (the window asks every frame).</summary>
    private (double Slope, double Correlation, int Spread, bool Clear)? fit;
    private bool fitKnown;

    /// <summary>Seconds counted so far.</summary>
    public long Seconds => n;

    /// <param name="drawn">Players drawn this second (not hidden, with a model).</param>
    /// <param name="fps">The frame rate this second.</param>
    public void Add(int drawn, float fps)
    {
        if (drawn < 0 || !(fps > 0f) || fps > 1000f)
            return;
        double x = drawn, y = 1000.0 / fps;
        n++;
        sx += x;
        sy += y;
        sxx += x * x;
        syy += y * y;
        sxy += x * y;
        counts[drawn] = counts.GetValueOrDefault(drawn) + 1;
        fitKnown = false;
    }

    public void Clear()
    {
        counts.Clear();
        n = 0;
        sx = sy = sxx = syy = sxy = 0;
        fitKnown = false;
    }

    /// <summary>Milliseconds a frame one more drawn player costs, or null while the line isn't clear.</summary>
    public double? PerPlayerMs => Fit() is { } f && f.Clear ? f.Slope : null;

    /// <summary>The line as it stands, clear or not (for the log); null with too few seconds to say anything.</summary>
    public (double Slope, double Correlation, int Spread, bool Clear)? Fit()
    {
        if (!fitKnown)
        {
            fit = Compute();
            fitKnown = true;
        }
        return fit;
    }

    private (double Slope, double Correlation, int Spread, bool Clear)? Compute()
    {
        if (n < 2)
            return null;
        var vx = sxx - sx * sx / n;
        var vy = syy - sy * sy / n;
        if (vx <= 0 || vy <= 0)
            return null;
        var cov = sxy - sx * sy / n;
        var slope = cov / vx;
        var r = cov / Math.Sqrt(vx * vy);
        var spread = Percentile(0.9) - Percentile(0.1);
        var clear = n >= MinSeconds && spread >= MinSpread && r >= MinCorrelation && slope > 0;
        return (slope, r, spread, clear);
    }

    /// <summary>
    /// The frame rate after hiding this many more players, by the line; null while it isn't clear.
    /// </summary>
    public float? AfterHiding(float fps, int players)
    {
        if (PerPlayerMs is not { } ms || !(fps > 0f))
            return null;
        // Never claim more than half the frame: the line is drawn through counts seen, not beyond.
        var frame = 1000.0 / fps;
        var saved = Math.Min(ms * players, frame / 2);
        return (float)(1000.0 / (frame - saved));
    }

    /// <summary>
    /// The frame rate with this many more players drawn, by the line; null while it isn't clear.
    /// </summary>
    public float? AfterShowing(float fps, int players)
    {
        if (PerPlayerMs is not { } ms || !(fps > 0f))
            return null;
        // Never claim more than twice the frame, for the same reason.
        var frame = 1000.0 / fps;
        return (float)(1000.0 / (frame + Math.Min(ms * players, frame)));
    }

    private int Percentile(double p)
    {
        var rank = (long)Math.Floor(p * (n - 1));
        long seen = 0;
        foreach (var (drawn, count) in counts.OrderBy(kv => kv.Key))
        {
            seen += count;
            if (seen > rank)
                return drawn;
        }
        return counts.Keys.Max();
    }
}
