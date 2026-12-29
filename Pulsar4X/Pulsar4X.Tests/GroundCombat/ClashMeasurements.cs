using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What clashes take and how they come out, to compare before and after a change of the rules. They check nothing, so they run only by name.</summary>
[TestFixture, Explicit]
public class ClashMeasurements
{
    /// <summary>Five times the test force on each side, as in C5.</summary>
    internal static ClashSetup Large(ClashTestField field)
    {
        var one = field.Meeting(1);
        return one with
        {
            Sides = one.Sides.Select((side, s) => side with
            {
                Groups = Enumerable.Range(0, 5).SelectMany(i => field.Force(1 + 100 * s + i * ClashTestField.GroupsPerForce,
                    new Vec2d(one.ObjectiveM.X + (s == 0 ? -2000 : 2000), 400 + 800 * i), s == 0, 0)).ToList(),
            }).ToList(),
        };
    }

    static void Say(FormattableString text) => TestContext.Out.WriteLine(FormattableString.Invariant(text));

    [Test]
    public void Timings()
    {
        var field = new ClashTestField();
        foreach (var (name, setups) in new[]
        {
            ("typical, 24 groups, frontal", Enumerable.Range(1, 5).Select(s => field.Attack(s, ClashPlan.Frontal)).ToArray()),
            ("typical, 24 groups, pin and flank", Enumerable.Range(1, 5).Select(s => field.Attack(s, ClashPlan.PinAndFlank)).ToArray()),
            ("typical, 24 groups, meeting", Enumerable.Range(1, 5).Select(s => field.Meeting(s)).ToArray()),
            ("large, 120 groups, meeting (C5)", new[] { Large(field) }),
        })
        {
            for (int i = 0; i < 40; i++)
                foreach (var setup in setups)
                    field.Runner.Run(setup);
            var times = Enumerable.Range(0, 31).Select(_ =>
            {
                var watch = Stopwatch.StartNew();
                foreach (var setup in setups)
                    field.Runner.Run(setup);
                return watch.Elapsed.TotalMilliseconds / setups.Length;
            }).OrderBy(t => t).ToArray();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var reports = setups.Select(field.Runner.Run).ToArray();
            double mb = (GC.GetAllocatedBytesForCurrentThread() - before) / 1e6 / setups.Length;
            Say($"{name}: median {times[15]:0.00} ms, least {times[0]:0.00}, most {times[^1]:0.00}; {mb:0.0} MB, {reports.Average(r => r.Events.Count):0} events, {reports.Average(r => JsonConvert.SerializeObject(r.Events).Length) / 1000:0} kB; {reports.Average(r => (double)r.SteppedBeats) / field.Rules.Beats:P0} of the beats in steps");
        }
    }

    /// <summary>With the damage engine's tables: how fights of each kind end.</summary>
    [Test]
    public void Balance()
    {
        var field = new ClashTestField();
        field.Rules.Steps.PerBeat = 1;
        Balance(field, "whole beats");
    }

    [Test]
    public void BalanceInSteps() => Balance(new ClashTestField(), "steps of a beat");

    /// <summary>The same with other numbers, to find out what does what: each line of the file that CLASH_PROBE names is JSON of changes to the rules of a clash.</summary>
    [Test]
    public void Probe()
    {
        foreach (string change in System.IO.File.ReadLines(Environment.GetEnvironmentVariable("CLASH_PROBE")!).Where(l => l.Trim() != ""))
        {
            var field = new ClashTestField();
            JsonConvert.PopulateObject(change, field.Rules, new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Reuse });
            field.Renew();
            Balance(field, change);
        }
    }

    /// <summary>How long the groups that fight were in each phase of the contact drill, by whether they attack, and what the log says of it.</summary>
    static void Phases(ClashTestField field, string name, ClashReport[] reports)
    {
        for (int side = 0; side < 2; side++)
        {
            var minutes = new double[Enum.GetValues<GroupDrill>().Length];
            var began = new int[minutes.Length];
            foreach (var report in reports)
            {
                var ids = report.Sides[side].Start.Where(g => g.GroupDesignId != "supply-column").Select(g => g.Id).ToHashSet();
                foreach (var frame in ClashPlayback.Frames(report, field.Rules.Beats).Skip(1))
                    foreach (var g in frame.Where(g => ids.Contains(g.State.Id) && g.OnMap && !g.State.Withdrawn && g.State.Mood < GroupMood.Routing))
                        minutes[(int)g.Drill] += field.Rules.BeatMinutes;
                foreach (var d in report.Events.OfType<GroupDrilled>().Where(d => ids.Contains(d.GroupId)))
                    began[(int)d.Phase]++;
            }
            double all = minutes.Sum();
            Say($"  {name}, {reports[0].Sides[side].Name}: {string.Join(", ", Enum.GetValues<GroupDrill>().Select(p => FormattableString.Invariant($"{p} {minutes[(int)p] / all:P0} ({(double)began[(int)p] / reports.Length:0.0} times)")))}");
        }
        double Lines(Func<string, bool> of) => reports.Take(40).Average(r => (double)ClashLog.Lines(r, field.Data).Count(l => of(l.Text)));
        string[] words = { " is in contact and ", " goes over to the assault", " breaks off", " reorganises" };
        Say($"  {name}: {Lines(_ => true):0} lines in the log, {Lines(t => words.Any(t.Contains)):0} of them of the drill");
    }

    internal static void Balance(ClashTestField field, string what, int seeds = 200, bool battlesToo = true)
    {
        Say($"--- {what} ({field.EngineId}) ---");
        ClashReport[] Run(Func<int, ClashSetup> setup) => Enumerable.Range(1, seeds).AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(s => field.Runner.Run(setup(s))).ToArray();
        foreach (var (name, setup) in new (string, Func<int, ClashSetup>)[]
        {
            ("frontal", s => field.Attack(s, ClashPlan.Frontal)),
            ("pin and flank", s => field.Attack(s, ClashPlan.PinAndFlank)),
            ("frontal, two to one", s =>
            {
                var even = field.Attack(s, ClashPlan.Frontal);
                var from = even.Terrain.CrestM + new Vec2d(-2300, 0);
                var attackers = field.Force(1, from + new Vec2d(0, -450), true, 0).Concat(field.Force(51, from + new Vec2d(0, 450), true, 0)).ToList();
                return even with { Sides = new[] { even.Sides[0] with { Groups = attackers }, even.Sides[1] } };
            }),
            ("meeting", field.Meeting),
        })
        {
            var reports = Run(setup);
            var taken = reports.Where(r => r.Sides[0].ObjectiveBeat != null).ToList();
            using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var report in reports)
                sum.AppendData(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(report.Events)));
            string hash = Convert.ToHexString(sum.GetHashAndReset())[..12];
            Phases(field, name, reports);
            Say($"{name}: Red takes the objective {(double)taken.Count / seeds:P1}, at beat {taken.Select(r => (double)r.Sides[0].ObjectiveBeat!).DefaultIfEmpty(0).Average():0.0}; out {reports.Average(r => ClashTestField.Out(r.Sides[0])):0.0} and {reports.Average(r => ClashTestField.Out(r.Sides[1])):0.0}; gives up {reports.Count(r => r.Sides[0].WithdrewBeat != null)} and {reports.Count(r => r.Sides[1].WithdrewBeat != null)}; rounds {reports.Average(r => r.Events.OfType<GroupFired>().Sum(f => (double)f.Rounds)):0}, hits {reports.Average(r => r.Events.OfType<GroupFired>().Sum(f => (double)f.Hits)):0.0}; events {hash}");
        }
        if (!battlesToo)
            return;
        var battles = Enumerable.Range(1, 100).AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(s => field.Fight(field.Battle(s))).ToList();
        Say($"even battles: {battles.Average(b => b.ClashIndex):0.00} clashes, Red wins {battles.Count(b => b.Winner == 0)}, Blue {battles.Count(b => b.Winner == 1)}, not over {battles.Count(b => !b.Over)}, out in all {battles.Average(b => b.Reports.Sum(r => r.Sides.Sum(side => side.End.Sum(g => g.CountWithAny(GroundCondition.Out)) - side.Start.Sum(g => g.CountWithAny(GroundCondition.Out))))):0.0}");
    }
}
