namespace Headroom.Core;

/// <summary>What matters more to you while hiding people brings little.</summary>
public enum Priority
{
    /// <summary>Seeing people: gives up soon, and people come back with less room.</summary>
    People,

    /// <summary>Hides as long as it clearly helps; if not, everyone hidden for the frame rate comes back.</summary>
    Balanced,

    /// <summary>The frame rate: keeps trying longest, and whoever seemed to help stays hidden after giving up.</summary>
    FrameRate,
}

/// <summary>
/// How long hiding for the frame rate goes on while it brings little, and what happens after giving up. The numbers were
/// compared in a simulation of 22 crowds with the frame rate wobble from the logs, not in game. Where hiding did nothing
/// and 100 people stood still, 0.5.0 (now <see cref="Priority.FrameRate"/>) kept 28 to 44 of them hidden, most because a
/// wobble had looked like help, and they stayed after giving up; <see cref="Priority.Balanced"/> keeps 1 to 11. Where
/// players cost 0.5 ms each, about what they do in the logs, Balanced loses at most 0.7 fps against it from 20 fps up
/// with the target at 30 fps, and 1.2 fps at 45, except while you keep walking through the crowd (3.5 fps at 20 fps).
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
/// <param name="BringAllBack">
/// After giving up, everyone hidden for the frame rate comes back, not only those that didn't help on their own: noise
/// alone looks like help in 1 case of 5.
/// </param>
/// <param name="RoomMargin">Room to bring people back: this many fps above the target (<see cref="Governor.RoomMargin"/>).</param>
internal sealed record Insistence(int MissCap, int AllFactor, int CarryOn, TimeSpan HeldFor, bool BringAllBack, float RoomMargin)
{
    private static readonly Insistence People = new(6, 2, 1, TimeSpan.FromSeconds(30), true, 4f);
    private static readonly Insistence Balanced = new(Governor.MissLimitCap, 2, 1, TimeSpan.FromSeconds(30), true, Governor.RoomMargin);
    private static readonly Insistence FrameRate = new(Governor.MissLimitCap, 3, 2, Governor.HideGapFrameRate, false, Governor.RoomMargin);

    public static Insistence Of(Priority priority) => priority switch
    {
        Priority.People => People,
        Priority.FrameRate => FrameRate,
        _ => Balanced,
    };
}
