namespace Headroom.Core;

/// <summary>
/// Smooths the game's frame rate over a few seconds and remembers the best this PC has managed since the game
/// started, so the target never asks for more than the PC can do (with a 60 fps cap, Strong aims for 54, not 60).
/// The best never fades: otherwise, in a place that stays busy for hours, the target would sink with the frame rate
/// until hiding stopped altogether. A plugin update or reload keeps it (<see cref="RestoreBest"/>): at a venue on
/// 2026-12-08 an update in the crowd made the best start over, and the target fell from 45 to 37.
/// Fed one sample a second, only while the frame rate is what you see (<see cref="FrameRateSource"/>).
/// </summary>
internal sealed class FrameRateTracker
{
    /// <summary>Samples in the average.</summary>
    public const int Window = 3;

    /// <summary>
    /// Samples in the steady average that decides returns: long enough that a moment of looking at the sea doesn't
    /// count as room, and that the cost of the last returned player shows before the next comes back.
    /// </summary>
    public const int SteadyWindow = 10;

    public const float MaxBest = 360f;

    /// <summary>The target is at most this share of the best.</summary>
    public const float BestShare = 0.9f;

    private readonly Queue<float> samples = new();
    private readonly Queue<float> steadySamples = new();

    public float Average { get; private set; }
    public float Best { get; private set; }
    public bool Ready => samples.Count >= Window;

    /// <summary>The average of the last <see cref="SteadyWindow"/> seconds, or null until there are that many.</summary>
    public float? Steady => steadySamples.Count >= SteadyWindow ? steadySamples.Average() : null;

    /// <param name="fps">The game's frame rate this second.</param>
    /// <param name="countsForBest">False while hiding is paused, so a cutscene's frame rate doesn't count.</param>
    public void Add(float fps, bool countsForBest = true)
    {
        if (!(fps > 0f) || fps > 1000f)
            return;
        samples.Enqueue(fps);
        while (samples.Count > Window)
            samples.Dequeue();
        steadySamples.Enqueue(fps);
        while (steadySamples.Count > SteadyWindow)
            steadySamples.Dequeue();
        Average = samples.Average();
        if (Ready && countsForBest)
            Best = Math.Min(MaxBest, Math.Max(Best, Average));
    }

    /// <summary>Drops the samples (the window lost focus). The best is kept.</summary>
    public void Clear()
    {
        samples.Clear();
        steadySamples.Clear();
        Average = 0f;
    }

    /// <summary>Takes over the best from before a plugin reload in the same game, if it's higher.</summary>
    public void RestoreBest(float best)
    {
        if (best > 0f && best <= MaxBest)
            Best = Math.Max(Best, best);
    }

    public void Reset()
    {
        Clear();
        Best = 0f;
    }

    /// <summary>The frame rate to defend: the level's, or a bit under this PC's best if that is lower.</summary>
    public static float Target(float levelFps, float best) => best > 0f ? Math.Min(levelFps, best * BestShare) : levelFps;
}

/// <summary>When the game's frame rate is the one you see, and so worth measuring.</summary>
internal static class FrameRateSource
{
    /// <param name="windowActive">The game window has the focus.</param>
    /// <param name="limitedInBackground">The game lowers its frame rate while another window has the focus (its option FPSInActive).</param>
    /// <param name="minimized">The game window is minimized.</param>
    /// <param name="afkLimited">The game lowers its frame rate while you're away from keyboard (its option FPSDownAFK), and you are.</param>
    /// <remarks>
    /// In the background the game draws as fast as in front unless it limits itself: at a venue on 2026-12-08, 33 to
    /// 36 fps behind another window, as in front of it. So the background counts too, then.
    /// </remarks>
    public static bool Counts(bool windowActive, bool limitedInBackground, bool minimized, bool afkLimited) =>
        NotCounted(windowActive, limitedInBackground, minimized, afkLimited) == null;

    /// <summary>Why the frame rate doesn't count right now, for the window; null while it does.</summary>
    public static string? NotCounted(bool windowActive, bool limitedInBackground, bool minimized, bool afkLimited) =>
        minimized ? "window minimized"
        : afkLimited ? "you're away from keyboard, and the game slows down then"
        : !windowActive && limitedInBackground ? "window in the background, and the game slows down there"
        : null;
}
