namespace Headroom.Core;

/// <summary>
/// Notices when Windows stops reporting GPU use. On 2026-12-11 a crash in the graphics driver's files left the
/// "GPU Engine" counters at 0% for every program until the PC restarted (a game restart didn't help). The window said
/// GPU 0% all night at a party, and that 0% counted as "the graphics card isn't the limit". All programs together
/// near 0% while the game draws frames can't be true, so after <see cref="DeadAfter"/> such seconds the readings
/// don't count until they look real again.
/// </summary>
internal sealed class GpuWatch
{
    /// <summary>Seconds of near 0% while the game draws before the readings stop counting.</summary>
    public const int DeadAfter = 30;

    /// <summary>All programs together under this (percent) while the game draws: not a real reading.</summary>
    public const double DeadBelow = 2;

    /// <summary>Readings count again after <see cref="AliveAfter"/> seconds in a row at this or more.</summary>
    public const double AliveAbove = 20;

    public const int AliveAfter = 3;

    private int low;
    private int high;

    /// <summary>Windows reports nothing real right now.</summary>
    public bool Dead { get; private set; }

    /// <param name="all">GPU use of all programs together this second; null if it wasn't read.</param>
    /// <param name="drawing">The game draws frames that count right now (not minimized, not throttled).</param>
    /// <returns>True when <see cref="Dead"/> changed.</returns>
    public bool Feed(double? all, bool drawing)
    {
        if (all is not { } value || !drawing)
        {
            // In a row means in a row: a gap (minimized, no reading) starts the count over.
            low = 0;
            high = 0;
            return false;
        }
        if (!Dead)
        {
            low = value < DeadBelow ? low + 1 : 0;
            if (low < DeadAfter)
                return false;
            Dead = true;
            high = 0;
            return true;
        }
        high = value >= AliveAbove ? high + 1 : 0;
        if (high < AliveAfter)
            return false;
        Dead = false;
        low = 0;
        return true;
    }
}
