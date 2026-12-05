using System.Diagnostics;

namespace GmodDemo.Parser;

/// <summary>
/// Where the export spends its time, summed per section and printed to stderr at the end when
/// the GMODDEM_PROFILE environment variable is set. Off, a section costs one timestamp read.
/// </summary>
internal static class Profiler
{
    public static readonly bool Enabled =
        Environment.GetEnvironmentVariable("GMODDEM_PROFILE") is { Length: > 0 };

    private static readonly Dictionary<string, long> Ticks = [];

    public static long Now() => Enabled ? Stopwatch.GetTimestamp() : 0;

    public static void Add(string name, long start)
    {
        if (!Enabled)
        {
            return;
        }

        Ticks[name] = Ticks.GetValueOrDefault(name) + Stopwatch.GetTimestamp() - start;
    }

    public static void Report()
    {
        if (!Enabled)
        {
            return;
        }

        foreach (var (name, ticks) in Ticks.OrderByDescending(entry => entry.Value))
        {
            Console.Error.WriteLine($"PROFILE {name}={(double)ticks / Stopwatch.Frequency:F3}s");
        }
    }
}
