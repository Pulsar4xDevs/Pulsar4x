using System;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;
using Pulsar4X.Engine;

namespace Pulsar4X.Playthrough;

/// <summary>
/// Headless playthrough runner (task 1 skeleton: start and step only, no script yet).
/// <code>Pulsar4X.Playthrough (--scenario &lt;id&gt; | --save &lt;path&gt;) [--days N] [--out report.json] [--seed N] [--mods dir] [--halt-on-all]</code>
/// <c>--halt-on-all</c> makes every event type halt the clock, to exercise the step-past-pause loop.
/// Exit codes: 0 completed, 1 stopped early (fault or no progress), 2 bad arguments or start failure.
/// </summary>
public static class Program
{
    const string Usage = "usage: Pulsar4X.Playthrough (--scenario <id> | --save <path>) [--days N=30] [--out <report.json>=playthrough-report.json] [--seed N=12345] [--mods <dir>=<exe>/Data] [--halt-on-all]";

    public static int Main(string[] args)
    {
        string? scenario = null, save = null, outPath = "playthrough-report.json";
        string mods = Path.Combine(AppContext.BaseDirectory, "Data");
        int days = 30, seed = 12345;
        bool haltOnAll = false;
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
                switch (args[i])
                {
                    case "--scenario": scenario = Next(); break;
                    case "--save": save = Next(); break;
                    case "--days": days = int.Parse(Next()); break;
                    case "--out": outPath = Next(); break;
                    case "--seed": seed = int.Parse(Next()); break;
                    case "--mods": mods = Next(); break;
                    case "--halt-on-all": haltOnAll = true; break;
                    case "-h": case "--help": Console.WriteLine(Usage); return 0;
                    default: throw new ArgumentException($"unknown argument {args[i]}");
                }
            }
            if ((scenario == null) == (save == null))
                throw new ArgumentException("give exactly one of --scenario or --save");
            if (days < 0)
                throw new ArgumentException("--days must be 0 or more");
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var report = new PlaythroughReport { StartKind = scenario != null ? "scenario" : "save", Start = scenario ?? save!, Seed = seed, HaltOnAll = haltOnAll };
        Game game;
        Entity faction;
        var setup = Stopwatch.StartNew();
        try
        {
            if (scenario != null)
            {
                var created = GameSetup.NewFromScenario(mods, scenario, seed);
                (game, faction) = (created.Game, created.Faction);
            }
            else
                (game, faction) = GameSetup.LoadSave(save!);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("could not start: " + e.Message);
            return 2;
        }
        report.SetupSeconds = setup.Elapsed.TotalSeconds;

        PlaythroughRunner.Run(game, faction, days, report);

        var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(outPath, JsonConvert.SerializeObject(report, Formatting.Indented));
        Console.WriteLine($"{report.Start}: {report.DaysStepped}/{report.DaysRequested} days {report.StartDate:yyyy-MM-dd} -> {report.EndDate:yyyy-MM-dd}, "
            + $"{report.StepSeconds:F1}s ({report.MsPerDay:F0} ms/day), {report.EventsLogged} events, {report.HaltCount} halts, {report.Faults.Count} faults"
            + (report.StoppedReason != null ? ", stopped: " + report.StoppedReason : "") + $" -> {outPath}");
        return report.Completed ? 0 : 1;
    }
}
