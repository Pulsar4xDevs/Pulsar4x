using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// The system map draws every entity at its snapshot elements propagated to the clock (<see cref="SnapshotPosition"/>). A
/// thrusting missile's elements (NewtonMoveView.Trajectory) must therefore carry the epoch its position is at: they used
/// to carry the manager's clock from the start of the pulse, so the map drew each missile a whole step ahead of where the
/// engine had it, and ahead of the ship that launched it. Uses the Sol Flashpoint fight at Ceres (OPAS Medina's salvo).
/// </summary>
[TestFixture]
[NonParallelizable]
public class MissileMapPositionTests
{
    sealed class StubSystem : IClientSystem
    {
        readonly Dictionary<int, EntitySnapshot> _entities;
        public StubSystem(SystemSnapshot s)
        {
            SystemId = s.SystemId; Name = s.Name; DateTime = s.DateTime;
            _entities = s.Entities.ToDictionary(x => x.Id);
        }
        public string SystemId { get; }
        public string Name { get; }
        public DateTime DateTime { get; }
        public IReadOnlyCollection<EntitySnapshot> Entities => _entities.Values;
        public EntitySnapshot? GetEntity(int id) => _entities.TryGetValue(id, out var e) ? e : null;
        public int Version => 0;
    }

    /// <summary>Steps Ceres to each time and checks the map position of Medina and every missile it launched against the engine.</summary>
    static void AssertMapMatchesEngine(int[] stepsToSeconds)
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        created.Game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(true);
        var game = created.Game;
        var system = created.System;
        var start = game.TimePulse.GameGlobalDateTime;
        var medina = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.DebuggerDisplay.Contains("OPAS Medina"));
        var projector = new Pulsar4X.Engine.Api.GameProjector(game);

        int missilesChecked = 0;
        foreach (int s in stepsToSeconds)
        {
            game.TimePulse.TimeStep(start.AddSeconds(s));
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);
            var now = system.StarSysDateTime;
            var snapshot = projector.ProjectSystem(system, medina.FactionOwnerID);
            var stub = new StubSystem(snapshot);

            var shipSnap = stub.GetEntity(medina.Id)!;
            var shipOnMap = shipSnap.AbsolutePositionM(stub, now);
            if (!medina.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var shipEngine = positionDB.AbsolutePosition;
            Assert.That((shipOnMap - shipEngine).Length(), Is.LessThan(10), $"{s} s: Medina (the client orbit maths drifts about 0.06 m/s from the engine) is drawn on its orbit");

            foreach (var g in system.GetAllDataBlobsOfType<MissileGuidanceDB>().Where(g => g.LaunchedById == medina.Id))
            {
                var missile = g.OwningEntity;
                var snap = stub.GetEntity(missile!.Id);
                Assert.That(snap, Is.Not.Null);
                var onMap = snap!.AbsolutePositionM(stub, now);
                if (!missile.TryGetDataBlob<PositionDB>(out var missilePositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var engine = missilePositionDB.AbsolutePosition;
                Assert.That((onMap - engine).Length(), Is.LessThan(10),
                    $"{s} s: missile {missile.Id} is drawn where the engine has it (map {onMap.X:F1},{onMap.Y:F1} engine {engine.X:F1},{engine.Y:F1})");
                // Not drawn ahead of its launcher: the map offset from Medina is the engine offset.
                var mapOffset = onMap - shipOnMap;
                var engineOffset = engine - shipEngine;
                Assert.That((mapOffset - engineOffset).Length(), Is.LessThan(10), $"{s} s: missile {missile.Id} offset from Medina");
                missilesChecked++;
            }
        }
        Assert.That(missilesChecked, Is.GreaterThan(0), "Medina launched missiles");
        TestContext.Out.WriteLine($"{missilesChecked} missile samples drawn where the engine has them");
    }

    [Test, Timeout(600_000)]
    public void MissilesAreDrawnWhereTheEngineHasThem_OneSecondTicks()
        => AssertMapMatchesEngine(new[] { 1, 2, 3, 5 });

    [Test, Timeout(600_000)]
    public void MissilesAreDrawnWhereTheEngineHasThem_AfterALongTick()
        => AssertMapMatchesEngine(new[] { 1, 11, 41 });
}
