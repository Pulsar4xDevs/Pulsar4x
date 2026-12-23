using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.JumpPoints;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Transfers between systems asked for while a system processes are queued and applied on the main thread at the end of
/// the step, in entity-id order (<see cref="PendingTransfers"/>). Outside a step they apply at once.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CrossSystemTransferTests
{
    /// <summary>A game with <paramref name="count"/> empty systems. Nothing is ever removed from them, so each lists its entities in the order they were added.</summary>
    static (Game Game, List<StarSystem> Systems) EmptySystems(int count)
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = count, CreatePlayerFaction = false }, store);
        var systems = new List<StarSystem>();
        for (int i = 0; i < count; i++)
        {
            var system = new StarSystem();
            system.Initialize(game, $"Transfer {i}", -1);
            systems.Add(system);
        }
        return (game, systems);
    }

    static Entity AddNamed(EntityManager manager, string name)
    {
        var entity = Entity.Create();
        manager.AddEntity(entity, new BaseDataBlob[] { new NameDB(name) });
        return entity;
    }

    static List<int> Ids(EntityManager manager) => manager.GetAllEntites().Select(e => e.Id).ToList();

    [Test]
    public void OutsideAStep_ATransferAppliesAtOnce()
    {
        var (game, systems) = EmptySystems(2);
        var entity = AddNamed(systems[0], "now");
        bool ran = false;

        game.Transfers.Transfer(entity, systems[1], () => ran = true);

        Assert.That(entity.Manager, Is.SameAs(systems[1]));
        Assert.That(systems[1].IsValidEntity(entity), Is.True);
        Assert.That(ran, Is.True);
        Assert.That(game.Transfers.Count, Is.Zero);
    }

    [Test]
    public void InsideAStep_ATransferWaitsForTheEndOfTheStep()
    {
        var (game, systems) = EmptySystems(2);
        var (from, to) = (systems[0], systems[1]);
        var entity = AddNamed(from, "later");
        var toBefore = Ids(to);
        bool ran = false;

        using (from.EnterProcessing())
            game.Transfers.Transfer(entity, to, () => ran = true);

        Assert.That(entity.Manager, Is.SameAs(from));
        Assert.That(entity.IsValid, Is.True);
        Assert.That(Ids(to), Is.EqualTo(toBefore), "nothing reaches the target before the end of the step");
        Assert.That(ran, Is.False);
        Assert.That(game.Transfers.Count, Is.EqualTo(1));

        game.Transfers.ApplyPending();

        Assert.That(ran, Is.True);
        Assert.That(entity.Manager, Is.SameAs(to));
        Assert.That(to.IsValidEntity(entity), Is.True);
        Assert.That(to.GetAllEntitiesWithDataBlob<NameDB>(), Does.Contain(entity));
        Assert.That(entity.TryGetDataBlob<NameDB>(out var name) && name.DefaultName == "later", Is.True, "the datablobs came along");
        Assert.That(game.Transfers.Count, Is.Zero);
    }

    [Test]
    public void DuringAStep_ATransferFromAnotherThread_IsQueuedToo()
    {
        var (game, systems) = EmptySystems(2);
        var entity = AddNamed(systems[0], "from the ui");
        bool ran = false;

        game.Transfers.BeginStep();
        game.Transfers.Transfer(entity, systems[1], () => ran = true); // no system is processing on this thread
        Assert.That(entity.Manager, Is.SameAs(systems[0]));
        Assert.That(ran, Is.False);
        Assert.That(game.Transfers.Count, Is.EqualTo(1));

        game.Transfers.ApplyPending();
        Assert.That(entity.Manager, Is.SameAs(systems[1]));
        Assert.That(ran, Is.True);
        Assert.That(game.Transfers.InStep, Is.False);

        var back = AddNamed(systems[1], "after the step");
        game.Transfers.Transfer(back, systems[0]);
        Assert.That(back.Manager, Is.SameAs(systems[0]), "between steps it applies at once again");
    }

    [Test]
    public void AFaultedStep_StillAppliesWhatWasQueued()
    {
        var (game, systems) = EmptySystems(2);
        game.Settings.EnforceSingleThread = true;
        game.Settings.EnableMultiThreading = false;
        var (from, to) = (systems[0], systems[1]);
        from.SetActivityStateInternal(SystemActivityState.Foreground);
        var entity = AddNamed(from, "queued");
        var boom = AddNamed(from, "boom");
        from.ManagerSubpulses.AddEntityInterupt(from.ManagerSubpulses.StarSysDateTime, "NotAProcessor", boom);
        bool ran = false;
        using (from.EnterProcessing())
            game.Transfers.Transfer(entity, to, () => ran = true);

        game.TimePulse.TimeStep();

        Assert.That(game.TimePulse.LastFault, Is.Not.Null, "the step faulted");
        Assert.That(entity.Manager, Is.SameAs(to));
        Assert.That(ran, Is.True);
        Assert.That(game.Transfers.Count, Is.Zero);
        Assert.That(game.Transfers.InStep, Is.False);
    }

    [Test]
    public void AnEntityRemovedLaterInTheStep_IsNotTransferred()
    {
        var (game, systems) = EmptySystems(2);
        var (from, to) = (systems[0], systems[1]);
        var entity = AddNamed(from, "destroyed");
        bool ran = false;

        using (from.EnterProcessing())
        {
            game.Transfers.Transfer(entity, to, () => ran = true);
            from.TagEntityForRemoval(entity);
        }
        game.Transfers.ApplyPending();

        Assert.That(to.IsValidEntity(entity), Is.False);
        Assert.That(ran, Is.False);
        Assert.That(game.Transfers.Count, Is.Zero);
    }

    [Test]
    public void QueuedTransfers_ApplyInIdOrder_AndOneEntitysTransfersKeepTheirOrder()
    {
        var (game, systems) = EmptySystems(3);
        var (a, b, c) = (systems[0], systems[1], systems[2]);
        var entities = Enumerable.Range(0, 30).Select(k => AddNamed(a, $"e{k}")).ToList();
        var twice = entities[10];
        var rng = new Random(7);
        var shuffled = entities.OrderBy(_ => rng.Next()).ToList();
        Assert.That(shuffled.Select(e => e.Id), Is.Not.Ordered, "the requests must not already be in id order");
        int bBefore = b.EntityCount;
        var calls = new List<string>();

        using (a.EnterProcessing())
        {
            foreach (var entity in shuffled)
            {
                game.Transfers.Transfer(entity, b, () => calls.Add($"{entity.Id}->b"));
                if (entity == twice)
                    game.Transfers.Transfer(entity, c, () => calls.Add($"{entity.Id}->c"));
            }
        }
        game.Transfers.ApplyPending();

        var expected = new List<string>();
        foreach (var entity in entities.OrderBy(e => e.Id))
        {
            expected.Add($"{entity.Id}->b");
            if (entity == twice)
                expected.Add($"{entity.Id}->c");
        }
        Assert.That(calls, Is.EqualTo(expected));
        Assert.That(b.GetAllEntites().Skip(bBefore).Select(e => e.Id), Is.EqualTo(entities.Select(e => e.Id).OrderBy(id => id)),
            "the target lists its arrivals in id order");
        Assert.That(twice.Manager, Is.SameAs(c), "the second transfer of the same entity ran after the first");
        Assert.That(entities.Where(e => e != twice).All(e => e.Manager == b), Is.True);
    }

    /// <summary>
    /// Five systems run in parallel, each queueing transfers of 200 of its own entities to the others (in descending id
    /// order) while adding entities to its own manager. No manager may receive anything during the parallel phase, and
    /// after the apply every target lists its arrivals in id order, the same in every round.
    /// </summary>
    [Test]
    public void ParallelSystems_QueueTheirTransfers_AndTheEndOfStepAppliesThemInIdOrder_EveryRound()
    {
        const int systemCount = 5, perSystem = 200, localEvery = 10, rounds = 20;
        var (game, systems) = EmptySystems(systemCount);
        string? firstRound = null;

        for (int round = 0; round < rounds; round++)
        {
            // Fresh movers each round, made on the main thread: system i's k-th mover goes to system i+1+(k mod 4).
            var movers = new List<(Entity Entity, int From, int To, int K)>();
            for (int i = 0; i < systemCount; i++)
                for (int k = 0; k < perSystem; k++)
                    movers.Add((AddNamed(systems[i], $"mover {round}/{i}/{k}"), i, (i + 1 + k % (systemCount - 1)) % systemCount, k));

            var before = systems.Select(s => Ids(s)).ToList();
            var locals = systems.Select(_ => new List<int>()).ToList();
            var applied = new List<int>();
            foreach (var system in systems)
                system.TopUpIdBlocks();

            Parallel.ForEach(Enumerable.Range(0, systemCount), i =>
            {
                using (systems[i].EnterProcessing())
                {
                    // Asked for in descending id order, so applying in the order asked would not come out sorted.
                    foreach (var mover in movers.Where(m => m.From == i).OrderByDescending(m => m.Entity.Id))
                    {
                        var entity = mover.Entity;
                        game.Transfers.Transfer(entity, systems[mover.To], () => { lock (applied) applied.Add(entity.Id); });
                        // Local work on this system's own manager, between the requests.
                        if (mover.K % localEvery == 0)
                            locals[i].Add(AddNamed(systems[i], $"local {round}/{i}").Id);
                    }
                }
            });

            for (int i = 0; i < systemCount; i++)
                Assert.That(Ids(systems[i]), Is.EqualTo(before[i].Concat(locals[i])),
                    $"round {round}: system {i} changed by more than its own work during the parallel phase");
            Assert.That(applied, Is.Empty, "callbacks wait for the end of the step");
            Assert.That(game.Transfers.Count, Is.EqualTo(movers.Count));

            game.Transfers.ApplyPending();

            Assert.That(game.Transfers.Count, Is.Zero);
            Assert.That(applied, Is.EqualTo(movers.Select(m => m.Entity.Id).OrderBy(id => id)), $"round {round}: callbacks in id order");
            EntityManager.ThrowIfDuplicateIds(game);

            var fingerprint = new List<string>();
            for (int t = 0; t < systemCount; t++)
            {
                var arrivals = movers.Where(m => m.To == t).ToDictionary(m => m.Entity.Id);
                var all = Ids(systems[t]);
                int kept = before[t].Count + locals[t].Count;
                Assert.That(all.Take(kept), Is.EqualTo(before[t].Concat(locals[t])));
                Assert.That(all.Skip(kept), Is.EqualTo(arrivals.Keys.OrderBy(id => id)),
                    $"round {round}: system {t} lists each arrival once, in id order");
                Assert.That(arrivals.Values.All(m => m.Entity.Manager == systems[t] && m.Entity.IsValid), Is.True);
                fingerprint.Add($"{t}: " + string.Join(",", all.Skip(kept).Select(id => $"{arrivals[id].From}/{arrivals[id].K}")));
            }
            string joined = string.Join("\n", fingerprint);
            firstRound ??= joined;
            Assert.That(joined, Is.EqualTo(firstRound), $"round {round}: the same order every round");
        }
    }

    /// <summary>
    /// Inside a step the jump only queues the transit. It is not finished (so the action queue does not mark it done and
    /// wake the ship's agent while the ship is still at the near gate) until the transit applies, and running it again
    /// in the same step does not queue a second one.
    /// </summary>
    [Test]
    public void InsideAStep_AJumpFinishesWhenTheShipArrives_AndQueuesOneTransit()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 503);
        var game = created.Game;
        var sol = game.Systems.Single(s => s.ManagerID == "system-sol");
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == created.Faction.Id);
        var gate = sol.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).First(j => j.TargetStarId >= 0);
        if (gate.IsStub)
        {
            game.Galaxy!.RequestBuild(gate.TargetStarId!.Value);
            game.Galaxy.RunPendingBuilds();
        }
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(gate.DestinationId, out var farSide), Is.True);
        ship.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 0));   // the transit is under test, not the drive
        var jump = ShipJumpAction.Create(ship, gate);
        // Handed in (which binds it to the ship) but due later, so only the calls below run it.
        jump.ActionOnDate = game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(1);
        Assert.That(game.OrderHandler.HandleOrder(jump), Is.True);

        using (sol.EnterProcessing())
        {
            jump.Execute(sol.StarSysDateTime);
            jump.Execute(sol.StarSysDateTime);
        }

        Assert.That(game.Transfers.Count, Is.EqualTo(1), "one transit queued");
        Assert.That(jump.PollFinished(), Is.False, "not finished while the ship is still at the near gate");
        Assert.That(ship.Manager, Is.SameAs(sol));

        game.Transfers.ApplyPending();

        Assert.That(jump.PollFinished(), Is.True);
        Assert.That(ship.Manager, Is.SameAs(farSide.Manager));
        if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(positionDB.Parent, Is.SameAs(farSide));
    }

    [Test]
    public void ThreadedStep_AShipJumps_AndEndsTheStepAtTheFarGate()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 503);
        var game = created.Game;
        int faction = created.Faction.Id;
        var sol = game.Systems.Single(s => s.ManagerID == "system-sol");
        sol.IncrementExternalObserver();
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == faction);
        var gate = sol.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).First(j => j.TargetStarId >= 0);
        game.Settings.EnforceSingleThread = true;
        game.Settings.EnableMultiThreading = true;

        ship.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 0));   // the transit is under test, not the drive
        // Due an hour from now, so the jump runs inside a step rather than when the order is handed in.
        var jump = ShipJumpAction.Create(ship, gate);
        jump.ActionOnDate = game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(1);
        game.OrderHandler.HandleOrder(jump);
        Assert.That(ship.Manager, Is.SameAs(sol), "the jump has not run yet");
        for (int step = 0; step < 100 && ship.Manager == sol; step++)
        {
            game.TimePulse.TimeStep();
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.Report);
        }

        Assert.That(game.GlobalManager.TryGetGlobalEntityById(gate.DestinationId, out var farSide), Is.True);
        Assert.That(ship.Manager, Is.SameAs(farSide.Manager), "the ship went through");
        if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(shipPositionDB.Parent, Is.SameAs(farSide), "the ship is parked at the far gate");
        Assert.That(ship.HasDataBlob<WarpMovingDB>(), Is.False);
        Assert.That(game.Transfers.Count, Is.Zero, "nothing stays queued after a step");
    }
}
