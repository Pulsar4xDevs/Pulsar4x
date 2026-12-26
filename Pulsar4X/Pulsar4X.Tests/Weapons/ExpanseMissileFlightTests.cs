using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Missiles in the Sol Flashpoint fight off Ceres with point defence switched off, so the Hydra MIRV buses reach their
/// 8 km release range and the Lance bomb-pumped lasers their 8 km standoff. The system is left in Background (no
/// client focus), where hotloops used to run at ten times their frequency: missiles then moved, steered and checked
/// their fuzes only every 10 s, sat still between, and flew past targets with the intercept order still running.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ExpanseMissileFlightTests
{
    static NewGameResult NewFightWithoutPointDefence()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        created.Game.Settings.EnforceSingleThread = true;
        foreach (var ship in created.System.GetAllEntitiesWithDataBlob<PointDefenceDB>().ToList())
            ship.RemoveDataBlob<PointDefenceDB>();
        return created;
    }

    static string NameOf(Entity missile) => (missile.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(missile.FactionOwnerID).Split(" x")[0];

    [Test]
    public void BackgroundSystem_RunsMissileMovementAndGuidanceEverySecond()
    {
        var created = NewFightWithoutPointDefence();
        Assert.That(created.System.ActivityState, Is.EqualTo(SystemActivityState.Background));
        var start = created.Game.TimePulse.GameGlobalDateTime;

        var lastRange = new Dictionary<int, double>();
        int moved = 0, samples = 0;
        for (int s = 1; s <= 6; s++)
        {
            created.Game.TimePulse.TimeStep(start.AddSeconds(s));
            var next = created.System.ManagerSubpulses.HotLoopProcessorsNextRun;
            Assert.That(next[typeof(NewtonMoveDB)], Is.LessThanOrEqualTo(start.AddSeconds(s + 1)), "Newtonian movement runs every second");
            Assert.That(next[typeof(MissileGuidanceDB)], Is.LessThanOrEqualTo(start.AddSeconds(s + 1)), "missile guidance runs every second");
            foreach (var db in created.System.GetAllDataBlobsOfType<MissileGuidanceDB>())
            {
                var m = db.OwningEntity!;
                if (!created.System.TryGetGlobalEntityById(db.TargetId, out var t)) continue;
                if (!m.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                if (!t.TryGetDataBlob<PositionDB>(out var tPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                double r = (positionDB.AbsolutePosition - tPositionDB.AbsolutePosition).Length();
                if (lastRange.TryGetValue(m.Id, out var before))
                {
                    samples++;
                    if (Math.Abs(r - before) > 1) moved++;
                }
                lastRange[m.Id] = r;
            }
        }
        Assert.That(samples, Is.GreaterThan(0));
        Assert.That(moved, Is.EqualTo(samples), "every missile's range to its target changes every second");
    }

    [Test]
    public void WithoutPointDefence_HydraReleasesDarts_LanceDetonatesAtStandoff_AndMissesSelfDestruct()
    {
        var created = NewFightWithoutPointDefence();
        var start = created.Game.TimePulse.GameGlobalDateTime;

        var minRange = new Dictionary<int, double>();
        var openingFor = new Dictionary<int, int>();
        var last = new Dictionary<int, (string name, double range, int nesting)>();
        int dartsReleased = 0, lanceGone = 0, worstLinger = 0;
        var lanceLastRanges = new List<double>();
        var seenDarts = new HashSet<int>();

        for (int s = 1; s <= 240; s++)
        {
            created.Game.TimePulse.TimeStep(start.AddSeconds(s));
            Assert.That(created.Game.TimePulse.LastFault, Is.Null, () => created.Game.TimePulse.LastFault!.ExceptionText);

            var now = new Dictionary<int, (string name, double range, int nesting)>();
            foreach (var db in created.System.GetAllDataBlobsOfType<MissileGuidanceDB>())
            {
                var m = db.OwningEntity!;
                if (db.NestingLevel > 0 && seenDarts.Add(m.Id))
                    dartsReleased++;
                if (!created.System.TryGetGlobalEntityById(db.TargetId, out var t)) continue;
                if (!m.TryGetDataBlob<PositionDB>(out var mPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                if (!t.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                double r = (mPositionDB.AbsolutePosition - positionDB.AbsolutePosition).Length();
                double min = Math.Min(minRange.TryGetValue(m.Id, out var mr) ? mr : double.MaxValue, r);
                minRange[m.Id] = min;
                // Gone well past its closest approach and still flying.
                openingFor[m.Id] = r > min + 3000 ? (openingFor.TryGetValue(m.Id, out var n) ? n + 1 : 1) : 0;
                worstLinger = Math.Max(worstLinger, openingFor[m.Id]);
                now[m.Id] = (NameOf(m), r, db.NestingLevel);
            }

            foreach (var (id, state) in last)
            {
                if (now.ContainsKey(id) || state.name != "Lance BPL") continue;
                lanceGone++;
                lanceLastRanges.Add(state.range);
            }
            last = now;
        }

        TestContext.Out.WriteLine($"darts released {dartsReleased}; Lance gone {lanceGone}, last ranges {string.Join(", ", lanceLastRanges.Select(r => r.ToString("F0")))}; longest flight past a miss {worstLinger} s");
        Assert.That(dartsReleased, Is.GreaterThan(0), "a Hydra MIRV bus released its darts");
        Assert.That(lanceGone, Is.GreaterThan(0), "Lance BPLs reached their target");
        // No point defence: a Lance ends only by its 8 km proximity fuze, seen at most one second (under 1 km) before.
        Assert.That(lanceLastRanges, Has.All.LessThan(9_000), "every Lance BPL detonated at its 8 km standoff");
        Assert.That(worstLinger, Is.LessThanOrEqualTo(10), "a missile that missed self-destructs instead of flying on");
    }
}
