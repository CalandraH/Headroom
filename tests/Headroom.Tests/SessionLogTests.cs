using System.Text.Json;
using Headroom.Game;

namespace Headroom.Tests;

public class SessionLogTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"headroom-log-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
    }

    private List<JsonElement> Lines()
    {
        var file = Directory.GetFiles(folder, "headroom-*.jsonl").Single();
        return File.ReadAllLines(file).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
    }

    [Fact]
    public void Players_get_stable_numbers_instead_of_names()
    {
        using var log = new SessionLog(folder);
        Assert.Equal("P1", log.IdOf("Some One@World"));
        Assert.Equal("P2", log.IdOf("Other Person@World"));
        Assert.Equal("P1", log.IdOf("Some One@World"));
    }

    [Fact]
    public void Writes_one_json_object_per_line_with_time_and_kind()
    {
        using (var log = new SessionLog(folder))
        {
            log.Write("sample", new { fps = 21.5, hidden = 3, paused = (string?)null });
            log.Write("hide", new { id = log.IdOf("Some One@World"), textureMb = 120 });
            log.Write("stop", new { });
        }
        var lines = Lines();
        Assert.Equal(["sample", "hide", "stop"], lines.Select(l => l.GetProperty("kind").GetString()));
        Assert.All(lines, l => Assert.True(DateTime.TryParse(l.GetProperty("t").GetString(), out _)));
        Assert.Equal(21.5, lines[0].GetProperty("fps").GetDouble());
        Assert.False(lines[0].TryGetProperty("paused", out _)); // nulls are left out
        Assert.Equal("P1", lines[1].GetProperty("id").GetString());
        Assert.DoesNotContain("Some One", File.ReadAllText(Directory.GetFiles(folder).Single()));
    }

    [Fact]
    public void Lines_that_could_not_be_written_come_with_the_next_batch()
    {
        using (var log = new SessionLog(folder))
        {
            Directory.CreateDirectory(folder);
            using (new FileStream(log.TodayFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                log.Write("sample", new { fps = 20 });
                log.Flush();
                Assert.NotNull(log.Problem);
            }
            log.Write("sample", new { fps = 21 });
            log.Flush();
            Assert.Null(log.Problem);
        }
        Assert.Equal([20, 21], Lines().Select(l => l.GetProperty("fps").GetInt32()));
    }

    [Fact]
    public void Writes_nothing_while_switched_off()
    {
        using (var log = new SessionLog(folder) { Enabled = false })
            log.Write("sample", new { fps = 30 });
        Assert.False(Directory.Exists(folder) && Directory.GetFiles(folder).Length > 0);
    }

    [Fact]
    public void A_line_goes_to_the_file_of_its_own_day()
    {
        var lateLastNight = DateTime.Today.AddSeconds(-1);
        using (var log = new SessionLog(folder))
        {
            log.Write("sample", new { fps = 30 }, lateLastNight);
            log.Write("sample", new { fps = 31 }, DateTime.Today.AddSeconds(1));
        }
        var yesterday = Path.Combine(folder, $"headroom-{lateLastNight:yyyy-MM-dd}.jsonl");
        var today = Path.Combine(folder, $"headroom-{DateTime.Today:yyyy-MM-dd}.jsonl");
        Assert.Contains("\"fps\":30", File.ReadAllText(yesterday));
        Assert.Contains("\"fps\":31", File.ReadAllText(today));
        Assert.StartsWith($"{{\"t\":\"{lateLastNight:yyyy-MM-dd}T23:59:59.000\"", File.ReadAllText(yesterday));
    }

    private sealed class Broken
    {
        public int Fps => throw new InvalidOperationException("can't read this");
    }

    [Fact]
    public void A_record_that_cant_be_written_doesnt_stop_the_others()
    {
        using (var log = new SessionLog(folder, background: false))
        {
            log.Write("sample", new { fps = 20 });
            log.Write("sample", new Broken());
            log.Write("sample", new { fps = 21 });
            log.Flush();
            Assert.Contains("couldn't be written", log.Problem);
            log.Write("sample", new { fps = 22 });
            log.Flush();
            Assert.Null(log.Problem);
        }
        Assert.Equal([20, 21, 22], Lines().Select(l => l.GetProperty("fps").GetInt32()));
    }

    [Fact]
    public void Nothing_is_written_after_dispose()
    {
        var log = new SessionLog(folder, background: false);
        log.Write("stop", new { });
        log.Dispose();
        log.Write("late", new { });
        log.Flush();
        Assert.Equal(["stop"], Lines().Select(l => l.GetProperty("kind").GetString()));
    }

    [Fact]
    public void Appends_to_an_existing_file()
    {
        using (var log = new SessionLog(folder))
            log.Write("start", new { });
        using (var log = new SessionLog(folder))
            log.Write("start", new { });
        Assert.Equal(2, Lines().Count);
    }
}
