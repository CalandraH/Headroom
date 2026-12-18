namespace Headroom.Core;

/// <summary>Why a player is never hidden right now.</summary>
internal enum Keep
{
    None,
    Target,
    Party,
    Alliance,
    Friend,
    FreeCompany,
    Near,
    AlwaysShow,
    ShownByYou,
    Mounted,
    TargetsYou,
    Performing,
    Around,
    MateriaIcon,
}

/// <summary>Online statuses (the icon in front of a name) that keep a player.</summary>
internal static class StatusRule
{
    /// <summary>
    /// "Looking to Meld Materia", the materia icon many venues have their staff wear: row 21 of the game's
    /// OnlineStatus sheet (icon 061514), checked against the game data on 2026-12-08.
    /// </summary>
    public const uint LookingToMeldMateria = 21;

    /// <summary>"Away from Keyboard", row 17 of the same sheet (icon 061511), checked on 2026-12-09.</summary>
    public const uint AwayFromKeyboard = 17;
}

internal static class NearRule
{
    /// <summary>
    /// A visible player still counts as near this much further out than a hidden one, so someone at the edge of the
    /// radius isn't hidden and shown over and over.
    /// </summary>
    public const float Margin = 2f;

    public static bool IsNear(float distance, float radius, bool hidden) => distance <= (hidden ? radius : radius + Margin);
}

internal static class KeepText
{
    public static string Of(Keep keep) => keep switch
    {
        Keep.Target => "your target",
        Keep.Party => "in your party",
        Keep.Alliance => "in your alliance",
        Keep.Friend => "on your friend list",
        Keep.FreeCompany => "in your free company",
        Keep.Near => "near you",
        Keep.AlwaysShow => "on your never-hide list",
        Keep.ShownByYou => "you showed them",
        Keep.Mounted => "mounted",
        Keep.TargetsYou => "targeting you",
        Keep.Performing => "playing an instrument",
        Keep.Around => "close to someone you keep",
        Keep.MateriaIcon => "with the materia icon",
        _ => string.Empty,
    };
}

/// <summary>One player as the governor sees it.</summary>
internal sealed record Candidate
{
    /// <summary>The player's entity id.</summary>
    public required uint Id { get; init; }

    public required string Name { get; init; }

    /// <summary>"Name@World"; the log turns it into P1, P2 and so on.</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>Yalms from you.</summary>
    public float Distance { get; init; }

    /// <summary>Hidden by Headroom.</summary>
    public bool Hidden { get; init; }

    /// <summary>Visible with a model right now (a player still loading has none).</summary>
    public bool Drawn { get; init; }

    public Keep Keep { get; init; }

    /// <summary>Penumbra told us their mod files.</summary>
    public bool Measured { get; init; }

    /// <summary>Visible: texture bytes hiding them frees. Hidden: texture bytes showing them adds.</summary>
    public long Bytes { get; init; }

    /// <summary>Triangles of their modded models.</summary>
    public long Triangles { get; init; }

    /// <summary>When Headroom last showed them again.</summary>
    public DateTime LastShown { get; init; } = DateTime.MinValue;

    /// <summary>On the screen right now, or just past its edge.</summary>
    public bool InView { get; init; } = true;

    /// <summary>How long they have been off the screen; zero while on it.</summary>
    public TimeSpan OutOfViewFor { get; init; }
}

/// <summary>What the governor knows this second.</summary>
/// <param name="Fps">The smoothed frame rate, or null while it doesn't count (game window in the background).</param>
/// <param name="BestFps">The best frame rate this PC managed since the plugin started (0 if not known yet).</param>
/// <param name="MemoryUsage">Graphics memory the game uses, or null if Windows doesn't tell.</param>
/// <param name="MemoryBudget">Graphics memory Windows lets the game use.</param>
/// <param name="SteadyFps">The frame rate over the last 10 seconds, which decides returns; null: use <paramref name="Fps"/>.</param>
/// <param name="GpuBusy">
/// The graphics card is the limit (GPU 90% or more). Hiding someone off the screen saves it little then, so players
/// out of view don't go first.
/// </param>
/// <param name="MemoryCanHide">
/// False behind another window: Windows gives the game a smaller budget there, which alone shouldn't hide anyone. The
/// memory still decides whether someone fits to come back.
/// </param>
/// <param name="NearRadius">Your "near" radius in yalms (players this close always stay); 0 if it's off.</param>
internal sealed record Snapshot(DateTime Now, float? Fps, float BestFps, ulong? MemoryUsage, ulong? MemoryBudget, IReadOnlyList<Candidate> Players,
    float? SteadyFps = null, bool GpuBusy = false, bool MemoryCanHide = true, float NearRadius = 0f);

internal enum Pressure
{
    FrameRate,
    Memory,
}

/// <summary>What a hide soon after a return did to the wait before returns.</summary>
internal enum Flip
{
    /// <summary>Not soon after a return.</summary>
    None,

    /// <summary>Back and forth: the wait doubled.</summary>
    Counted,

    /// <summary>More people than at the return: their arrival made the dip, so the wait stays.</summary>
    PeopleArrived,
}

/// <summary>Hide or show one player.</summary>
internal sealed record Step(bool Hide, uint Id, string Why);

internal enum CheckVerdict
{
    Helped,

    /// <summary>Too little on its own; several of these are judged together.</summary>
    TooLittle,

    /// <summary>The frame rate fell (or memory rose) for some other reason meanwhile, so it doesn't count.</summary>
    Disturbed,
}

/// <summary>
/// What hiding one player did, measured a few seconds later: frame rate in fps, or graphics memory in bytes.
/// </summary>
internal sealed record CheckResult(uint Id, Pressure Pressure, double Before, double After, CheckVerdict Verdict)
{
    public bool Helped => Verdict == CheckVerdict.Helped;
}

/// <param name="Results">Hides whose effect was measured this second.</param>
/// <param name="Notes">Conclusions worth showing (several hides together, a measure stopped counting).</param>
internal sealed record Outcome(IReadOnlyList<Step> Steps, string Status, IReadOnlyList<CheckResult> Results, IReadOnlyList<string> Notes)
{
    public Outcome(IReadOnlyList<Step> steps, string status) : this(steps, status, [], [])
    {
    }
}

/// <summary>
/// Decides, once a second, whether to hide one more player or bring one back. It hides one player at a time, the
/// costliest relative to their distance, waits a moment, and checks whether that helped. Players come back one at a
/// time, only with a clear margin, and only if their textures still fit. Right after a return it gives them a moment
/// to load in. If it has to hide again soon after bringing someone back, and no one arrived meanwhile, it waits longer
/// before the next return, so it doesn't flip back and forth. Players just outside your "near" radius go last: they
/// walk back in and come back too often. If hiding stops helping (the slowdown is elsewhere), it stops watching that
/// measure for a while and returns those players; for the frame rate, what a player costs here over the whole stay
/// (<see cref="FrameCost"/>) can show that it still helps.
/// <see cref="ViewRules"/> can make players off the screen go first and returns wait for a look away; the camera only
/// changes who and when, never whether.
/// No Dalamud or game calls in here: the unit tests drive it with snapshots.
/// Where a value says "in the logs", it was measured in Headroom's own logs of 12 evenings, 2026-12-07 to 2026-12-19:
/// about 600,000 seconds and 3,000 hides, 490 of them with no other hide, return or zone change from 6 s before to
/// 15 s after ("lone hides"). "Noise" is how much the frame rate or memory moved in the same time with none of those.
/// </summary>
internal sealed class Governor
{
    /// <summary>
    /// The next frame-rate hide waits until the last one shows: in the logs the 3-second frame rate of lone hides rose
    /// by 2.1 fps in the median once settled, 1.9 of it (90 %) after 6 s, 1.6 after 5 s; after 3 s it still showed the
    /// short dip of the hide itself. Its check (<see cref="FrameRateCheckDelay"/>) is due in the same second and is
    /// judged before the next hide, so one hide's check never measures the next one.
    /// </summary>
    public static readonly TimeSpan HideGapFrameRate = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Memory shows a hide after 2 s (in the logs 124 MB freed in the median, all of it at once); later the noise
    /// grows (9 seconds in 10 under 72 MB after 4 s, under 223 MB after 8 s). Checked when the next hide is due.
    /// </summary>
    public static readonly TimeSpan HideGapMemory = TimeSpan.FromSeconds(2);
    /// <summary>
    /// At most one return in this time. Long enough that the last returned player's cost is in the 10-second
    /// average before the next comes back (in a test in Limsa, returns every 5 s brought six back in 40 s and the
    /// frame rate fell straight back to the target).
    /// </summary>
    public static readonly TimeSpan ShowGap = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Graphics memory must stay over the limit this long before anyone is hidden for it. Windows lowers the game's
    /// budget now and then for a minute or two (the same test: 15.4 GB down to 11.1 GB), which alone shouldn't hide anyone.
    /// </summary>
    public static readonly TimeSpan MemoryPersist = TimeSpan.FromSeconds(15);
    /// <summary>
    /// The first wait before bringing someone back: one hide and its check. Waiting longer doesn't make the room last:
    /// in the logs, once the frame rate had been above the room bar for 1, 10 or 60 seconds, it stayed at or above the
    /// target for the next minute in 88 to 92 % of cases alike.
    /// </summary>
    public static readonly TimeSpan FirstCalm = HideGapFrameRate;

    /// <summary>
    /// Flips double the wait up to this, four doublings. No wait in the logs went past 80 s, and longer waits didn't
    /// make flips rarer (8 % after the first wait, 10 to 20 % after longer ones, which come in harder places).
    /// </summary>
    public static readonly TimeSpan MaxCalm = FirstCalm * 16;

    /// <summary>
    /// Hiding again within this time after a return counts as flipping back and forth: until then the returned player
    /// is still loading or not yet fully in the 10-second frame rate. In the logs the frame rate dipped most 4 s after
    /// a return (1.8 fps in the median) and settled to their lasting cost (about 1 fps) by 6 s; 6 s plus the 10-second
    /// average make 16.
    /// </summary>
    public static readonly TimeSpan FlipWindow = TimeSpan.FromSeconds(16);

    /// <summary>After this long without flipping, the wait before returns starts small again.</summary>
    public static readonly TimeSpan CalmForgotten = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A player just brought back isn't hidden again for a frame-rate dip within this time: the dip may still be their
    /// own loading (<see cref="FlipWindow"/>).
    /// </summary>
    public static readonly TimeSpan RecentlyShown = FlipWindow;

    /// <summary>
    /// After anyone comes back, nobody is hidden for the frame rate this long: their model loads, and the frame rate
    /// drops for a second or two (in Limsa on 2026-12-09 from 57 to 38 fps right after returns). That dip isn't room
    /// lost, and hiding the next one for it counted as flipping back and forth.
    /// </summary>
    public static readonly TimeSpan ReturnGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Someone shown because they became kept (walked up, mounted, became your target) starts that grace only this
    /// long after the last one began, so a stream of them can hold off hiding for half the time at most.
    /// </summary>
    public static readonly TimeSpan KeptGraceGap = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Players up to this far outside your "near" radius are at its edge, and go only when nobody further out is left.
    /// At a party on 2026-12-11 (near 10 yalms), 30 to 56% of those hidden at 10 to 20 yalms walked back within a
    /// minute and came back; of those further out, 5%. That was 47 returns an hour, a third of them on screen.
    /// </summary>
    public const float EdgeBand = 10f;

    /// <summary>Someone at the edge who came back isn't hidden again within this time.</summary>
    public static readonly TimeSpan EdgeHold = TimeSpan.FromMinutes(2);

    /// <summary>Memory high with nobody left to hide for this long: memory stops counting for a while.</summary>
    public static readonly TimeSpan StuckLimit = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan FrameRateCheckDelay = HideGapFrameRate;
    public static readonly TimeSpan MemoryCheckDelay = HideGapMemory;

    /// <summary>
    /// Room to bring people back: this many fps above the target (or <see cref="CapMargin"/> under the best). A fixed
    /// distance, not a share of the target: in the logs the frame rate swung by the same fps
    /// at targets 30 and 45 (10 seconds apart: 1.3 fps in the median, at most 4.2 in 9 cases of 10), and bringing
    /// someone back cost 1.8 fps in the median, at most 4.3 to 5.4 in 8 cases of 10.
    /// </summary>
    public const float RoomMargin = 6f;

    /// <summary>
    /// This close to the best frame rate is the cap: room to bring people back, and no lesson about what a player
    /// costs. At the cap the frame rate stayed within 1.3 fps of the best in 9 seconds of 10, within 2.5 in 19 of 20.
    /// </summary>
    public const float CapMargin = 2f;

    /// <summary>
    /// The frame rate that counts as room. On a PC whose best is under 20 fps, 2 fps under it would be under the
    /// target, so the cap bar is at least halfway from the target to the best.
    /// </summary>
    public static float RoomBar(float target, float best) =>
        best > 0f ? Math.Min(target + RoomMargin, Math.Max(best - CapMargin, (target + best) / 2f)) : target + RoomMargin;

    /// <summary>
    /// Memory must be this far under the limit (a share of the budget) before anyone comes back. In the logs memory
    /// grew by at most 5.6 % of the budget within a minute in 9 cases of 10, with nobody hidden or shown.
    /// </summary>
    public const double MemoryGap = 0.06;

    /// <summary>
    /// A returning player's textures must keep memory at least this far under the limit. In the logs a return added
    /// at most 1.7 % of the budget more than their textures in 9 cases of 10 (0.1 % in the median).
    /// </summary>
    public const double ReturnMemoryGap = 0.02;

    /// <summary>
    /// What hiding anyone frees besides their own mod textures: nothing. In the logs memory freed by lone hides followed
    /// their texture size alone (-15 MB + 0.83 x size); players with under 20 MB of them freed nothing in the median.
    /// </summary>
    public const long BaseBytes = 0;

    public const long BaseTriangles = 60_000;

    /// <summary>
    /// A memory hide that frees less than this didn't help (and memory that grew by this much spoils the check). In the
    /// logs noise after 2 s stayed under 6 MB in 9 cases of 10; any bar from 1 to 16 MB told hides from noise alike
    /// (77 to 79 % of lone hides, 9 to 11 % of noise).
    /// </summary>
    public const long MemoryHelpBytes = 8L << 20;

    /// <summary>
    /// A frame-rate hide helped if the frame rate rose by this much. Noise reached it in only 1 case of 5 over the
    /// same 6 s in the logs, and 52 % of lone hides did. A fixed number of fps, since the frame rate swings by the
    /// same fps at different targets (<see cref="RoomMargin"/>).
    /// After <see cref="FrameRateMissLimit"/> hides that each brought less, they're judged together by the same bar:
    /// from the frame rate before the first to now, together they must bring what one hide must bring. One far player
    /// may bring only half a frame, but four of them bring two. (Noise over those 24 s reaches it about 1 case in 4,
    /// but a wrong "helps" costs only the next four hides, a wrong "give up" the frame rate for minutes.)
    /// </summary>
    public const float HelpGain = 1.7f;

    /// <summary>
    /// Misses in a row before hides are judged together (and maybe given up): with 52 % of hides that help, four
    /// misses in a row happen by chance in 5 % of runs, three in 11 %. Giving up turns the frame rate off for minutes,
    /// so it should be rarer than 1 in 10.
    /// </summary>
    public const int FrameRateMissLimit = 4;

    /// <summary>77 % of memory hides free <see cref="MemoryHelpBytes"/>, so two misses in a row happen by chance in 5 %.</summary>
    public const int MemoryMissLimit = 2;

    /// <summary>
    /// How long the frame rate or memory doesn't count after giving up: first this, doubling each time. In the logs a
    /// try after the pause failed about 7 times in 10 whether the pause was 3 or 20 minutes, and a try took 2.2 minutes
    /// in the median; with 9 minutes, futile tries take at most a fifth of the time.
    /// </summary>
    public const int PauseFirstMinutes = 9;

    /// <summary>The longest pause: half of all crowds in the logs still had the same size (within a quarter) after 63 minutes.</summary>
    public const int PauseCapMinutes = 63;

    /// <summary>
    /// At most this many judgements in a row carry on by what a player costs here (<see cref="FrameCost"/>) alone,
    /// without a real rise in between (a hide that helped, or several that did together). The cost is learned over
    /// hours and barely moves when the slowdown has another cause; after that it gives up as before, and those hidden
    /// on the cost alone come back too.
    /// </summary>
    public const int MaxCarryOn = 2;

    /// <summary>A frame-rate hide waiting for its check: the frame rate when it happened.</summary>
    private sealed record FrameRateCheck(uint Id, DateTime Due, float Before);

    /// <summary>A memory hide waiting for its check: graphics memory in use when it happened.</summary>
    private sealed record MemoryCheck(uint Id, DateTime Due, ulong Before);

    private readonly List<FrameRateCheck> frameRateChecks = [];
    private readonly List<MemoryCheck> memoryChecks = [];
    private readonly HashSet<uint> didNotHelp = [];
    private readonly List<uint> frameRateMisses = [];
    private readonly List<CheckResult> stepResults = [];
    private readonly List<string> stepNotes = [];
    private float missBaseline;
    private DateTime nextHide;
    private DateTime nextShow;
    private DateTime lastShow = DateTime.MinValue;
    private int playersAtShow;
    private DateTime graceSince = DateTime.MinValue;
    private DateTime lastFlip = DateTime.MinValue;
    private DateTime? calmSince;
    private DateTime? viewWaitSince;
    private DateTime? stuckSince;
    private DateTime? memoryHighSince;
    private int memoryMisses;
    private int frameRateBackoff;
    private int memoryBackoff;
    private readonly FrameCost cost = new();

    /// <summary>Judgements carried on by the cost alone since the last real rise (<see cref="MaxCarryOn"/>).</summary>
    private int carriedOn;

    /// <summary>Those hidden in them: if it gives up after all, they come back with the rest.</summary>
    private readonly List<uint> carried = [];

    /// <summary>What a drawn player costs the frame in this place, learned over the stay.</summary>
    public FrameCost Cost => cost;

    /// <summary>The frame rate defended in the last step.</summary>
    public float Target { get; private set; }

    public TimeSpan CalmWait { get; private set; } = FirstCalm;

    /// <summary>What the hide of the last step did to <see cref="CalmWait"/>, for the log.</summary>
    public Flip HideFlip { get; private set; }

    /// <summary>Until then the frame rate doesn't count: hiding people didn't lift it.</summary>
    public DateTime FrameRateIgnoredUntil { get; private set; }

    /// <summary>Until then graphics memory doesn't count: hiding people didn't free any.</summary>
    public DateTime MemoryIgnoredUntil { get; private set; }

    /// <summary>Hidden players whose hiding didn't help; they come back first.</summary>
    public IReadOnlySet<uint> DidNotHelp => didNotHelp;

    /// <summary>
    /// For a pause (group pose, cutscene, "show everyone", a ward change): everyone is shown, so pending checks and
    /// timers go. What it learned stays: ignored measures, how long they're ignored next time, the wait before returns.
    /// </summary>
    public void Pause()
    {
        frameRateChecks.Clear();
        memoryChecks.Clear();
        didNotHelp.Clear();
        frameRateMisses.Clear();
        carriedOn = 0;
        carried.Clear();
        memoryMisses = 0;
        nextHide = default;
        nextShow = default;
        lastShow = DateTime.MinValue;
        graceSince = DateTime.MinValue;
        calmSince = null;
        viewWaitSince = null;
        stuckSince = null;
        memoryHighSince = null;
    }

    /// <summary>For a new zone or a new login: everything starts over.</summary>
    public void Reset()
    {
        Pause();
        cost.Clear();
        lastFlip = DateTime.MinValue;
        frameRateBackoff = 0;
        memoryBackoff = 0;
        CalmWait = FirstCalm;
        FrameRateIgnoredUntil = default;
        MemoryIgnoredUntil = default;
    }

    /// <param name="maxHidden">Hide at most this many players; 0 for no limit.</param>
    /// <param name="view">How players off the screen count; null: like everyone else.</param>
    public Outcome Step(Snapshot s, Level level, int maxHidden = 0, ViewRules? view = null)
    {
        view ??= ViewRules.Off;
        var now = s.Now;
        var steps = new List<Step>();
        stepResults.Clear();
        stepNotes.Clear();
        HideFlip = Flip.None;

        // Hidden players who must be seen now: they became your target, joined your party, came close, mounted up.
        foreach (var p in s.Players.Where(p => p.Hidden && p.Keep != Keep.None))
            steps.Add(new Step(false, p.Id, KeepText.Of(p.Keep)));
        // They load in too, with the same short dip.
        if (steps.Count > 0 && now - graceSince >= KeptGraceGap)
            graceSince = now;
        var loadingIn = now - graceSince < ReturnGrace;
        var ours = s.Players.Where(p => p.Hidden && p.Keep == Keep.None).ToList();
        didNotHelp.IntersectWith(ours.Select(p => p.Id));

        // What a drawn player costs here: not while someone loads in (that dip is the loading), nor at the best frame
        // rate (there the frame rate cap is the limit).
        if (s.Fps is { } measured && !loadingIn && (s.BestFps <= 0f || measured < s.BestFps - CapMargin))
            cost.Add(s.Players.Count(p => !p.Hidden && p.Drawn), measured);

        JudgeFrameRateHides(s);
        JudgeMemoryHides(s);

        // The limit was lowered: the cheapest, nearest come back at once.
        if (maxHidden > 0 && ours.Count > maxHidden)
        {
            var medianBytes = ModFiles.Median(ours.Where(p => p.Measured).Select(p => p.Bytes), 0);
            var medianTriangles = ModFiles.Median(ours.Where(p => p.Measured).Select(p => p.Triangles), 0);
            foreach (var p in ours.OrderBy(p => Score(p, Pressure.FrameRate, medianBytes, medianTriangles)).Take(ours.Count - maxHidden))
            {
                steps.Add(new Step(false, p.Id, "over your limit"));
                didNotHelp.Remove(p.Id);
            }
            Returned(s);
            viewWaitSince = null;
            return Done(steps, $"Bringing players back down to your limit of {maxHidden}.");
        }
        if (CalmWait > FirstCalm && now - lastFlip > CalmForgotten)
            CalmWait = FirstCalm;

        Target = FrameRateTracker.Target(level.TargetFps, s.BestFps);
        var memoryKnown = s.MemoryUsage.HasValue && s.MemoryBudget is > 0;
        var share = memoryKnown ? (double)s.MemoryUsage!.Value / s.MemoryBudget!.Value : 0.0;
        var frameRateCounts = s.Fps.HasValue && now >= FrameRateIgnoredUntil;
        var memoryCounts = memoryKnown && now >= MemoryIgnoredUntil;
        var frameRateLow = frameRateCounts && s.Fps!.Value < Target;
        var memoryOver = memoryCounts && s.MemoryCanHide && share > level.MemoryLimit;
        if (memoryOver)
            memoryHighSince ??= now;
        else
            memoryHighSince = null;
        var memoryHigh = memoryOver && now - memoryHighSince!.Value >= MemoryPersist;
        var frameRateHides = frameRateLow && !loadingIn;

        if (frameRateHides || memoryHigh)
        {
            calmSince = null;
            viewWaitSince = null;
            var pressure = memoryHigh ? Pressure.Memory : Pressure.FrameRate;
            var status = memoryHigh
                ? "Graphics memory is high: hiding the costliest players far from you."
                : "Frame rate is low: hiding the costliest players far from you.";
            if (!memoryHigh)
                stuckSince = null;
            if (now < nextHide)
                return Done(steps, status);
            if (maxHidden > 0 && ours.Count >= maxHidden)
            {
                // Your limit, not a dead end: memory isn't given up on here.
                stuckSince = null;
                return Done(steps, $"Your game is struggling, but {maxHidden} hidden is your limit.");
            }
            var victim = PickToHide(s, pressure, view, out var waitingForView, out var holdingEdge);
            if (victim == null && waitingForView)
            {
                // Not a dead end: people are there, only all on screen. Memory isn't given up on here either.
                stuckSince = null;
                return Done(steps, "Your game is struggling: waiting until someone is out of view (only they go).");
            }
            if (victim == null && holdingEdge)
            {
                // Not a dead end either: they can go once the hold is over.
                stuckSince = null;
                return Done(steps, "Your game is struggling: the players left just came back close to you, so they stay a moment.");
            }
            if (victim == null)
            {
                // Memory can stay high for reasons hiding can't fix (game caches, another app taking graphics
                // memory). With nobody left to hide, give up on memory for a while so hidden players can return.
                if (memoryHigh)
                {
                    stuckSince ??= now;
                    if (now - stuckSince.Value >= StuckLimit)
                    {
                        MemoryIgnoredUntil = now + Backoff(PauseFirstMinutes, PauseCapMinutes, memoryBackoff++);
                        stuckSince = null;
                        return Done(steps, "Graphics memory stays high with nobody left to hide, so memory doesn't count for a while.");
                    }
                }
                return Done(steps, "Your game is struggling, and nobody left may be hidden: they all always stay.");
            }
            stuckSince = null;
            if (now - lastShow < FlipWindow)
            {
                if (s.Players.Count > playersAtShow)
                {
                    // People arrived since the return: the dip is theirs, not the return's (in Limsa on 2026-12-09
                    // arrivals doubled the wait three times, to 80 s).
                    HideFlip = Flip.PeopleArrived;
                }
                else
                {
                    CalmWait = TimeSpan.FromTicks(Math.Min(CalmWait.Ticks * 2, MaxCalm.Ticks));
                    lastFlip = now;
                    HideFlip = Flip.Counted;
                }
                // One per return: later hides in the same dip don't double the wait again.
                lastShow = DateTime.MinValue;
            }
            steps.Add(new Step(true, victim.Id, pressure == Pressure.Memory ? "graphics memory" : "frame rate"));
            if (pressure == Pressure.Memory)
                memoryChecks.Add(new MemoryCheck(victim.Id, now + MemoryCheckDelay, s.MemoryUsage ?? 0));
            else
                frameRateChecks.Add(new FrameRateCheck(victim.Id, now + FrameRateCheckDelay, s.Fps ?? 0f));
            nextHide = now + (memoryHigh && !frameRateHides ? HideGapMemory : HideGapFrameRate);
            return Done(steps, status);
        }
        // Still low here only because someone is loading in (ReturnGrace).
        if (frameRateLow)
            return Done(steps, "Someone just came back and is loading in: waiting a moment.");

        stuckSince = null;
        var frameRateIgnored = now < FrameRateIgnoredUntil;
        var roomBar = RoomBar(Target, s.BestFps);
        // The calm wait runs while the last 10 seconds are above the bar, so a dip of a second or two doesn't start it
        // over (in Limsa on 2026-12-09 such dips kept 14 people hidden for minutes at 55 to 60 fps). A return needs
        // the last 3 seconds above the bar too: a glance at the sea isn't room.
        // Not counting the frame rate isn't room either: it only stops more hiding. Those whose hiding helped stay
        // hidden (at a venue on 2026-12-08, bringing all 13 back took it from about 40 to 34 fps).
        var steady = s.SteadyFps ?? s.Fps;
        var steadyRoom = s.Fps.HasValue && steady is { } st && st >= roomBar;
        var frameRateRoom = steadyRoom && s.Fps!.Value >= roomBar;
        var memoryRoom = !memoryCounts || share < level.MemoryLimit - MemoryGap;

        // Players whose hiding didn't help come back first, as long as memory allows.
        if (memoryRoom && now >= nextShow && didNotHelp.Count > 0)
        {
            var back = s.Players
                .Where(p => p.Hidden && p.Keep == Keep.None && didNotHelp.Contains(p.Id))
                .OrderBy(p => p.Distance)
                .FirstOrDefault();
            if (back != null)
            {
                // These come back at once, on screen or not: hiding them cost you players for nothing.
                steps.Add(new Step(false, back.Id, "hiding them gained nothing"));
                didNotHelp.Remove(back.Id);
                viewWaitSince = null;
                nextShow = now + ShowGap;
                Returned(s);
                return Done(steps, "Hiding didn't help, so bringing those players back.");
            }
        }

        // Low, but not counted for now: say so instead of "all fine" or "headroom to spare".
        var ignoredLow = frameRateIgnored && s.Fps is { } current && current < Target;
        var countsAgain = $"It counts again in {Math.Max(1, Math.Ceiling((FrameRateIgnoredUntil - now).TotalMinutes)):0} min.";

        if (!s.Players.Any(p => p.Hidden && p.Keep == Keep.None))
        {
            calmSince = null;
            viewWaitSince = null;
            return Done(steps, ignoredLow
                ? $"Frame rate is low, but hiding didn't lift it. {countsAgain}"
                : "All fine: no need to hide anyone.");
        }
        const string bringingBack = "Headroom to spare: bringing players back one at a time.";

        if (steadyRoom && memoryRoom && !ignoredLow)
        {
            calmSince ??= now;
            var calmLeft = CalmWait - (now - calmSince.Value);
            if (calmLeft > TimeSpan.Zero)
            {
                var left = nextShow - now > calmLeft ? nextShow - now : calmLeft;
                return Done(steps, $"Room again: waiting {Math.Ceiling(left.TotalSeconds):0} s before bringing someone back.");
            }
            // After the calm wait, returns follow every ShowGap while the room lasts.
            if (now < nextShow)
                return Done(steps, bringingBack);
            if (!frameRateRoom)
                return Done(steps, "Room again: bringing someone back once this dip passes.");
            var back = PickToShow(s, level, memoryCounts, view, out var waitingForView);
            if (back != null)
            {
                steps.Add(new Step(false, back.Id, "enough headroom"));
                nextShow = now + ShowGap;
                Returned(s);
                return Done(steps, bringingBack);
            }
            if (waitingForView)
                return Done(steps, $"Bringing people back while you look away: waiting up to {view.ReturnWait.TotalSeconds:0} s.");
            return Done(steps, "Holding: bringing anyone back would fill graphics memory again.");
        }

        calmSince = null;
        viewWaitSince = null;
        if (!s.Fps.HasValue)
            return Done(steps, "Holding while the frame rate doesn't count right now.");
        if (ignoredLow && memoryRoom && s.Players.Any(p => p.Hidden && p.Keep == Keep.None && didNotHelp.Contains(p.Id)))
            return Done(steps, $"Hiding didn't lift the frame rate, so people come back. {countsAgain}");
        if (!memoryRoom)
            return Done(steps, "Holding: graphics memory is still close to the limit.");
        // The others stay hidden while the frame rate is low, as they would without giving up.
        if (ignoredLow)
            return Done(steps, $"Hiding more didn't lift the frame rate, so nobody else is hidden for now. {countsAgain}");
        return Done(steps, "Holding: waiting for some room before bringing anyone back.");
    }

    private Outcome Done(List<Step> steps, string status) => new(steps, status, stepResults.ToList(), stepNotes.ToList());

    /// <summary>Headroom brought someone back: a hide soon after may count as flipping, and they load in first.</summary>
    private void Returned(Snapshot s)
    {
        lastShow = s.Now;
        graceSince = s.Now;
        playersAtShow = s.Players.Count;
    }

    /// <summary>Hiding lifted the frame rate for real: the cost may carry on again, and those hidden on it stay.</summary>
    private void RealRise()
    {
        carriedOn = 0;
        carried.Clear();
    }

    /// <summary>The cost the ranking uses, times how far away they are.</summary>
    public static double Score(Candidate p, Pressure pressure, long medianBytes, long medianTriangles)
    {
        double cost = pressure == Pressure.Memory
            ? (p.Measured ? p.Bytes : medianBytes) + BaseBytes
            : (p.Measured ? p.Triangles : medianTriangles) + BaseTriangles;
        return cost * DistanceFactor(p.Distance);
    }

    /// <summary>1 next to you, 2 at 10 yalms, 6 at 50 yalms.</summary>
    public static double DistanceFactor(float distance) => 1.0 + Math.Max(0f, distance) / 10.0;

    /// <param name="waitingForView">Nobody picked only because everyone left is on screen (<see cref="OutOfViewMode.Only"/>).</param>
    /// <param name="holdingEdge">Nobody picked only because everyone left is at the edge of "near" and just came back (<see cref="EdgeHold"/>).</param>
    private static Candidate? PickToHide(Snapshot s, Pressure pressure, ViewRules view, out bool waitingForView, out bool holdingEdge)
    {
        waitingForView = false;
        holdingEdge = false;
        var pool = s.Players
            .Where(p => !p.Hidden && p.Drawn && p.Keep == Keep.None
                        && (pressure == Pressure.Memory || s.Now - p.LastShown >= RecentlyShown))
            .ToList();
        if (pool.Count == 0)
            return null;
        if (s.NearRadius > 0f)
        {
            // The edge of "near" goes last, and not again soon after coming back. Before the camera's say: with
            // "only they go", someone further out on screen is waited for rather than taking the edge.
            var edge = s.NearRadius + EdgeBand;
            var further = pool.Where(p => p.Distance > edge).ToList();
            if (further.Count > 0)
            {
                pool = further;
            }
            else
            {
                pool = pool.Where(p => s.Now - p.LastShown >= EdgeHold).ToList();
                if (pool.Count == 0)
                {
                    holdingEdge = true;
                    return null;
                }
            }
        }
        if (view.Mode == OutOfViewMode.Only)
        {
            pool = pool.Where(ViewRules.IsOut).ToList();
            if (pool.Count == 0)
            {
                waitingForView = true;
                return null;
            }
        }
        var measured = s.Players.Where(p => p.Measured && !p.Hidden).ToList();
        var medianBytes = ModFiles.Median(measured.Select(p => p.Bytes), 0);
        var medianTriangles = ModFiles.Median(measured.Select(p => p.Triangles), 0);
        var preferOut = view.Mode == OutOfViewMode.First && !s.GpuBusy;
        return pool
            .OrderByDescending(p => Score(p, pressure, medianBytes, medianTriangles) * (preferOut && ViewRules.IsOut(p) ? ViewRules.Weight : 1.0))
            .ThenByDescending(p => p.Distance)
            .First();
    }

    /// <param name="waitingForView">Nobody picked only because everyone who fits is on screen, and the wait for that isn't over.</param>
    private Candidate? PickToShow(Snapshot s, Level level, bool memoryCounts, ViewRules view, out bool waitingForView)
    {
        waitingForView = false;
        var hidden = s.Players.Where(p => p.Hidden && p.Keep == Keep.None && !didNotHelp.Contains(p.Id)).ToList();
        var measured = hidden.Where(p => p.Measured).ToList();
        var medianBytes = ModFiles.Median(measured.Select(p => p.Bytes), 0);
        var medianTriangles = ModFiles.Median(measured.Select(p => p.Triangles), 0);
        Candidate? firstOnScreen = null;
        foreach (var p in hidden.OrderBy(p => Score(p, Pressure.FrameRate, medianBytes, medianTriangles)).ThenBy(p => p.Distance))
        {
            if (memoryCounts)
            {
                var added = (p.Measured ? p.Bytes : medianBytes) + BaseBytes;
                var after = (double)(s.MemoryUsage!.Value + (ulong)added) / s.MemoryBudget!.Value;
                if (after >= level.MemoryLimit - ReturnMemoryGap)
                    continue;
            }
            // Coming back off the screen, nobody pops in before your eyes; that's worth taking a pricier one first.
            if (!view.ReturnOutOfView || !p.InView)
            {
                viewWaitSince = null;
                return p;
            }
            firstOnScreen ??= p;
        }
        if (firstOnScreen == null)
        {
            // Nobody fits: the wait for a look away starts once someone does, not now.
            viewWaitSince = null;
            return null;
        }
        viewWaitSince ??= s.Now;
        if (s.Now - viewWaitSince.Value >= view.ReturnWait)
        {
            viewWaitSince = null;
            return firstOnScreen;
        }
        waitingForView = true;
        return null;
    }

    /// <summary>Frame-rate hides whose check is due: did the frame rate rise?</summary>
    private void JudgeFrameRateHides(Snapshot s)
    {
        var now = s.Now;
        foreach (var check in frameRateChecks.Where(c => now >= c.Due).ToList())
        {
            frameRateChecks.Remove(check);
            if (s.Fps is not { } fps || check.Before <= 0f)
                continue;
            var step = HelpGain;
            if (fps <= check.Before - step)
            {
                // Hiding someone can't lower the frame rate: something else did (the camera turned to the
                // crowd, people arrived). The run of misses starts over from a clean measurement.
                stepResults.Add(new CheckResult(check.Id, Pressure.FrameRate, check.Before, fps, CheckVerdict.Disturbed));
                frameRateMisses.Clear();
                continue;
            }
            var helped = fps - check.Before >= step;
            stepResults.Add(new CheckResult(check.Id, Pressure.FrameRate, check.Before, fps, helped ? CheckVerdict.Helped : CheckVerdict.TooLittle));
            if (helped)
            {
                frameRateMisses.Clear();
                RealRise();
                continue;
            }
            if (now < FrameRateIgnoredUntil)
            {
                // Hidden just before giving up, and it didn't help either: back with the others. Not a new run of
                // misses, which would start from a frame rate long gone once the frame rate counts again.
                didNotHelp.Add(check.Id);
                continue;
            }
            if (frameRateMisses.Count == 0)
                missBaseline = check.Before;
            frameRateMisses.Add(check.Id);
            if (frameRateMisses.Count < FrameRateMissLimit)
                continue;
            var missed = frameRateMisses.ToList();
            frameRateMisses.Clear();
            var bar = HelpGain;
            if (fps - missBaseline >= bar)
            {
                stepNotes.Add($"{missed.Count} hides together: {missBaseline:0.0} to {fps:0.0} fps. That helps, so it carries on.");
                RealRise();
                continue;
            }
            // Over a few seconds the frame rate wobbles more than a few players cost; what a player costs here
            // over the whole stay can still show that hiding them helps. That cost has no noise to rise above, so
            // the hides judged together must bring what one hide must bring to count (HelpGain): at a party on
            // 2026-12-11, four players at 0.5 ms each lift 30 fps by 1.9. Only a few times in a row without a
            // real rise, though (MaxCarryOn).
            if (carriedOn < MaxCarryOn && cost.AfterHiding(missBaseline, missed.Count) is { } expected
                && expected - missBaseline >= bar && cost.PerPlayerMs is { } perPlayer)
            {
                carriedOn++;
                carried.AddRange(missed);
                stepNotes.Add($"{missed.Count} hides together: {missBaseline:0.0} to {fps:0.0} fps, but here each player costs about {perPlayer:0.00} ms a frame (over {cost.Seconds / 60} min), so it carries on.");
                continue;
            }
            var pause = Backoff(PauseFirstMinutes, PauseCapMinutes, frameRateBackoff++);
            FrameRateIgnoredUntil = now + pause;
            didNotHelp.UnionWith(missed);
            didNotHelp.UnionWith(carried);
            var withCarried = carried.Count > 0 ? $", with the {carried.Count} hidden before on what a player costs here" : string.Empty;
            carried.Clear();
            carriedOn = 0;
            stepNotes.Add($"{missed.Count} hides together: {missBaseline:0.0} to {fps:0.0} fps. That isn't enough, so the frame rate doesn't count for {pause.TotalMinutes:0} minutes and they come back{withCarried}.");
        }
    }

    /// <summary>Memory hides whose check is due: did graphics memory drop?</summary>
    private void JudgeMemoryHides(Snapshot s)
    {
        var now = s.Now;
        foreach (var check in memoryChecks.Where(c => now >= c.Due).ToList())
        {
            memoryChecks.Remove(check);
            if (s.MemoryUsage is not { } usage)
                continue;
            var freed = (long)check.Before - (long)usage;
            if (freed <= -MemoryHelpBytes)
            {
                // Memory grew meanwhile (someone arrived, the game loaded something): doesn't count either way.
                stepResults.Add(new CheckResult(check.Id, Pressure.Memory, check.Before, usage, CheckVerdict.Disturbed));
                continue;
            }
            var helped = freed >= MemoryHelpBytes;
            stepResults.Add(new CheckResult(check.Id, Pressure.Memory, check.Before, usage, helped ? CheckVerdict.Helped : CheckVerdict.TooLittle));
            if (helped)
            {
                memoryMisses = 0;
                continue;
            }
            if (++memoryMisses >= MemoryMissLimit)
            {
                var pause = Backoff(PauseFirstMinutes, PauseCapMinutes, memoryBackoff++);
                MemoryIgnoredUntil = now + pause;
                memoryMisses = 0;
                stepNotes.Add($"{MemoryMissLimit} hides in a row freed less than {MemoryHelpBytes >> 20} MB each, so graphics memory doesn't count for {pause.TotalMinutes:0} minutes.");
            }
        }
    }

    /// <summary>first, 2×first, 4×first minutes and so on, at most cap.</summary>
    public static TimeSpan Backoff(int firstMinutes, int capMinutes, int round) =>
        TimeSpan.FromMinutes(Math.Min(capMinutes, firstMinutes << Math.Min(round, 5)));
}
