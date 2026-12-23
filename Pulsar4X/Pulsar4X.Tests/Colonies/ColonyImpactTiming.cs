using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;

namespace Pulsar4X.Tests.Colonies;

/// <summary>
/// Wall time of <see cref="ColonyImpact.Run"/> for the four test rocks (10 m, 50 m and 200 m on the colony centre, and a 50 m near
/// miss 1.5 km east of the colony's edge), each on a fresh quickstart colony: one warm-up and then <c>CI_TIMING_RUNS</c> (default 3)
/// timed runs, median per phase (setup, damage, write-back). Explicit: not part of normal runs. Writes <c>CI_TIMING_OUT</c>
/// (default: timing.txt in the temp folder).
/// <code>CI_TIMING_OUT=/path/timing.txt dotnet test --filter "FullyQualifiedName~ColonyImpactTiming"</code>
/// </summary>
[TestFixture]
[NonParallelizable]
public class ColonyImpactTiming
{
    public static IReadOnlyList<ColonyImpactSpec> Specs(double colonyEdgeEastM) => new[]
    {
        new ColonyImpactSpec("10 m on the colony centre", 10, 17000, 0, 0),
        new ColonyImpactSpec("50 m on the colony centre", 50, 17000, 0, 0),
        new ColonyImpactSpec("200 m on the colony centre", 200, 17000, 0, 0),
        new ColonyImpactSpec("50 m near miss, 1.5 km east of the edge", 50, 17000, colonyEdgeEastM + 1500, 0),
    };

    static double Median(IEnumerable<double> xs)
    {
        var s = xs.OrderBy(x => x).ToArray();
        return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
    }

    [Test, Explicit, Category("Timing")]
    public void FourRocks()
    {
        string outFile = Environment.GetEnvironmentVariable("CI_TIMING_OUT") ?? Path.Combine(Path.GetTempPath(), "colony-impact-timing.txt");
        int runs = int.Parse(Environment.GetEnvironmentVariable("CI_TIMING_RUNS") ?? "3", CultureInfo.InvariantCulture);
        var probe = ColonyImpactTests.Quickstart();
        double edge = ColonySite3DBuilder.Build(probe.Colony).MaxX;
        var text = new StringBuilder();
        string dbg = System.Diagnostics.Debugger.IsAttached ? "debugger" : "no debugger";
        text.AppendLine(FormattableString.Invariant($"Colony impact timing, {DateTime.Now:yyyy-MM-dd HH:mm}, {Environment.ProcessorCount} logical CPUs, .NET {Environment.Version}, {dbg}, build {BuildConfig}. One warm-up, median of {runs} runs. Seconds."));
        text.AppendLine();
        text.AppendLine("| Rock | Setup | Damage | Write-back | Total | Total of each run | Destroyed / installations | Killed / people |");
        text.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var spec in Specs(edge))
        {
            var timed = new List<ColonyImpactTimings>();
            ColonyImpactOutcome? last = null;
            int installations = 0;
            long people = 0;
            for (int i = 0; i <= runs; i++)
            {
                var (game, colony) = ColonyImpactTests.Quickstart();
                game.Settings.DamageEngineId = DamageEngineRegistry.DamageSim3DEngineId;
                game.Damage.ResetEngines();
                if (!colony.TryGetDataBlob<Pulsar4X.Datablobs.ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Datablobs.ComponentInstancesDB));
                installations = componentInstancesDB.BySlot.Count;
                if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                people = colonyInfoDB.Population.Values.Sum();
                var o = ColonyImpact.Run(colony, spec);
                TestContext.Out.WriteLine(FormattableString.Invariant($"{spec.Name} run {i}{(i == 0 ? " (warm-up)" : "")}: {o.Timings}"));
                if (i > 0)
                    timed.Add(o.Timings);
                last = o;
            }
            text.AppendLine(FormattableString.Invariant(
                $"| {spec.Name} | {Median(timed.Select(t => t.SetupS)):0.000} | {Median(timed.Select(t => t.DamageS)):0.000} | {Median(timed.Select(t => t.WriteBackS)):0.000} | {Median(timed.Select(t => t.TotalS)):0.000} | {string.Join(", ", timed.Select(t => t.TotalS.ToString("0.000", CultureInfo.InvariantCulture)))} | {last!.InstallationsDestroyed} / {installations} | {last.Killed:N0} / {people:N0} |"));
        }
        File.WriteAllText(outFile, text.ToString());
        TestContext.Out.WriteLine(text.ToString());
    }

#if DEBUG
    const string BuildConfig = "Debug";
#else
    const string BuildConfig = "Release";
#endif
}
