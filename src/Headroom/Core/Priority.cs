namespace Headroom.Core;

/// <summary>What matters more to you while hiding people brings little.</summary>
public enum Priority
{
    /// <summary>Seeing people: gives up soon, and people come back with less room.</summary>
    People,

    /// <summary>Hides as long as it clearly helps; if not, people come back, except those clearly worth frame rate together.</summary>
    Balanced,

    /// <summary>The frame rate: keeps trying longest, and whoever seemed to help stays hidden after giving up.</summary>
    FrameRate,
}

/// <summary>
/// How long hiding for the frame rate goes on while it brings little, and what happens after giving up. The numbers were
/// compared in simulations with the frame rate wobble from the logs, not in game. For 0.6.0, 22 crowds of 100 people who
/// stood still: where hiding did nothing, <see cref="Priority.FrameRate"/> kept 28 to 44 of them hidden, most because a
/// wobble had looked like help, and <see cref="Priority.Balanced"/> 1 to 11. For 0.7.0 (<see cref="StayWorth"/>), 26 busy
/// stays from the logs replayed: at 0.35 ms a player, Balanced stays 0.8 fps short of what hiding could reach on average
/// (0.6.0: 1.9), and where hiding does nothing, 6 people are hidden for nothing instead of 4.
/// </summary>
/// <param name="MissCap">At most this many hides in a row that brought too little, however low the frame rate (<see cref="Governor.MissLimit"/>).</param>
/// <param name="AllFactor">
/// After this many times <see cref="Governor.MissLimit"/> hides below the target, all of them are judged together, whatever
/// each did alone. A run of misses alone isn't enough: at 20 fps the frame rate stays within 1.7 fps over 6 s in only 6
/// cases of 10, so eight misses in a row are rare even when hiding does nothing.
/// </param>
/// <param name="CarryOn">
/// At most this many judgements in a row carry on by what a player costs here (<see cref="FrameCost"/>) alone, without a
/// real rise in between (a hide that helped, or several that did together). The cost is learned over hours and barely
/// moves when the slowdown has another cause; after that it gives up, and those hidden on the cost alone come back too.
/// </param>
/// <param name="HeldFor">
/// The frame rate at the target this long without a break: hiding was enough, and what comes later is judged anew. With
/// only 6 s, a frame rate that hovers around the target starts over again and again, and hiding that does nothing goes
/// on for good.
/// </param>
/// <param name="StayWorth">
/// After giving up, everyone hidden for the frame rate comes back, not only those that didn't help on their own (noise
/// alone looks like help in 1 case of 5), unless the others are worth at least this many fps together, by what a player
/// costs here (<see cref="FrameCost"/>). 0: the others always stay.
/// </param>
/// <param name="RoomMargin">Room to bring people back: this many fps above the target (<see cref="Governor.RoomMargin"/>).</param>
internal sealed record Insistence(int MissCap, int AllFactor, int CarryOn, TimeSpan HeldFor, float StayWorth, float RoomMargin)
{
    private static readonly Insistence People = new(6, 2, 1, TimeSpan.FromSeconds(30), 2 * Governor.HelpGain, 4f);
    private static readonly Insistence Balanced = new(Governor.MissLimitCap, 2, 1, TimeSpan.FromSeconds(30), Governor.HelpGain, Governor.RoomMargin);
    private static readonly Insistence FrameRate = new(Governor.MissLimitCap, 3, 2, Governor.HideGapFrameRate, 0f, Governor.RoomMargin);

    public static Insistence Of(Priority priority) => priority switch
    {
        Priority.People => People,
        Priority.FrameRate => FrameRate,
        _ => Balanced,
    };
}
