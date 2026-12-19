using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Pulsar4X.Client;

public static class Profiler
{
    private readonly static Dictionary<string, PerformanceData> s_Metrics = [];

    public static IReadOnlyDictionary<string, PerformanceData> Metrics => s_Metrics;

    internal static PerformanceData RegisterMarker(string markerName)
    {
        if (!s_Metrics.TryGetValue(markerName, out var data))
        {
            data = new PerformanceData();
            s_Metrics[markerName] = data;
        }
        else
        {
            Debug.WriteLine($"Duplicate performance marker name: {markerName}");
        }
        return data;
    }
}

public class PerformanceData
{
    public long BeginTicks { get; internal set; }
    public long EndTicks { get; internal set; }

    /// <summary>The last Begin to End. The ticks are <see cref="Stopwatch"/> ticks, not <see cref="TimeSpan"/> ticks.</summary>
    public TimeSpan Last => Stopwatch.GetElapsedTime(BeginTicks, EndTicks);
}

public readonly struct ProfileMarker(string name)
{
    private readonly PerformanceData _data = Profiler.RegisterMarker(name);

    public TimeSpan Last => _data.Last;

    public void Begin()
    {
        _data.BeginTicks = Stopwatch.GetTimestamp();
    }

    public void End()
    {
        _data.EndTicks = Stopwatch.GetTimestamp();
    }
}
