using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>Strike follow-ups items 3 and 4: a missile with ground attack guidance, launched in play, brakes and strikes a colony.</summary>
[TestFixture]
[NonParallelizable]
public class GroundAttackMissileTests
{
    [Test]
    public void AGroundAttackMissile_FiredByTheFireControl_BrakesOnItsOwnFuel_AndStrikesTheColony()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
        game.Settings.EnforceSingleThread = true;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.GetDataBlob<ShipInfoDB>().Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
        var designs = game.Factions[ship.FactionOwnerID].GetDataBlob<FactionInfoDB>().MissileDesigns;
        var solid = designs[OrbitalStrikeQaStart.MissileId];
        var ga = designs[OrbitalStrikeQaStart.GroundAttackMissileId];
        Assert.That(GroundAttackGuidance.CanAttackGround(solid), Is.False, "no ground attack suite and a solid booster");
        Assert.That(GroundAttackGuidance.CanAttackGround(ga), Is.True);

        var fc = ship.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.Where(c => c.HasAblity<FireControlAbilityState>())
            .Select(c => c.GetAbilityState<FireControlAbilityState>())
            .First(f => f.GetChildrenInstances().Length == 1 && f.GetChildrenInstances()[0].Design.HasAttribute<MissileLauncherAtb>());
        var tube = fc.GetChildrenInstances()[0];
        var launcher = tube.Design.GetAttribute<MissileLauncherAtb>();
        Assert.That(GroundAttackGuidance.PlanFor(ship, colony, solid, launcher.LaunchSpeedFor(solid.WetMass)), Is.Null, "the old missile is not launched at the ground");
        Assert.That(tube.GetAbilityState<WeaponState>().AssignOrdnance(ga), Is.True);

        var warehouse = GroundStrike.Installations(colony).First(i => i.Design.Name == "Warehouse");
        SetTargetFireControlOrder.CreateCommand(game, game.TimePulse.GameGlobalDateTime, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, colony.Id, warehouse.SlotId);
        SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);

        // It launches when the colony comes round into its window (about an hour in: the frigate starts too close to it) and
        // flies down for about ten minutes.
        Entity? first = null;
        double launchedAt = 0, top = 0, last = 0, miss = 0;
        string? aim = null;
        var start = game.TimePulse.GameGlobalDateTime;
        for (int i = 0; i < 8000 && !colony.HasDataBlob<ColonyStrikeDB>(); i++)
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(1));
            game.TimePulse.WaitUntilStopped();
            first ??= ship.Manager!.GetAllDataBlobsOfType<MissileGuidanceDB>().FirstOrDefault(g => g.LaunchedById == ship.Id)?.OwningEntity;
            if (first == null || !first.IsValid)
                continue;
            var guidance = first.GetDataBlob<MissileGuidanceDB>();
            if (launchedAt == 0)
                launchedAt = (game.TimePulse.GameGlobalDateTime - start).TotalSeconds;
            double speed = first.GetDataBlob<NewtonMoveDB>().CurrentVector_ms.Length();
            top = Math.Max(top, speed);
            last = speed;
            miss = guidance.GroundMissM;
            aim = guidance.AimSlotId;
        }

        var log = ship.GetDataBlob<ShipLogDB>().Entries.Select(e => e.Text).ToList();
        foreach (var line in log.Where(l => l.Contains("Ground Attack")).Take(6))
            TestContext.Out.WriteLine(line);
        foreach (var line in colony.GetDataBlob<ShipLogDB>().Entries.TakeLast(2))
            TestContext.Out.WriteLine(line.Text);
        TestContext.Out.WriteLine($"launched {launchedAt:0} s in; fastest {top:0} m/s, {last:0} m/s at the top of the air; last predicted miss {miss:0} m; aimed at {aim}");

        Assert.That(first, Is.Not.Null, "the fire control launched it");
        Assert.That(aim, Is.EqualTo(warehouse.SlotId), "the fire control's aim slot is carried");
        Assert.That(log.Any(l => l.Contains("braking for")), Is.True, "it braked");
        Assert.That(top - last, Is.GreaterThan(2000), "the brake took more than 2 km/s off");
        Assert.That(colony.HasDataBlob<ColonyStrikeDB>(), Is.True, "the colony was struck");
        Assert.That(log.Any(l => l.Contains("struck")), Is.True);
        Assert.That(miss, Is.LessThan(GroundAttackGuidance.TerminalAimM * 2), "the terminal reserve brought it down on the aim");
        Assert.That(colony.GetDataBlob<ShipLogDB>().Entries.Any(e => e.Text.Contains("on Warehouse")), Is.True, "it came down on the aimed warehouse");
    }
}
