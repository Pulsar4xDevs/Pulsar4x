using System;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;
using Pulsar4X.Engine;

namespace Pulsar4X.Playthrough;

/// <summary>
/// Headless playthrough runner.
/// <code>Pulsar4X.Playthrough [--script s.json] [--scenario &lt;id&gt; | --save &lt;path&gt;] [--days N] [--out report.json] [--seed N] [--mods dir] [--ignore-events A,B] [--halt-on-all]</code>
/// With <c>--script</c> the script's steps run (its start is used unless --scenario/--save is given; --days is ignored).
/// Without it the game just steps <c>--days</c>. <c>--halt-on-all</c> makes every event type halt the clock.
/// Exit codes: 0 completed (and no command refused), 1 stopped early or a command was refused,
/// 2 bad arguments, a bad script, or start failure.
/// </summary>
public static class Program
{
    const string Usage = "usage: Pulsar4X.Playthrough [--script <s.json>] [--scenario <id> | --save <path>] [--days N=30] [--out <report.json>=playthrough-report.json] "
        + "[--seed N=12345] [--mods <dir>=<exe>/Data] [--ignore-events A,B (\"\" for none)] [--halt-on-all] [--background]";

    public static int Main(string[] args)
    {
        string? scenario = null, save = null, scriptPath = null, outPath = "playthrough-report.json";
        string[]? ignoreEvents = null;
        string mods = Path.Combine(AppContext.BaseDirectory, "Data");
        int days = 30;
        int? seedArg = null;
        bool haltOnAll = false, background = false;
        PlaythroughScript? script = null;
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
                    case "--seed": seedArg = int.Parse(Next()); break;
                    case "--script": scriptPath = Next(); break;
                    case "--ignore-events": ignoreEvents = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                    case "--mods": mods = Next(); break;
                    case "--halt-on-all": haltOnAll = true; break;
                    case "--background": background = true; break;
                    case "-h": case "--help": Console.WriteLine(Usage); return 0;
                    default: throw new ArgumentException($"unknown argument {args[i]}");
                }
            }
            if (scriptPath != null)
            {
                script = PlaythroughScript.Load(scriptPath);
                if (scenario == null && save == null)
                    (scenario, save) = (script.StartScenario, script.StartSave);
            }
            if (scenario != null && save != null)
                throw new ArgumentException("give only one of --scenario or --save");
            if (scenario == null && save == null)
                throw new ArgumentException(script != null ? "the script has no start: give --scenario or --save" : "give one of --scenario or --save");
            if (days < 0)
                throw new ArgumentException("--days must be 0 or more");
        }
        catch (ScriptFormatException e)
        {
            Console.Error.WriteLine("bad script: " + e.Message);
            return 2;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or IOException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        int seed = seedArg ?? script?.Seed ?? 12345;
        var report = new PlaythroughReport { StartKind = scenario != null ? "scenario" : "save", Start = scenario ?? save!, Seed = seed, HaltOnAll = haltOnAll, Script = scriptPath, FocusHome = !background };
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
            {
                // The save's mods are looked up by namespace in --mods (default <exe>/Data).
                GameSetup.ModsPath = mods;
                (game, faction) = GameSetup.LoadSave(save!);
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("could not start: " + e.Message);
            return 2;
        }
        report.SetupSeconds = setup.Elapsed.TotalSeconds;

        var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (script != null)
            new ScriptRunner(game, faction, script, report, dir ?? ".", ignoreEvents).Run();
        else
        {
            var events = new EventCollector(faction, ignoreEvents ?? ScriptRunner.DefaultIgnoredEvents, report);
            PlaythroughRunner.Run(game, faction, days, report, () => events.Collect());
        }

        File.WriteAllText(outPath, JsonConvert.SerializeObject(report, Formatting.Indented));
        Console.WriteLine($"{report.Start}: {report.DaysStepped}/{report.DaysRequested} days {report.StartDate:yyyy-MM-dd} -> {report.EndDate:yyyy-MM-dd}, "
            + $"{report.StepSeconds:F1}s ({report.MsPerDay:F0} ms/day), {report.EventsLogged} events, {report.HaltCount} halts, {report.Faults.Count} faults"
            + (script != null ? $", {report.CommandsAccepted} accepted / {report.CommandsRefused} refused commands, {report.StuckJobs.Count} stuck jobs" : "")
            + (report.StoppedReason != null ? ", stopped: " + report.StoppedReason : "") + $" -> {outPath}");
        return report.Completed && report.CommandsRefused == 0 ? 0 : 1;
    }
}
