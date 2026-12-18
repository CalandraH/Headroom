using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Headroom.Game;

/// <summary>
/// A detailed log for working out what hiding brings: one JSON object per line, one file per day
/// (<c>logs\headroom-YYYY-MM-DD.jsonl</c> in the plugin's config folder). A "sample" line every second (frame
/// rate, graphics memory, GPU, CPU, RAM, how many are hidden) and a line for every hide, return and check.
/// Other players appear as P1, P2 and so on (numbered per plugin start), never by name, so the file can be shared.
/// Files are only ever appended to; nothing is deleted.
/// Records are queued on the framework thread and turned into text and written by a background task every two
/// seconds, so the game's thread never waits for JSON (the first line of each kind costs the most). Each line goes to
/// the file of the day it happened. Lines that can't be written (another program holds the file) are kept and tried
/// again with the next batch. A record must not change after it was queued: values only, or a copy.
/// </summary>
internal sealed class SessionLog : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly ConcurrentQueue<(DateTime Time, string Kind, object Record)> pending = new();
    private readonly Dictionary<string, string> ids = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource stop = new();
    private readonly Task writer;
    private readonly Lock flushing = new();
    private List<(DateTime Time, string Line)> unwritten = [];

    private volatile bool disposed;

    public SessionLog(string folder) : this(folder, true)
    {
    }

    /// <param name="background">False for the tests: nothing writes until <see cref="Flush"/> or Dispose.</param>
    internal SessionLog(string folder, bool background)
    {
        Folder = folder;
        writer = background ? Task.Run(WriteLoop) : Task.CompletedTask;
    }

    public string Folder { get; }

    /// <summary>Set from the settings; while false nothing is queued.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Why the last write failed, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>"P7" for a player key ("Name@World"): the same number for the same player until the plugin restarts.</summary>
    public string IdOf(string key)
    {
        if (!ids.TryGetValue(key, out var id))
            ids[key] = id = $"P{ids.Count + 1}";
        return id;
    }

    /// <summary>Queues one line: the record's properties plus the time and kind.</summary>
    public void Write(string kind, object record)
    {
        Write(kind, record, DateTime.Now);
    }

    /// <summary>The same with a given time (local), for the tests.</summary>
    internal void Write(string kind, object record, DateTime time)
    {
        // After Dispose nothing writes any more: a late line would only wait in the queue forever.
        if (!Enabled || disposed)
            return;
        pending.Enqueue((time, kind, record));
    }

    private static string Line(DateTime time, string kind, object record)
    {
        var body = JsonSerializer.Serialize(record, Json);
        var head = $"{{\"t\":\"{time.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture)}\",\"kind\":\"{kind}\"";
        return body.Length > 2 ? head + "," + body[1..] : head + "}";
    }

    /// <summary>Size of all log files together, in bytes, as of the last write.</summary>
    public long TotalSize { get; private set; }

    /// <summary>Size of today's file, in bytes, as of the last write.</summary>
    public long TodaySize { get; private set; }

    private void MeasureSizes()
    {
        try
        {
            var files = Directory.Exists(Folder) ? new DirectoryInfo(Folder).GetFiles("headroom-*.jsonl") : [];
            TotalSize = files.Sum(f => f.Length);
            TodaySize = files.FirstOrDefault(f => f.FullName.Equals(TodayFile, StringComparison.OrdinalIgnoreCase))?.Length ?? 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public string TodayFile => FileOf(DateTime.Now);

    private string FileOf(DateTime day) => Path.Combine(Folder, $"headroom-{day:yyyy-MM-dd}.jsonl");

    private async Task WriteLoop()
    {
        MeasureSizes();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                try
                {
                    Flush();
                }
                catch (Exception e)
                {
                    // Never let the writer stop: the next round tries again.
                    Problem = e.Message;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Writes what's queued, plus anything a failed write left. Normally the background task does this.</summary>
    internal void Flush()
    {
        lock (flushing)
        {
            if (pending.IsEmpty && unwritten.Count == 0)
                return;
            var lines = unwritten;
            unwritten = [];
            string? problem = null;
            while (pending.TryDequeue(out var entry))
            {
                try
                {
                    lines.Add((entry.Time, Line(entry.Time, entry.Kind, entry.Record)));
                }
                catch (Exception e)
                {
                    // A record JSON can't hold: there is nothing to keep for later.
                    problem = $"A {entry.Kind} line couldn't be written: {e.Message}";
                }
            }
            // In order, each in the file of its own day (a line from 23:59:59 stays in that day's file).
            foreach (var day in lines.GroupBy(l => l.Time.Date))
            {
                try
                {
                    Directory.CreateDirectory(Folder);
                    var text = new StringBuilder();
                    foreach (var (_, line) in day)
                        text.Append(line).Append('\n');
                    File.AppendAllText(FileOf(day.Key), text.ToString(), new UTF8Encoding(false));
                }
                catch (Exception e)
                {
                    // Kept for the next batch: nothing of the log is thrown away.
                    unwritten.AddRange(day);
                    problem = e.Message;
                }
            }
            Problem = problem;
            MeasureSizes();
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try
        {
            writer.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
        // What was queued until now is still written; anything later is dropped.
        disposed = true;
        Flush();
        // A writer still busy after 2 s keeps its token; disposing it now would throw in there.
        if (writer.IsCompleted)
            stop.Dispose();
    }
}
