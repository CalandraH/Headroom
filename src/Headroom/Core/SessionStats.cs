namespace Headroom.Core;

/// <summary>
/// What happened since you logged in (or since the plugin started), per place: for "This session" in the window, so
/// an evening can be judged without reading the log.
/// </summary>
internal sealed class SessionStats
{
    /// <summary>One place, added up second by second.</summary>
    internal sealed class Row
    {
        public required string Name { get; set; }
        public int Seconds { get; set; }
        public int FpsSeconds { get; set; }
        public double FpsSum { get; set; }

        /// <summary>Seconds with a frame rate while Headroom was at work, so the target counted.</summary>
        public int WatchedFpsSeconds { get; set; }

        public int BelowTarget { get; set; }
        public long PlayersSum { get; set; }
        public long HiddenSum { get; set; }
        public int MostHidden { get; set; }

        public double? Fps => FpsSeconds > 0 ? FpsSum / FpsSeconds : null;
        public double? BelowShare => WatchedFpsSeconds > 0 ? (double)BelowTarget / WatchedFpsSeconds : null;
        public double Players => Seconds > 0 ? (double)PlayersSum / Seconds : 0;
        public double Hidden => Seconds > 0 ? (double)HiddenSum / Seconds : 0;
    }

    private readonly Dictionary<string, Row> rows = new(StringComparer.Ordinal);
    private readonly List<double> gains = [];
    private readonly Dictionary<Keep, long> keptSum = [];
    private int watchedSeconds;

    public SessionStats(DateTime now) => Since = now;

    public DateTime Since { get; private set; }
    public int Hides { get; private set; }
    public int MemoryHides { get; private set; }
    public int Returns { get; private set; }
    public int Helped { get; private set; }
    public int TooLittle { get; private set; }
    public int Disturbed { get; private set; }

    public void Reset(DateTime now)
    {
        Since = now;
        rows.Clear();
        gains.Clear();
        keptSum.Clear();
        watchedSeconds = 0;
        Hides = MemoryHides = Returns = Helped = TooLittle = Disturbed = 0;
    }

    /// <param name="fps">The frame rate this second, or null while the game window is in the background.</param>
    /// <param name="watching">Headroom was at work (not off or paused), so the target and the keep rules counted.</param>
    /// <param name="kept">Why each player who stays stays.</param>
    public void Second(string placeKey, string placeName, float? fps, float target, int players, int hidden, bool watching, IEnumerable<Keep> kept)
    {
        if (!rows.TryGetValue(placeKey, out var row))
            rows[placeKey] = row = new Row { Name = placeName };
        row.Name = placeName;
        row.Seconds++;
        if (fps is { } f && float.IsFinite(f) && f > 0f)
        {
            row.FpsSeconds++;
            row.FpsSum += f;
            if (watching)
            {
                row.WatchedFpsSeconds++;
                if (f < target)
                    row.BelowTarget++;
            }
        }
        row.PlayersSum += players;
        row.HiddenSum += hidden;
        row.MostHidden = Math.Max(row.MostHidden, hidden);
        if (!watching)
            return;
        watchedSeconds++;
        foreach (var k in kept)
            keptSum[k] = keptSum.GetValueOrDefault(k) + 1;
    }

    public void Hid(bool forMemory)
    {
        Hides++;
        if (forMemory)
            MemoryHides++;
    }

    public void Returned() => Returns++;

    public void Checked(CheckResult r)
    {
        switch (r.Verdict)
        {
            case CheckVerdict.Helped:
                Helped++;
                break;
            case CheckVerdict.TooLittle:
                TooLittle++;
                break;
            default:
                Disturbed++;
                return;
        }
        if (r.Pressure == Pressure.FrameRate)
            gains.Add(r.After - r.Before);
    }

    /// <summary>Longest stay first.</summary>
    public IReadOnlyList<Row> Rows => rows.Values.OrderByDescending(r => r.Seconds).ToList();

    /// <summary>What one frame-rate hide brought (median, fps), measured checks only.</summary>
    public double? MedianGain
    {
        get
        {
            if (gains.Count == 0)
                return null;
            var sorted = gains.Order().ToList();
            var mid = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        }
    }

    /// <summary>How many players each rule kept, on average while Headroom was at work. Most first.</summary>
    public IReadOnlyList<(Keep Keep, double Average)> Kept =>
        watchedSeconds == 0 ? [] : keptSum.Select(k => (k.Key, (double)k.Value / watchedSeconds)).OrderByDescending(k => k.Item2).ToList();

    public string HidesLine() =>
        Hides == 0 && Returns == 0
            ? "Nobody hidden yet."
            : $"Hid {Hides} ({Hides - MemoryHides} for the frame rate, {MemoryHides} for graphics memory), brought back {Returns}.";

    public string ChecksLine()
    {
        if (Helped + TooLittle + Disturbed == 0)
            return "No hide measured yet.";
        var line = $"Measured: {Helped} helped, {TooLittle} too little alone, {Disturbed} not counted.";
        return MedianGain is { } gain ? line + $" One hide for the frame rate brought {gain:+0.0;-0.0;0.0} fps (median)." : line;
    }

    public string KeptLine()
    {
        var kept = Kept.Where(k => k.Average >= 0.05).ToList();
        return kept.Count == 0
            ? "Staying because of a rule: nobody."
            : "Staying on average: " + string.Join(", ", kept.Select(k => $"{k.Average:0.0} {KeepText.Of(k.Keep)}")) + ".";
    }

    public static string RowLine(Row r) =>
        $"{r.Name}: {Duration(TimeSpan.FromSeconds(r.Seconds))}"
        + (r.Fps is { } fps ? $", {fps:0} fps" : ", frame rate not counted")
        + (r.BelowShare is { } below ? $", under the target {below * 100:0}% of the time" : string.Empty)
        + $", {r.Players:0} players, {r.Hidden:0.0} hidden (at most {r.MostHidden})";

    /// <summary>All of it as text, for Copy.</summary>
    public string Text(DateTime now)
    {
        var lines = new List<string> { $"Headroom, this session since {Since.ToLocalTime():HH:mm} ({Duration(now - Since)})" };
        lines.AddRange(Rows.Select(RowLine));
        lines.Add(HidesLine());
        lines.Add(ChecksLine());
        lines.Add(KeptLine());
        return string.Join("\n", lines);
    }

    /// <summary>"3 h 12 min", "12 min", "45 s".</summary>
    public static string Duration(TimeSpan t)
    {
        if (t < TimeSpan.Zero)
            t = TimeSpan.Zero;
        if (t.TotalHours >= 1)
            return $"{(int)t.TotalHours} h {t.Minutes} min";
        return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min" : $"{t.Seconds} s";
    }
}
