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

    /// <summary>
    /// The frame rate fell (or memory rose) for some other reason meanwhile, so it isn't a miss. All hides together
    /// (<see cref="Insistence.AllFactor"/>) still include the fall, or a swinging frame rate would add up to a gain.
    /// </summary>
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
/// walk back in and come back too often. If hiding stops helping (the slowdown is elsewhere), it stops hiding for that
/// measure for a while and returns those players; for the frame rate, what a player costs here over the whole stay
/// (<see cref="FrameCost"/>) can show that it still helps, and that those hidden before are worth keeping hidden. If
/// the frame rate falls as people come back, the rest stay hidden and it counts again.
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
    /// Players up to this far outside your "near" radius are at its edge, and go only when nobody further out is left
    /// (for memory: nobody whose hiding might free some).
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
    public static float RoomBar(float target, float best, float margin = RoomMargin) =>
        best > 0f ? Math.Min(target + margin, Math.Max(best - CapMargin, (target + best) / 2f)) : target + margin;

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
    /// After <see cref="MissLimit"/> hides that each brought less, they're judged together by the same bar:
    /// what the frame rate did during their checks must add up to what one hide must bring. One far player
    /// may bring only half a frame, but four of them bring two. (Noise over those 24 s reaches it about 1 case in 4,
    /// but a wrong "helps" costs only the next few hides, a wrong "give up" the frame rate for minutes.)
    /// The run ends without a verdict once the frame rate held the target for <see cref="Insistence.HeldFor"/>: until
    /// 0.4.9 it had no end, and on 2026-12-20 six of eight pauses judged hides spread over 33 to 312 s, most of that
    /// time at the target, by the frame rate before the first of them.
    /// </summary>
    public const float HelpGain = 1.7f;

    /// <summary>
    /// The frame rate fell by this much during a check: the scene changed (the camera turned to the crowd), and nothing
    /// measured before compares with now. In the logs it fell this far within 6 s on its own in 1 to 5 % of cases,
    /// against 12 to 24 % for <see cref="HelpGain"/>, which spoils only the one check.
    /// </summary>
    public const float SceneChange = 3 * HelpGain;

    /// <summary>
    /// Misses in a row before hides are judged together (and maybe given up): with 52 % of hides that help, four
    /// misses in a row happen by chance in 5 % of runs, three in 11 %. Giving up turns the frame rate off for minutes,
    /// so it should be rarer than 1 in 10. At a low frame rate it takes more of them (<see cref="MissLimit"/>).
    /// </summary>
    public const int FrameRateMissLimit = 4;

    /// <summary>
    /// What a far player is taken to cost a frame, in milliseconds, to say how many hides must show together
    /// (<see cref="MissLimit"/>): at a party on 2026-12-11 each drawn player cost about this much.
    /// </summary>
    public const double UsualCostMs = 0.5;

    /// <summary>
    /// However low the frame rate, a run of at most this many misses (72 s of them) waits to be judged together; all hides
    /// since it got low, <see cref="Insistence.AllFactor"/> times that.
    /// </summary>
    public const int MissLimitCap = 12;

    /// <summary>77 % of memory hides free <see cref="MemoryHelpBytes"/>, so two misses in a row happen by chance in 5 %.</summary>
    public const int MemoryMissLimit = 2;

    /// <summary>
    /// How many hides that each brought too little are judged together, starting from this frame rate: as many as bring
    /// <see cref="HelpGain"/> at <see cref="UsualCostMs"/> each, but at least <see cref="FrameRateMissLimit"/>. The
    /// longer a frame takes, the less the same milliseconds show in fps: four players at 0.5 ms lift 30 fps by 1.9 but
    /// 20 fps by 0.8, so with four at any frame rate, hiding could never prove itself where it is needed most.
    /// </summary>
    /// <param name="cap">But at most this many (<see cref="Insistence.MissCap"/>).</param>
    public static int MissLimit(float fps, int cap = MissLimitCap)
    {
        if (!(fps > 0f))
            return FrameRateMissLimit;
        var savedMs = 1000.0 / fps - 1000.0 / (fps + HelpGain);
        return (int)Math.Clamp(Math.Ceiling(savedMs / UsualCostMs), FrameRateMissLimit, cap);
    }

    /// <summary>
    /// How long the frame rate or memory doesn't count after giving up: first this, doubling each time. In the logs a
    /// try after the pause failed about 7 times in 10 whether the pause was 3 or 20 minutes, and a try took 2.2 minutes
    /// in the median; with 9 minutes, futile tries take at most a fifth of the time. For the frame rate it doubles only
    /// while it isn't clear that players cost something here (<see cref="PlayersCost"/>).
    /// </summary>
    public const int PauseFirstMinutes = 9;

    /// <summary>The longest pause: half of all crowds in the logs still had the same size (within a quarter) after 63 minutes.</summary>
    public const int PauseCapMinutes = 63;

    /// <summary>
    /// The frame rate fell this much since it was given up on, while at least <see cref="ReturnsToJudge"/> came back:
    /// hiding them seems to have helped. Twice what one hide must bring, since a few minutes wobble more than 6 s do.
    /// </summary>
    public const float ReturnLoss = 2 * HelpGain;

    /// <summary>
    /// With fewer back, a fall that large is almost surely something else: at the 0.3 to 0.6 ms a player costs in the logs,
    /// it takes 4 to 8 players at 40 fps, and 11 to 21 at 25 fps.
    /// </summary>
    public const int ReturnsToJudge = 5;

    /// <summary>
    /// The frame rate while people come back: the mean of this many seconds, without those in which someone loads in
    /// (<see cref="ReturnGrace"/>). Else the loading dips alone looked like a fall.
    /// </summary>
    public const int ReturnSamples = 10;

    /// <summary>
    /// The others stay for what a player costs at most this many times in a row. Then everyone comes back once, to see
    /// whether that is still true: the cost is learned over hours and hardly notices when it ends. If they are still
    /// worth it, the frame rate falls and stops the returns (<see cref="ReturnLoss"/>).
    /// </summary>
    public const int StayLimit = 3;

    /// <summary>
    /// Seconds below this say nothing about players: that is a frame rate limiter (some cap the game to 5 fps while
    /// they're away for the night).
    /// </summary>
    public const float SlowestCounted = 8f;

    /// <summary>A frame-rate hide waiting for its check: the frame rate when it happened.</summary>
    private sealed record FrameRateCheck(uint Id, DateTime Due, float Before, float Settled);

    /// <summary>A memory hide waiting for its check: graphics memory in use when it happened.</summary>
    private sealed record MemoryCheck(uint Id, DateTime Due, ulong Before);

    private readonly List<FrameRateCheck> frameRateChecks = [];
    private readonly List<MemoryCheck> memoryChecks = [];
    private readonly HashSet<uint> didNotHelp = [];

    /// <summary>Those of <see cref="didNotHelp"/> whose hiding freed no memory: they fit back in however full it is.</summary>
    private readonly HashSet<uint> freedNothing = [];

    /// <summary>
    /// Whose last memory hide freed nothing, hidden or not: they go last the next time, so that others are tried. Else
    /// the same two could be hidden, given up on and brought back after every pause.
    /// </summary>
    private readonly HashSet<uint> triedForMemory = [];

    /// <summary>
    /// Hides to judge together, by what the frame rate did from each hide to its check. What it did in between isn't
    /// theirs (people arrived, the game was in the background). While someone loads in, <see cref="Settled"/> stands in
    /// for the frame rate: their dip would look like a loss, or its end like a gain.
    /// Players shown again stay in the count, or a walk through a crowd would never get to a verdict. What hiding them
    /// brought is gone again, so <see cref="JudgeTogether"/> asks less of the rest.
    /// </summary>
    private sealed class Run
    {
        private readonly List<(uint Id, bool Helped)> hidden = [];

        /// <summary>How many hides were checked.</summary>
        public int Count { get; private set; }

        /// <summary>How many of those players are still hidden.</summary>
        public int Hidden => hidden.Count;

        public float Gain { get; private set; }

        /// <summary>The frame rate at the last check.</summary>
        public float After { get; private set; }

        /// <summary>What it would have been there without these hides.</summary>
        public float Before => Math.Max(1f, After - Gain);

        /// <summary>Those still hidden that didn't help on their own.</summary>
        public List<uint> Useless => hidden.Where(h => !h.Helped).Select(h => h.Id).ToList();

        public void Add(uint id, float before, float after, bool helped)
        {
            hidden.Add((id, helped));
            Count++;
            Gain += after - before;
            After = after;
        }

        /// <summary>This player is shown again.</summary>
        public void Remove(uint id) => hidden.RemoveAll(h => h.Id == id);

        public void Clear()
        {
            hidden.Clear();
            Count = 0;
            Gain = 0f;
        }
    }

    /// <summary>Hides in a row that each brought too little.</summary>
    private readonly Run misses = new();

    /// <summary>
    /// Every hide checked since the frame rate fell under the target (or since the last verdict). Unlike
    /// <see cref="misses"/>, single checks don't start it over, except a <see cref="SceneChange"/>.
    /// </summary>
    private readonly Run struggle = new();

    /// <summary>
    /// Those still hidden for the frame rate, whether that seemed to help or not: after giving up they all come back,
    /// unless they are worth it together (<see cref="Insistence.StayWorth"/>).
    /// </summary>
    private readonly HashSet<uint> hiddenForFrameRate = [];

    /// <summary>
    /// The steady frame rate when it was given up on last, or right before the first return since; null once those returns
    /// are no longer watched.
    /// </summary>
    private float? gaveUpAt;

    /// <summary>The last seconds since then, see <see cref="ReturnSamples"/>.</summary>
    private readonly Queue<float> sinceGivenUp = new();

    /// <summary>How many of those hidden for the frame rate came back since, because hiding them gained too little.</summary>
    private int backSince;

    /// <summary>How many times in a row the others stayed only for what a player costs (<see cref="StayLimit"/>).</summary>
    private int stayedOnCost;

    private Insistence insistence = Insistence.Of(Priority.Balanced);

    private readonly List<CheckResult> stepResults = [];
    private readonly List<string> stepNotes = [];

    /// <summary>Since when the frame rate has been at or above the target without a break.</summary>
    private DateTime? targetHeldSince;

    private DateTime nextHide;
    private DateTime nextShow;
    private DateTime lastShow = DateTime.MinValue;
    private int playersAtShow;
    private DateTime graceSince = DateTime.MinValue;

    /// <summary>The frame rate before that, see <see cref="Settled"/>.</summary>
    private float? beforeLoading;
    private DateTime lastFlip = DateTime.MinValue;
    private DateTime? calmSince;
    private DateTime? viewWaitSince;
    private DateTime? stuckSince;
    private DateTime? memoryHighSince;

    /// <summary>Memory hides in a row that freed too little: if memory is given up on, they come back.</summary>
    private readonly List<uint> memoryMisses = [];

    private int frameRateBackoff;
    private int memoryBackoff;
    private readonly FrameCost cost = new();

    /// <summary>Judgements carried on by the cost alone since the last real rise (<see cref="Insistence.CarryOn"/>).</summary>
    private int carriedOn;

    /// <summary>Those hidden in them: if it gives up after all, they come back with the rest.</summary>
    private readonly List<uint> carried = [];

    /// <summary>
    /// The same after <see cref="Insistence.AllFactor"/>, which carries on only once: of so many hides, one nearly always seems
    /// to help by chance, so a single one doesn't clear this. Only hides that helped together do, or the target held.
    /// </summary>
    private readonly List<uint> carriedAll = [];

    /// <summary>What a drawn player costs the frame in this place, learned over the stay.</summary>
    public FrameCost Cost => cost;

    /// <summary>
    /// It is clear that players cost frame rate here, and enough to matter: at least half of <see cref="UsualCostMs"/>.
    /// With less, trying again every few minutes only makes people come and go.
    /// </summary>
    private bool PlayersCost => cost.PerPlayerMs >= UsualCostMs / 2;

    /// <summary>The frame rate defended in the last step.</summary>
    public float Target { get; private set; }

    public TimeSpan CalmWait { get; private set; } = FirstCalm;

    /// <summary>What the hide of the last step did to <see cref="CalmWait"/>, for the log.</summary>
    public Flip HideFlip { get; private set; }

    /// <summary>Until then the frame rate doesn't count: hiding people didn't lift it.</summary>
    public DateTime FrameRateIgnoredUntil { get; private set; }

    /// <summary>
    /// Until then graphics memory hides nobody: hiding people didn't free any, or nobody was left to hide
    /// (<see cref="MemoryStuck"/>). It still decides who fits back in.
    /// </summary>
    public DateTime MemoryIgnoredUntil { get; private set; }

    /// <summary>Why memory was given up on last: it stayed high with nobody left to hide, not because hides freed nothing.</summary>
    public bool MemoryStuck { get; private set; }

    /// <summary>Hidden players whose hiding didn't help; they come back first.</summary>
    public IReadOnlySet<uint> DidNotHelp => didNotHelp;

    /// <summary>
    /// For a pause (group pose, cutscene, "show everyone", a ward change): everyone is shown, so pending checks and
    /// timers go. What it learned stays: ignored measures, how long they're ignored next time, the wait before returns.
    /// Only where players clearly cost frame rate, it counts again at once: it was given up on because hiding even more
    /// brought nothing, and now nobody is hidden.
    /// </summary>
    public void Pause()
    {
        frameRateChecks.Clear();
        memoryChecks.Clear();
        didNotHelp.Clear();
        freedNothing.Clear();
        hiddenForFrameRate.Clear();
        gaveUpAt = null;
        stayedOnCost = 0;
        if (PlayersCost)
            FrameRateIgnoredUntil = default;
        misses.Clear();
        struggle.Clear();
        carriedOn = 0;
        carried.Clear();
        carriedAll.Clear();
        memoryMisses.Clear();
        targetHeldSince = null;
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
        triedForMemory.Clear();
        lastFlip = DateTime.MinValue;
        frameRateBackoff = 0;
        memoryBackoff = 0;
        CalmWait = FirstCalm;
        FrameRateIgnoredUntil = default;
        MemoryIgnoredUntil = default;
    }

    /// <param name="maxHidden">Hide at most this many players; 0 for no limit.</param>
    /// <param name="view">How players off the screen count; null: like everyone else.</param>
    /// <param name="priority">What matters more while hiding brings little.</param>
    public Outcome Step(Snapshot s, Level level, int maxHidden = 0, ViewRules? view = null, Priority priority = Priority.Balanced)
    {
        view ??= ViewRules.Off;
        insistence = Insistence.Of(priority);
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
            StartGrace(s, steps);
        var loadingIn = now - graceSince < ReturnGrace;
        var ours = s.Players.Where(p => p.Hidden && p.Keep == Keep.None).ToList();
        didNotHelp.IntersectWith(ours.Select(p => p.Id));
        freedNothing.IntersectWith(didNotHelp);
        hiddenForFrameRate.IntersectWith(ours.Select(p => p.Id));

        // What a drawn player costs here: not while someone loads in (that dip is the loading), nor at the best frame
        // rate (there the frame rate cap is the limit).
        if (s.Fps is >= SlowestCounted and var measured && !loadingIn && (s.BestFps <= 0f || measured < s.BestFps - CapMargin))
            cost.Add(s.Players.Count(p => !p.Hidden && p.Drawn), measured);

        Target = FrameRateTracker.Target(level.TargetFps, s.BestFps);
        var memoryKnown = s.MemoryUsage.HasValue && s.MemoryBudget is > 0;
        var share = memoryKnown ? (double)s.MemoryUsage!.Value / s.MemoryBudget!.Value : 0.0;
        // Room in memory to bring people back, also while memory doesn't count: that only stops more hiding, a full card
        // is still full. (On 2026-12-20, 16 players came back during such pauses with memory over the limit, up to
        // 119 % of the budget.)
        var memoryRoom = !memoryKnown || share < level.MemoryLimit - MemoryGap;

        EndOldRuns(s);
        JudgeReturns(s);
        JudgeFrameRateHides(s, memoryRoom);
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
            Returned(s, steps);
            viewWaitSince = null;
            return Done(steps, $"Bringing players back down to your limit of {maxHidden}.");
        }
        if (CalmWait > FirstCalm && now - lastFlip > CalmForgotten)
            CalmWait = FirstCalm;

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
                if (pressure == Pressure.FrameRate)
                    JudgeWithoutMore(s, memoryRoom, soonMore: false);
                return Done(steps, $"Your game is struggling, but {maxHidden} hidden is your limit.");
            }
            var victim = PickToHide(s, pressure, view, triedForMemory, out var waitingForView, out var holdingEdge);
            // If someone may still go, only not right now (on screen, held at the edge, just back), there's more to come.
            if (victim == null && pressure == Pressure.FrameRate)
                JudgeWithoutMore(s, memoryRoom, soonMore: s.Players.Any(p => !p.Hidden && p.Drawn && p.Keep == Keep.None));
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
                // memory). With nobody left to hide, stop hiding for it for a while. Those hidden come back once they
                // fit, or now if hiding them freed nothing.
                if (memoryHigh)
                {
                    stuckSince ??= now;
                    if (now - stuckSince.Value >= StuckLimit)
                    {
                        GiveUpOnMemory(now, stuck: true);
                        stuckSince = null;
                        return Done(steps, "Graphics memory stays high with nobody left to hide, so memory doesn't count for a while.");
                    }
                }
                return Done(steps, "Your game is struggling, and nobody is left to hide right now.");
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
            {
                memoryChecks.Add(new MemoryCheck(victim.Id, now + MemoryCheckDelay, s.MemoryUsage ?? 0));
            }
            else
            {
                frameRateChecks.Add(new FrameRateCheck(victim.Id, now + FrameRateCheckDelay, s.Fps ?? 0f, Settled(s)));
                hiddenForFrameRate.Add(victim.Id);
            }
            nextHide = now + (memoryHigh && !frameRateHides ? HideGapMemory : HideGapFrameRate);
            return Done(steps, status);
        }
        // Still low here only because someone is loading in (ReturnGrace).
        if (frameRateLow)
            return Done(steps, "Someone just came back and is loading in: waiting a moment.");

        stuckSince = null;
        var frameRateIgnored = now < FrameRateIgnoredUntil;
        var roomBar = RoomBar(Target, s.BestFps, insistence.RoomMargin);
        // The calm wait runs while the last 10 seconds are above the bar, so a dip of a second or two doesn't start it
        // over (in Limsa on 2026-12-09 such dips kept 14 people hidden for minutes at 55 to 60 fps). A return needs
        // the last 3 seconds above the bar too: a glance at the sea isn't room.
        // Not counting the frame rate isn't room either: it only stops more hiding. Those whose hiding helped stay
        // hidden (at a venue on 2026-12-08, bringing all 13 back took it from about 40 to 34 fps).
        var steady = s.SteadyFps ?? s.Fps;
        var steadyRoom = s.Fps.HasValue && steady is { } st && st >= roomBar;
        var frameRateRoom = steadyRoom && s.Fps!.Value >= roomBar;
        // Players whose hiding didn't help come back first, as long as memory allows.
        var useless = ours.Where(p => didNotHelp.Contains(p.Id) && MayReturn(p)).ToList();
        bool MayReturn(Candidate p)
        {
            // Hidden for memory without freeing any: they don't fill it when they return either. But what their hiding did
            // for the frame rate was never checked, so not right at the target, where they could pull it under again.
            if (freedNothing.Contains(p.Id))
                return frameRateIgnored || steady is not { } held || held >= Math.Min(Target + HelpGain, roomBar);
            return memoryRoom || p.Measured && p.Bytes + BaseBytes < MemoryHelpBytes;
        }
        if (now >= nextShow)
        {
            var back = useless.OrderBy(p => p.Distance).FirstOrDefault();
            if (back != null)
            {
                // These come back at once, on screen or not: hiding them cost you players for nothing.
                steps.Add(new Step(false, back.Id, "hiding gained too little"));
                didNotHelp.Remove(back.Id);
                if (hiddenForFrameRate.Contains(back.Id))
                    backSince++;
                viewWaitSince = null;
                nextShow = now + ShowGap;
                Returned(s, steps);
                return Done(steps, "Hiding didn't help, so bringing those players back.");
            }
        }

        // Low, but not counted for now: say so instead of "all fine" or "headroom to spare".
        var ignoredLow = frameRateIgnored && s.Fps is { } current && current < Target;
        var countsAgain = CountsAgain(FrameRateIgnoredUntil, now);
        var full = memoryKnown && share > level.MemoryLimit;

        if (!s.Players.Any(p => p.Hidden && p.Keep == Keep.None))
        {
            calmSince = null;
            viewWaitSince = null;
            return Done(steps, ignoredLow
                ? $"Frame rate is low, but hiding didn't lift it. {countsAgain}"
                : !full
                    ? "All fine: no need to hide anyone."
                    : !memoryCounts
                        ? $"Graphics memory is full, but hiding couldn't fix that. {CountsAgain(MemoryIgnoredUntil, now)}"
                        : s.MemoryCanHide
                            ? "Graphics memory is full: hiding starts if it stays that way."
                            : "Graphics memory is full, but nobody is hidden for that while the game is in the background.");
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
            var back = PickToShow(s, level, memoryKnown, view, out var waitingForView);
            if (back != null)
            {
                steps.Add(new Step(false, back.Id, "enough headroom"));
                nextShow = now + ShowGap;
                Returned(s, steps);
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
        if (useless.Count > 0)
        {
            return Done(steps, ignoredLow
                ? $"Hiding didn't lift the frame rate, so people come back. {countsAgain}"
                : "Hiding didn't help, so bringing those players back.");
        }
        if (ignoredLow && !memoryRoom && didNotHelp.Count > 0)
            return Done(steps, $"Hiding didn't lift the frame rate, but graphics memory is too full to bring people back. {countsAgain}");
        // The others stay hidden while the frame rate is low, as they would without giving up.
        if (ignoredLow)
            return Done(steps, $"Hiding more didn't lift the frame rate, so nobody else is hidden for now. {countsAgain}");
        if (!memoryRoom)
        {
            return Done(steps, !full ? "Holding: graphics memory is still close to the limit."
                : memoryCounts ? "Holding: graphics memory is over the limit."
                : $"Holding: graphics memory is full, but hiding couldn't fix that. {CountsAgain(MemoryIgnoredUntil, now)}");
        }
        return Done(steps, "Holding: waiting for some room before bringing anyone back.");
    }

    private static string CountsAgain(DateTime until, DateTime now) =>
        $"It counts again in {Math.Max(1, Math.Ceiling((until - now).TotalMinutes)):0} min.";

    private Outcome Done(List<Step> steps, string status) => new(steps, status, stepResults.ToList(), stepNotes.ToList());

    /// <summary>Headroom brought someone back: a hide soon after may count as flipping, and they load in first.</summary>
    private void Returned(Snapshot s, List<Step> steps)
    {
        lastShow = s.Now;
        StartGrace(s, steps);
        playersAtShow = s.Players.Count;
    }

    private void StartGrace(Snapshot s, List<Step> steps)
    {
        // While someone else is still loading in, the frame rate from before them stands.
        if (s.Now - graceSince >= KeptGraceGap)
        {
            // Back before their own check: what hiding them brought was never counted, so its end mustn't count either.
            var cut = frameRateChecks.FirstOrDefault(c => steps.Any(x => !x.Hide && x.Id == c.Id));
            beforeLoading = cut?.Settled ?? s.Fps;
        }
        graceSince = s.Now;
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
    private static Candidate? PickToHide(Snapshot s, Pressure pressure, ViewRules view, IReadOnlySet<uint> triedForMemory,
        out bool waitingForView, out bool holdingEdge)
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
            // "only they go", someone further out on screen is waited for rather than taking the edge. For memory, those
            // further out who freed nothing the last time don't hold the edge back.
            var edge = s.NearRadius + EdgeBand;
            var further = pool.Where(p => p.Distance > edge && !(pressure == Pressure.Memory && triedForMemory.Contains(p.Id))).ToList();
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
            .OrderBy(p => pressure == Pressure.Memory && triedForMemory.Contains(p.Id))
            .ThenByDescending(p => Score(p, pressure, medianBytes, medianTriangles) * (preferOut && ViewRules.IsOut(p) ? ViewRules.Weight : 1.0))
            .ThenByDescending(p => p.Distance)
            .First();
    }

    /// <param name="waitingForView">Nobody picked only because everyone who fits is on screen, and the wait for that isn't over.</param>
    private Candidate? PickToShow(Snapshot s, Level level, bool memoryKnown, ViewRules view, out bool waitingForView)
    {
        waitingForView = false;
        var hidden = s.Players.Where(p => p.Hidden && p.Keep == Keep.None && !didNotHelp.Contains(p.Id)).ToList();
        var measured = hidden.Where(p => p.Measured).ToList();
        var medianBytes = ModFiles.Median(measured.Select(p => p.Bytes), 0);
        var medianTriangles = ModFiles.Median(measured.Select(p => p.Triangles), 0);
        Candidate? firstOnScreen = null;
        foreach (var p in hidden.OrderBy(p => Score(p, Pressure.FrameRate, medianBytes, medianTriangles)).ThenBy(p => p.Distance))
        {
            if (memoryKnown)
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

    /// <summary>
    /// What is still being judged must still be true. A player shown again isn't checked any more (it would measure
    /// nothing) and can't be brought back. Once the frame rate held the target for a while, the hides so far did what
    /// they were for.
    /// </summary>
    private void EndOldRuns(Snapshot s)
    {
        var back = s.Players.Where(p => !p.Hidden).Select(p => p.Id).ToHashSet();
        frameRateChecks.RemoveAll(c => back.Contains(c.Id));
        memoryChecks.RemoveAll(c => back.Contains(c.Id));
        foreach (var id in back)
        {
            misses.Remove(id);
            struggle.Remove(id);
            memoryMisses.Remove(id);
            carried.Remove(id);
            carriedAll.Remove(id);
        }

        if (s.Fps is { } fps && fps >= Target)
            targetHeldSince ??= s.Now;
        else
            targetHeldSince = null;
        if (targetHeldSince is { } since && s.Now - since >= insistence.HeldFor)
        {
            misses.Clear();
            struggle.Clear();
            carriedAll.Clear();
        }
    }

    /// <summary>
    /// The frame rate without the dip of someone loading in: for <see cref="KeptGraceGap"/> after a return, the one
    /// from before it.
    /// </summary>
    private float Settled(Snapshot s) => s.Now - graceSince < KeptGraceGap && beforeLoading is { } before ? before : s.Fps ?? 0f;

    /// <summary>Frame-rate hides whose check is due: did the frame rate rise?</summary>
    private void JudgeFrameRateHides(Snapshot s, bool memoryRoom)
    {
        var now = s.Now;
        foreach (var check in frameRateChecks.Where(c => now >= c.Due).ToList())
        {
            frameRateChecks.Remove(check);
            if (s.Fps is not { } fps || check.Before <= 0f)
                continue;
            var gain = fps - check.Before;
            var verdict = gain >= HelpGain ? CheckVerdict.Helped : gain <= -HelpGain ? CheckVerdict.Disturbed : CheckVerdict.TooLittle;
            stepResults.Add(new CheckResult(check.Id, Pressure.FrameRate, check.Before, fps, verdict));
            if (now < FrameRateIgnoredUntil)
            {
                // Hidden just before giving up. If it didn't help either: back with the others. Not the start of a new
                // run: the next try is judged by its own hides.
                if (verdict == CheckVerdict.TooLittle)
                    didNotHelp.Add(check.Id);
                continue;
            }
            if (gain <= -SceneChange)
                struggle.Clear();
            else
                struggle.Add(check.Id, check.Settled, Settled(s), verdict == CheckVerdict.Helped);
            if (verdict == CheckVerdict.TooLittle)
            {
                misses.Add(check.Id, check.Settled, Settled(s), helped: false);
            }
            else
            {
                // Disturbed: hiding someone can't lower the frame rate, something else did (the camera turned to the
                // crowd, people arrived). Either way the run of misses starts over from a clean measurement.
                misses.Clear();
                if (verdict == CheckVerdict.Helped)
                    RealRise();
            }
            // At the target there's nothing to give up on: if it holds, the run is over, else the next check judges it.
            if (fps >= Target)
                continue;
            if (misses.Count >= MissLimit(misses.Before, insistence.MissCap))
                JudgeTogether(s, misses, memoryRoom);
            else if (struggle.Count >= insistence.AllFactor * MissLimit(struggle.Before, insistence.MissCap))
                JudgeTogether(s, struggle, memoryRoom);
        }
    }

    /// <summary>
    /// Still low, but nobody more can be hidden right now: at a low frame rate the run may never reach
    /// <see cref="MissLimit"/>, so the hides are judged as they are, from <see cref="FrameRateMissLimit"/> on.
    /// </summary>
    /// <param name="soonMore">
    /// Someone may go soon (out of view, after <see cref="EdgeHold"/> or <see cref="RecentlyShown"/>): then hides that
    /// weren't all misses are judged only from <see cref="MissLimit"/> on.
    /// </param>
    private void JudgeWithoutMore(Snapshot s, bool memoryRoom, bool soonMore)
    {
        if (s.Fps is null || frameRateChecks.Count > 0)
            return;
        if (misses.Count >= FrameRateMissLimit)
            JudgeTogether(s, misses, memoryRoom);
        else if (struggle.Count >= (soonMore ? MissLimit(struggle.Before, insistence.MissCap) : FrameRateMissLimit))
            JudgeTogether(s, struggle, memoryRoom);
    }

    /// <summary>
    /// The frame rate these hides must bring together: <see cref="HelpGain"/>, or if they are fewer than it takes at
    /// this frame rate (<see cref="JudgeWithoutMore"/>), their share of the milliseconds that means.
    /// </summary>
    public static float TogetherBar(float baseline, int hides, int cap = MissLimitCap)
    {
        var limit = MissLimit(baseline, cap);
        if (hides >= limit || !(baseline > 0f))
            return HelpGain;
        var frame = 1000.0 / baseline;
        var saved = (frame - 1000.0 / (baseline + HelpGain)) * hides / limit;
        return (float)(1000.0 / (frame - saved) - baseline);
    }

    /// <summary>
    /// Did these hides bring enough together? If not, the frame rate is given up on, and everyone hidden for it comes
    /// back. Only those that didn't help on their own do if the others are clearly worth it: at a party on 2026-12-27
    /// the last 4 hides brought nothing at 29 fps, one under the target. That said nothing about the 66 before them, but
    /// they all came back, and the frame rate fell to 18 for 36 minutes.
    /// </summary>
    private void JudgeTogether(Snapshot s, Run run, bool memoryRoom)
    {
        var now = s.Now;
        var hides = run.Count;
        var before = run.Before;
        var gain = run.Gain;
        var useless = run.Useless;
        var measured = $"{hides} hides together: {before:0.0} to {run.After:0.0} fps";
        // Those back already took their gain with them: the rest must bring only their share, but at least half the
        // bar, since noise alone reaches less too often.
        var limit = MissLimit(before, insistence.MissCap);
        var bar = TogetherBar(before, Math.Min(hides, Math.Max(run.Hidden, (limit + 1) / 2)), insistence.MissCap);
        misses.Clear();
        struggle.Clear();
        if (gain >= bar)
        {
            stepNotes.Add($"{measured}. That helps, so it carries on.");
            RealRise();
            carriedAll.Clear();
            stayedOnCost = 0;
            return;
        }
        // Over a few seconds the frame rate wobbles more than a few players cost; what a player costs here
        // over the whole stay can still show that hiding them helps. That cost has no noise to rise above, so
        // the hides judged together must bring the same bar: at a party on 2026-12-11, four players at 0.5 ms
        // each lift 30 fps by 1.9. Only a few times in a row without a real rise, though (Insistence.CarryOn).
        var all = hides >= insistence.AllFactor * limit;
        if (carriedOn < insistence.CarryOn && !(all && carriedAll.Count > 0) && cost.AfterHiding(before, hides) is { } expected
            && expected - before >= bar && cost.PerPlayerMs is { } perPlayer)
        {
            carriedOn++;
            (all ? carriedAll : carried).AddRange(useless);
            stepNotes.Add($"{measured}, but here each player costs about {perPlayer:0.00} ms a frame (over {cost.Seconds / 60} min), so it carries on.");
            return;
        }
        // Where players clearly cost frame rate, it's worth trying again soon: this time was bad luck, or the rest is
        // something else for now.
        var pause = PlayersCost
            ? TimeSpan.FromMinutes(PauseFirstMinutes)
            : Backoff(PauseFirstMinutes, PauseCapMinutes, frameRateBackoff++);
        FrameRateIgnoredUntil = now + pause;
        // The steady one is 0 for the first seconds after the window was minimised.
        gaveUpAt = s.SteadyFps is > 0f ? s.SteadyFps : s.Fps;
        sinceGivenUp.Clear();
        backSince = 0;
        var back = useless.Concat(carried).Concat(carriedAll).ToHashSet();
        // What those hidden before are worth together, by what a player costs here.
        var others = hiddenForFrameRate.Count(id => !back.Contains(id));
        var without = cost.AfterShowing(run.After, others);
        var worthIt = stayedOnCost < StayLimit && others > 0 && run.After - without >= Math.Max(HelpGain, insistence.StayWorth);
        stayedOnCost = worthIt ? stayedOnCost + 1 : 0;
        // That also overrules an earlier verdict on those still waiting to come back.
        if (worthIt)
            didNotHelp.ExceptWith(hiddenForFrameRate);
        didNotHelp.UnionWith(back);
        var everyone = !worthIt && insistence.StayWorth > 0f;
        if (everyone)
            didNotHelp.UnionWith(hiddenForFrameRate);
        var earlier = carried.Count + carriedAll.Count;
        var withCarried = earlier > 0 && !everyone ? $", with the {earlier} hidden before on what a player costs here" : string.Empty;
        var stay = worthIt ? $". The other {others} stay hidden: without them it would be about {without:0} fps" : string.Empty;
        carried.Clear();
        carriedAll.Clear();
        carriedOn = 0;
        var who = everyone ? "everyone hidden for it comes back"
            : useless.Count < hides ? "those that didn't help on their own come back"
            : "they come back";
        var once = memoryRoom ? string.Empty : " once graphics memory has room";
        stepNotes.Add($"{measured}. That isn't enough, so the frame rate doesn't count for {pause.TotalMinutes:0} minutes and {who}{once}{withCarried}{stay}.");
    }

    /// <summary>
    /// While people come back after giving up: if the frame rate clearly falls, hiding them seems to have helped after all.
    /// Then the rest stay hidden, and the frame rate counts again.
    /// </summary>
    private void JudgeReturns(Snapshot s)
    {
        if (s.Now >= FrameRateIgnoredUntil)
            gaveUpAt = null;
        // Full graphics memory can hold the first return for minutes: what happened meanwhile isn't theirs.
        if (gaveUpAt != null && backSince == 0 && s.SteadyFps is > 0f and var still)
            gaveUpAt = still;
        if (gaveUpAt is not { } before || s.Fps is not { } fps || s.Now - graceSince < ReturnGrace)
            return;
        sinceGivenUp.Enqueue(fps);
        if (sinceGivenUp.Count > ReturnSamples)
            sinceGivenUp.Dequeue();
        if (backSince < ReturnsToJudge || sinceGivenUp.Count < ReturnSamples)
            return;
        var after = sinceGivenUp.Average();
        var waiting = didNotHelp.Count(hiddenForFrameRate.Contains);
        if (before - after < ReturnLoss || waiting == 0)
            return;
        didNotHelp.ExceptWith(hiddenForFrameRate);
        FrameRateIgnoredUntil = s.Now;
        gaveUpAt = null;
        // Hiding goes on because of this, not because the last return came too early.
        lastShow = DateTime.MinValue;
        stepNotes.Add($"{backSince} came back: {before:0.0} to {after:0.0} fps. So hiding seems to help: the other {waiting} stay hidden, and the frame rate counts again.");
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
                memoryMisses.Clear();
                triedForMemory.Remove(check.Id);
                continue;
            }
            memoryMisses.Add(check.Id);
            triedForMemory.Add(check.Id);
            if (memoryMisses.Count >= MemoryMissLimit)
            {
                var pause = GiveUpOnMemory(now, stuck: false);
                stepNotes.Add($"{MemoryMissLimit} hides in a row freed less than {MemoryHelpBytes >> 20} MB each, so nobody is hidden for graphics memory for {pause.TotalMinutes:0} minutes, and they come back once the frame rate has some room.");
            }
        }
    }

    /// <summary>
    /// Memory hides nobody for a while. Those hidden last without freeing anything come back (on 2026-12-20 two such
    /// players stayed hidden for 51 and 58 minutes); those whose hiding freed memory stay until they fit again.
    /// </summary>
    private TimeSpan GiveUpOnMemory(DateTime now, bool stuck)
    {
        var pause = Backoff(PauseFirstMinutes, PauseCapMinutes, memoryBackoff++);
        MemoryIgnoredUntil = now + pause;
        MemoryStuck = stuck;
        didNotHelp.UnionWith(memoryMisses);
        freedNothing.UnionWith(memoryMisses);
        memoryMisses.Clear();
        return pause;
    }

    /// <summary>first, 2×first, 4×first minutes and so on, at most cap.</summary>
    public static TimeSpan Backoff(int firstMinutes, int capMinutes, int round) =>
        TimeSpan.FromMinutes(Math.Min(capMinutes, firstMinutes << Math.Min(round, 5)));
}
