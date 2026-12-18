using Headroom.Core;
using Xunit.Abstractions;

namespace Headroom.Tests;

/// <summary>
/// A what-if run for a crowded venue (40 players, 5 friends, 20 fps with everyone visible, a 60 fps cap), not a real
/// test: it asserts nothing. To run it, remove Skip and use
/// dotnet test -c Release --filter "FullyQualifiedName~VenueSimulation" --logger "console;verbosity=detailed"
/// </summary>
public class VenueSimulation(ITestOutputHelper output)
{
    [Theory(Skip = "What-if run for tuning, see the class comment.")]
    [InlineData("medium", 1.0f, 0, 10f)]
    [InlineData("medium", 0.5f, 0, 10f)]
    [InlineData("medium", 0.25f, 0, 10f)]
    [InlineData("mild", 1.0f, 0, 10f)]
    [InlineData("mild", 0.5f, 0, 10f)]
    [InlineData("mild", 0.5f, 15, 20f)]
    [InlineData("mild", 0.25f, 15, 20f)]
    public void Simulation(string levelId, float gainPerHidden, int maxHidden, float near)
    {
        var level = Level.Resolve(levelId, 0, 0);
        var rng = new Random(7);
        // 40 players, 3 to 43 yalms away; 5 friends; a cap of 60 fps; 20 fps with everyone visible.
        var players = Enumerable.Range(1, 40).Select(i => new Candidate
        {
            Id = (uint)i,
            Name = $"P{i}",
            Distance = 3 + i,
            Drawn = true,
            Measured = true,
            Triangles = rng.Next(40_000, 400_000),
            Bytes = rng.Next(50, 900) * 1048576L,
        }).ToList();
        var friends = new HashSet<uint> { 4, 15, 22, 30, 37 };
        var hidden = new HashSet<uint>();
        var lastShown = new Dictionary<uint, DateTime>();
        var g = new Governor();
        var tracker = new FrameRateTracker();
        for (var i = 0; i < 3; i++)
            tracker.Add(60f); // arriving from a quiet place at the cap
        var t0 = new DateTime(2026, 12, 7, 21, 0, 0, DateTimeKind.Utc);
        var marks = new[] { 30, 60, 120, 300, 600, 900, 1200, 1800, 2700 };
        output.WriteLine($"{level.Label}, +{gainPerHidden} fps per hidden player, at most {(maxHidden == 0 ? "no limit" : maxHidden)}, near {near} y");
        for (var s = 0; s <= 2700; s++)
        {
            var now = t0.AddSeconds(s);
            var fps = Math.Min(60f, 20f + gainPerHidden * hidden.Count) + (float)(rng.NextDouble() - 0.5);
            tracker.Add(fps);
            var seen = players.Select(p =>
            {
                var keep = friends.Contains(p.Id) ? Keep.Friend : NearRule.IsNear(p.Distance, near, hidden.Contains(p.Id)) ? Keep.Near : Keep.None;
                return p with
                {
                    Hidden = hidden.Contains(p.Id),
                    Drawn = !hidden.Contains(p.Id),
                    Keep = keep,
                    LastShown = lastShown.GetValueOrDefault(p.Id, DateTime.MinValue),
                };
            }).ToList();
            var outcome = g.Step(new Snapshot(now, tracker.Average, tracker.Best, 3UL << 30, 8UL << 30, seen), level, maxHidden);
            foreach (var step in outcome.Steps)
            {
                if (step.Hide)
                {
                    hidden.Add(step.Id);
                }
                else
                {
                    hidden.Remove(step.Id);
                    lastShown[step.Id] = now;
                }
            }
            if (marks.Contains(s))
                output.WriteLine($"  {s / 60.0,5:0.0} min: hidden {hidden.Count,2}, fps {tracker.Average,4:0}, best {tracker.Best,4:0}, target {g.Target,4:0}, fps ignored {(now < g.FrameRateIgnoredUntil ? "yes" : "no")}");
        }
    }
}
