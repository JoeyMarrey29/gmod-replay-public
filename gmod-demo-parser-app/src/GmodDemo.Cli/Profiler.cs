using System.Diagnostics;

namespace GmodDemo.Parser;

/// <summary>
/// Where the export spends its time, printed to stderr at the end when the GMODDEM_PROFILE
/// environment variable is set: phases (wall time and bytes allocated on every thread), sections
/// (time and bytes allocated on the calling thread, summed), counters and the garbage
/// collector's totals. GMODDEM_PROFILE=2 adds the per-entity sections, which cost enough to
/// distort the timings they report. Off, a section costs one flag test.
/// </summary>
internal static class Profiler
{
    private static readonly string? Setting = Environment.GetEnvironmentVariable("GMODDEM_PROFILE");

    public static readonly bool Enabled = Setting is { Length: > 0 };

    public static readonly bool Detail = Setting == "2";

    private static readonly Dictionary<string, long> Ticks = [];
    private static readonly Dictionary<string, long> Allocated = [];
    private static readonly Dictionary<string, long> Counts = [];
    private static readonly List<(string Name, long Ticks, long Bytes, TimeSpan Paused, int Collections)> Phases = [];
    private static long s_phaseStart = Stopwatch.GetTimestamp();
    private static long s_phaseAllocated = GC.GetTotalAllocatedBytes();
    private static TimeSpan s_phasePaused = GC.GetTotalPauseDuration();
    private static int s_phaseCollections = GC.CollectionCount(0);

    // Bytes this thread had allocated when each open section started, keyed by its timestamp.
    [ThreadStatic] private static Dictionary<long, long>? t_startAllocated;

    public static long Now()
    {
        if (!Enabled)
        {
            return 0;
        }

        var now = Stopwatch.GetTimestamp();
        (t_startAllocated ??= [])[now] = GC.GetAllocatedBytesForCurrentThread();
        return now;
    }

    public static void Add(string name, long start)
    {
        if (!Enabled)
        {
            return;
        }

        var elapsed = Stopwatch.GetTimestamp() - start;
        var allocated = t_startAllocated is { } starts && starts.Remove(start, out var before)
            ? GC.GetAllocatedBytesForCurrentThread() - before : 0;
        lock (Ticks)
        {
            Ticks[name] = Ticks.GetValueOrDefault(name) + elapsed;
            Allocated[name] = Allocated.GetValueOrDefault(name) + allocated;
        }
    }

    public static long DetailNow() => Detail ? Now() : 0;

    public static void AddDetail(string name, long start)
    {
        if (Detail)
        {
            Add(name, start);
        }
    }

    /// <summary>Adds to a named counter (items processed, say), reported with the sections.</summary>
    public static void Count(string name, long amount = 1)
    {
        if (!Enabled)
        {
            return;
        }

        lock (Counts)
        {
            Counts[name] = Counts.GetValueOrDefault(name) + amount;
        }
    }

    public static void CountDetail(string name, long amount = 1)
    {
        if (Detail)
        {
            Count(name, amount);
        }
    }

    /// <summary>Ends the current phase: wall time and bytes allocated by every thread since the last one.</summary>
    public static void Phase(string name)
    {
        if (!Enabled)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var allocated = GC.GetTotalAllocatedBytes();
        var paused = GC.GetTotalPauseDuration();
        var collections = GC.CollectionCount(0);
        lock (Phases)
        {
            Phases.Add((name, now - s_phaseStart, allocated - s_phaseAllocated,
                paused - s_phasePaused, collections - s_phaseCollections));
            s_phaseStart = now;
            s_phaseAllocated = allocated;
            s_phasePaused = paused;
            s_phaseCollections = collections;
        }
    }

    public static void Report()
    {
        if (!Enabled)
        {
            return;
        }

        foreach (var (name, ticks, bytes, paused, collections) in Phases)
        {
            Console.Error.WriteLine(
                $"PROFILE_PHASE {name}={(double)ticks / Stopwatch.Frequency:F3}s {bytes >> 20}MB"
                + (collections > 0 ? $" gc={collections} paused={paused.TotalSeconds:F3}s" : ""));
        }

        foreach (var (name, ticks) in Ticks.OrderByDescending(entry => entry.Value))
        {
            Console.Error.WriteLine($"PROFILE {name}={(double)ticks / Stopwatch.Frequency:F3}s");
        }

        foreach (var (name, bytes) in Allocated.Where(entry => entry.Value >= 16 << 20).OrderByDescending(entry => entry.Value))
        {
            Console.Error.WriteLine($"PROFILE_ALLOC {name}={bytes >> 20}MB");
        }

        foreach (var (name, count) in Counts.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            Console.Error.WriteLine($"PROFILE_COUNT {name}={count}");
        }

        Console.Error.WriteLine(
            $"PROFILE_GC allocated_mb={GC.GetTotalAllocatedBytes() / (1024 * 1024)} "
            + $"heap_mb={GC.GetTotalMemory(false) / (1024 * 1024)} "
            + $"gen0={GC.CollectionCount(0)} gen1={GC.CollectionCount(1)} gen2={GC.CollectionCount(2)} "
            + $"pause_s={GC.GetTotalPauseDuration().TotalSeconds:F3}");
    }
}
