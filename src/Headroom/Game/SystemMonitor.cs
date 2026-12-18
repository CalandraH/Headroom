using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Headroom.Game;

/// <summary>What the PC is doing this second, for the window and the log. Null where a value couldn't be read.</summary>
/// <param name="GpuGame">3D engine use by the game, percent (Windows "GPU Engine" counters, as in Task Manager).</param>
/// <param name="GpuAll">3D engine use by all programs together, percent.</param>
/// <param name="CpuGame">The game's CPU use, percent of the whole CPU (all cores).</param>
/// <param name="MainThread">The game's main thread, percent of one core. Near 100: the CPU's main thread is the limit.</param>
/// <param name="GameRam">The game's working set (physical RAM it uses).</param>
/// <param name="GamePrivate">Memory the game holds in total (private bytes, the "commit"): RAM plus what Windows moved to the page file. It only shrinks when the game gives memory back.</param>
/// <param name="DotnetHeap">The .NET heap of Dalamud and all plugins together (one runtime for all of them).</param>
/// <param name="RamFree">Free physical RAM of the PC.</param>
/// <param name="RamTotal">Physical RAM of the PC.</param>
/// <param name="CommitUsed">Memory all programs together were promised (Windows "commit charge").</param>
/// <param name="CommitLimit">The most Windows can promise: RAM plus the page file as it is now. At the limit, programs get no more memory and may crash, however empty the page file is.</param>
internal sealed record SystemSample(double? GpuGame, double? GpuAll, double? CpuGame, double? MainThread, long GameRam, ulong? GamePrivate, long DotnetHeap, ulong? RamFree, ulong? RamTotal, ulong? CommitUsed, ulong? CommitLimit);

/// <summary>
/// Samples GPU, CPU and RAM once a second on its own thread, so the slow Windows counter queries never cost the
/// game a frame. GPU use comes from the performance counters "\GPU Engine(*engtype_3D)\Utilization Percentage"
/// (pdh.dll), CPU from GetProcessTimes and GetThreadTimes, RAM from GlobalMemoryStatusEx.
/// </summary>
internal sealed partial class SystemMonitor : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private volatile SystemSample? latest;
    private volatile uint mainThreadId;
    private HANDLE mainThread;
    private nint query;
    private nint gpuGameCounter;
    private nint gpuAllCounter;

    public SystemMonitor()
    {
        loop = Task.Run(Run);
    }

    /// <summary>The newest sample, or null before the first second.</summary>
    public SystemSample? Latest => latest;

    /// <summary>Why GPU use can't be read, or null while it works.</summary>
    public string? GpuProblem { get; private set; }

    /// <summary>Call from the framework thread: that's the game's main thread.</summary>
    public void SetMainThread()
    {
        if (mainThreadId == 0)
            mainThreadId = GetCurrentThreadId();
    }

    private async Task Run()
    {
        OpenGpuCounters();
        var cores = Environment.ProcessorCount;
        var last = DateTime.UtcNow;
        var lastProcess = ProcessTime();
        long lastMain = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                var now = DateTime.UtcNow;
                var wall = (now - last).Ticks;
                last = now;

                var process = ProcessTime();
                double? cpu = process >= 0 && lastProcess >= 0 && wall > 0 ? Math.Clamp(100.0 * (process - lastProcess) / wall / cores, 0, 100) : null;
                lastProcess = process;

                double? main = null;
                var mainTime = MainThreadTime();
                if (mainTime >= 0 && lastMain > 0 && wall > 0)
                    main = Math.Clamp(100.0 * (mainTime - lastMain) / wall, 0, 100);
                lastMain = mainTime;

                double? gpuGame = null, gpuAll = null;
                if (query != 0 && PdhCollectQueryData(query) == 0)
                {
                    gpuGame = SumPercent(gpuGameCounter);
                    gpuAll = SumPercent(gpuAllCounter);
                }

                var (free, total) = Ram();
                var (commitUsed, commitLimit) = Commit();
                latest = new SystemSample(gpuGame, gpuAll, cpu, main, Environment.WorkingSet, PrivateBytes(), GC.GetTotalMemory(false), free, total, commitUsed, commitLimit);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The game's private bytes (K32GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS_EX.PrivateUsage).</summary>
    private static unsafe ulong? PrivateBytes()
    {
        PROCESS_MEMORY_COUNTERS_EX counters = default;
        counters.cb = (uint)sizeof(PROCESS_MEMORY_COUNTERS_EX);
        return K32GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS*)&counters, counters.cb) ? counters.PrivateUsage : null;
    }

    /// <summary>Commit charge and commit limit of the whole PC (K32GetPerformanceInfo).</summary>
    private static unsafe (ulong? Used, ulong? Limit) Commit()
    {
        PERFORMANCE_INFORMATION info = default;
        info.cb = (uint)sizeof(PERFORMANCE_INFORMATION);
        if (!K32GetPerformanceInfo(&info, info.cb))
            return (null, null);
        var page = (ulong)info.PageSize;
        return ((ulong)info.CommitTotal * page, (ulong)info.CommitLimit * page);
    }

    /// <summary>Free and total physical RAM of the PC.</summary>
    private static unsafe (ulong? Free, ulong? Total) Ram()
    {
        MEMORYSTATUSEX status = default;
        status.dwLength = (uint)sizeof(MEMORYSTATUSEX);
        return GlobalMemoryStatusEx(&status) ? (status.ullAvailPhys, status.ullTotalPhys) : (null, null);
    }

    /// <summary>The whole process's CPU time in 100 ns ticks, or -1.</summary>
    private static unsafe long ProcessTime()
    {
        FILETIME creation, exit, kernel, user;
        return GetProcessTimes(GetCurrentProcess(), &creation, &exit, &kernel, &user) ? Ticks(kernel) + Ticks(user) : -1;
    }

    /// <summary>The main thread's CPU time in 100 ns ticks, or -1 while unknown.</summary>
    private unsafe long MainThreadTime()
    {
        if (mainThread == HANDLE.NULL)
        {
            var id = mainThreadId;
            if (id == 0)
                return -1;
            mainThread = OpenThread(ThreadQueryLimitedInformation, BOOL.FALSE, id);
            if (mainThread == HANDLE.NULL)
                return -1;
        }
        FILETIME creation, exit, kernel, user;
        return GetThreadTimes(mainThread, &creation, &exit, &kernel, &user) ? Ticks(kernel) + Ticks(user) : -1;
    }

    private static long Ticks(FILETIME t) => ((long)t.dwHighDateTime << 32) | t.dwLowDateTime;

    private void OpenGpuCounters()
    {
        try
        {
            if (PdhOpenQuery(null, 0, out query) != 0)
            {
                GpuProblem = "Windows performance counters couldn't be opened.";
                query = 0;
                return;
            }
            var pid = Environment.ProcessId;
            if (PdhAddEnglishCounter(query, $"\\GPU Engine(pid_{pid}_*engtype_3D)\\Utilization Percentage", 0, out gpuGameCounter) != 0
                | PdhAddEnglishCounter(query, "\\GPU Engine(*engtype_3D)\\Utilization Percentage", 0, out gpuAllCounter) != 0)
            {
                GpuProblem = "This PC has no GPU engine counters.";
            }
            // Utilization is a rate: the first collection only sets the starting point.
            PdhCollectQueryData(query);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            GpuProblem = "pdh.dll isn't available.";
            query = 0;
        }
    }

    private const uint ThreadQueryLimitedInformation = 0x0800;
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;

    /// <summary>Sums a wildcard counter over its instances; null if it can't be read.</summary>
    private static unsafe double? SumPercent(nint counter)
    {
        if (counter == 0)
            return null;
        uint size = 0;
        var status = PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, out _, 0);
        if (status != PdhMoreData || size == 0)
            return status == 0 ? 0 : null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, out var count, buffer) != 0)
                return null;
            // PDH_FMT_COUNTERVALUE_ITEM_W on x64: name pointer (8), CStatus (4) + padding (4), double (8).
            double sum = 0;
            for (var i = 0; i < count; i++)
            {
                var item = (byte*)buffer + i * 24;
                if (*(uint*)(item + 8) <= 1) // PDH_CSTATUS_VALID_DATA or NEW_DATA
                    sum += *(double*)(item + 16);
            }
            return Math.Clamp(sum, 0, 100);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static partial uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint bufferSize, out uint itemCount, nint itemBuffer);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCloseQuery(nint query);

    public void Dispose()
    {
        stop.Cancel();
        try
        {
            loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
        if (query != 0)
            PdhCloseQuery(query);
        if (mainThread != HANDLE.NULL)
            CloseHandle(mainThread);
        stop.Dispose();
    }
}
