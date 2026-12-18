namespace Headroom.Core;

/// <summary>How players off the screen count when Headroom picks whom to hide.</summary>
public enum OutOfViewMode
{
    /// <summary>Like everyone else.</summary>
    Same,

    /// <summary>They count as more costly, so they go first (not while the graphics card is the limit).</summary>
    First,

    /// <summary>Only players off the screen are hidden; with everyone on screen, Headroom waits.</summary>
    Only,
}

/// <summary>
/// The camera's part in the decisions. It only changes whom Headroom hides and when it brings someone back, never
/// whether: that stays with the frame rate and graphics memory, so turning the camera hides or shows nobody by itself.
/// </summary>
/// <param name="Mode">Whether players off the screen go first.</param>
/// <param name="ReturnOutOfView">Bring hidden players back while they're off the screen, so nobody pops in before your eyes.</param>
/// <param name="ReturnWait">How long to wait for that before bringing someone back on screen anyway.</param>
internal sealed record ViewRules(OutOfViewMode Mode, bool ReturnOutOfView, TimeSpan ReturnWait)
{
    public static readonly ViewRules Off = new(OutOfViewMode.Same, false, TimeSpan.Zero);

    /// <summary>
    /// Off the screen at least this long before someone counts as out of view for hiding. A quick turn of the camera
    /// doesn't make the people you just looked at fair game.
    /// </summary>
    public static readonly TimeSpan Settled = TimeSpan.FromSeconds(2);

    /// <summary>
    /// With <see cref="OutOfViewMode.First"/>, someone out of view counts as this many times as costly. Not more: a
    /// heavy player far away on screen can still go before a light one right behind you.
    /// </summary>
    public const double Weight = 2.0;

    /// <summary>Out of view long enough to be hidden unseen.</summary>
    public static bool IsOut(Candidate p) => !p.InView && p.OutOfViewFor >= Settled;
}
