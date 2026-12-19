using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Developer frame timing: a stopwatch per named stage of a frame (the main loop's update, UI build, ImGui render and present;
    /// the 3D views' mesh build, sort and draw), summed until <see cref="Reset"/>. Off unless <see cref="Enabled"/> (the perf autotest
    /// turns it on), so a normal frame pays one bool test per stage.
    /// </summary>
    public static class FrameStages
    {
        static readonly Dictionary<string, (double Ms, int Count)> _stages = new();

        public static bool Enabled;

        /// <summary>Adds the time since <paramref name="startTimestamp"/> (a <see cref="Stopwatch.GetTimestamp"/>) to <paramref name="stage"/>.</summary>
        public static void Add(string stage, long startTimestamp)
        {
            if (!Enabled)
                return;
            double ms = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var (sum, count) = _stages.GetValueOrDefault(stage);
            _stages[stage] = (sum + ms, count + 1);
        }

        public static void Reset() => _stages.Clear();

        /// <summary>Each stage's time per frame over <paramref name="frames"/> frames, and how many times it ran, slowest first.</summary>
        public static string Report(int frames)
        {
            var text = new StringBuilder();
            foreach (var (stage, (ms, count)) in _stages.OrderByDescending(kv => kv.Value.Ms))
                text.Append(string.Format(CultureInfo.InvariantCulture, "{0} {1:0.00} ms ({2}x); ", stage, ms / System.Math.Max(1, frames), count));
            return text.ToString();
        }
    }
}
