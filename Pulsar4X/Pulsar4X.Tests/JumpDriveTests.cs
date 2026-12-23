using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog item 19: the jump drive is its own component. Warp moves a ship to a gate; only a jump drive takes it through,
/// and each jump draws energy in proportion to the hull's dry mass (docs/plans/jump-drive.md).
/// </summary>
[TestFixture]
[NonParallelizable]
public class JumpDriveTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    sealed record Scene(Game Game, StarSystem Sol, Entity Faction, Entity Ship, JumpPointDB Gate, Entity FarSide, DateTime Due);

    /// <summary>The warp-tech start: a faction ship with warp and a jump drive, and a built gate out of Sol.</summary>
    static Scene Build()
    {
        var created = GameSetup.NewFromScenario("Data", WarpTechStart, 503);
        var game = created.Game;
        var sol = game.Systems.Single(s => s.ManagerID == "system-sol");
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .First(s => s.FactionOwnerID == created.Faction.Id && s.HasDataBlob<WarpAbilityDB>());
        var gate = sol.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).First(j => j.TargetStarId >= 0);
        if (gate.IsStub)
        {
            game.Galaxy!.RequestBuild(gate.TargetStarId!.Value);
            game.Galaxy.RunPendingBuilds();
        }
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(gate.DestinationId, out var farSide), Is.True);
        return new Scene(game, sol, created.Faction, ship, gate, farSide, game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(1));
    }

    static ShipJumpAction HandInJump(Scene s)
    {
        var jump = ShipJumpAction.Create(s.Ship, s.Gate);
        jump.ActionOnDate = s.Due;
        Assert.That(s.Game.OrderHandler.HandleOrder(jump), Is.True);
        return jump;
    }

    static void ProcessInStep(Scene s, Entity entity)
    {
        using (s.Sol.EnterProcessing())
            s.Game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor)).ProcessEntity(entity, s.Due);
    }

    static string Electricity(Entity ship) => (ship.TryGetDataBlob<JumpDriveAbilityDB>(out var jumpDriveAbilityDB) ? jumpDriveAbilityDB : throw new KeyNotFoundException(nameof(JumpDriveAbilityDB))).EnergyType;

    static IEnumerable<ShipSnapshot> EveryShip(IEnumerable<FleetSnapshot> fleets)
        => fleets.SelectMany(f => f.Ships.Concat(EveryShip(f.SubFleets)));

    static ShipSnapshot Snapshot(Scene s)
    {
        var hierarchy = new GameProjector(s.Game).ProjectFleetHierarchy(s.Faction.Id);
        return EveryShip(hierarchy.Fleets).Concat(hierarchy.UnattachedShips).Single(snap => snap.Id == s.Ship.Id);
    }

    [Test]
    public void WarpTechStart_WarpShipsHaveAJumpDrive_AndEarlyTechShipsHaveNone()
    {
        var warp = GameSetup.NewFromScenario("Data", WarpTechStart, 503).Game;
        var warpShips = warp.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).ToList();
        Assert.That(warpShips.Where(s => s.HasDataBlob<WarpAbilityDB>()), Is.Not.Empty);
        foreach (var ship in warpShips)
        {
            if (!ship.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string name = nameDB.DefaultName;
            Assert.That(ship.HasDataBlob<JumpDriveAbilityDB>(), Is.EqualTo(ship.HasDataBlob<WarpAbilityDB>()), name);
            if (ship.HasDataBlob<JumpDriveAbilityDB>())
                Assert.That(JumpDrive.CanJump(ship, out var reason), Is.True, name + ": " + reason);
        }

        var early = GameSetup.NewFromScenario("Data", EarlyTech, 503).Game;
        var earlyShips = early.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).ToList();
        Assert.That(earlyShips, Is.Not.Empty);
        Assert.That(earlyShips.Any(s => s.HasDataBlob<JumpDriveAbilityDB>()), Is.False);
    }

    [Test]
    public void TheTech_SitsBehindWarp_AndUnlocksTheTemplate()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        Assert.That(store.Techs["tech-early-warp-drive"].Unlocks[1], Does.Contain("tech-jump-drive"));
        Assert.That(store.Techs["tech-jump-drive"].Unlocks[1], Is.EqualTo(new[] { JumpDriveMigration.TemplateId }));
        Assert.That(store.ComponentTemplates, Does.ContainKey(JumpDriveMigration.TemplateId));
    }

    [Test]
    public void AWarpShipWithoutAJumpDrive_CannotJump()
    {
        var s = Build();
        s.Ship.RemoveDataBlob<JumpDriveAbilityDB>();
        Assert.That(s.Ship.HasDataBlob<WarpAbilityDB>(), Is.True);

        Assert.That(Snapshot(s).CanJump, Is.False, "the projector");
        Assert.That(JumpDrive.CanJump(s.Ship, out var reason), Is.False);
        Assert.That(reason, Is.EqualTo("no jump drive"));

        var jump = HandInJump(s);
        ProcessInStep(s, s.Ship);
        Assert.That(jump.Status, Is.EqualTo(ActionStatus.Failed));
        Assert.That(jump.FailureMessage, Does.Contain("no jump drive"));
        Assert.That(s.Game.Transfers.Count, Is.Zero);
        Assert.That(s.Ship.Manager, Is.SameAs(s.Sol));
    }

    [Test]
    public void AFleetJumpOrder_SkipsShipsWithoutAJumpDrive_AndFailsWhenNoneHasOne()
    {
        var s = Build();
        var fleet = s.Sol.GetAllEntitiesWithDataBlob<FleetDB>().Concat(s.Game.GlobalManager.GetAllEntitiesWithDataBlob<FleetDB>())
            .First(f => f.FactionOwnerID == s.Faction.Id && f.HasDataBlob<ActionQueueDB>()
                        && (f.TryGetDataBlob<FleetDB>(out var fleetDB) ? fleetDB : throw new KeyNotFoundException(nameof(FleetDB))).Children.Any(c => c.HasDataBlob<ShipInfoDB>()));
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        var ships = fleetFleetDB.Children.Where(c => c.HasDataBlob<ShipInfoDB>()).ToList();
        foreach (var ship in ships)
        {
            if (ship.Manager != s.Sol) Assert.Ignore("the fleet's ships are not all in Sol");
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.SetParent(s.Gate.OwningEntity);
            if (ship.HasDataBlob<JumpDriveAbilityDB>())
                ship.RemoveDataBlob<JumpDriveAbilityDB>();
        }
        var order = new JumpOrder
        {
            RequestingFactionGuid = s.Faction.Id,
            EntityCommandingGuid = fleet.Id,
            CreatedDate = s.Sol.StarSysDateTime,
            ActionOnDate = s.Due,
        };
        typeof(JumpOrder).GetProperty(nameof(JumpOrder.JumpGate))!.SetValue(order, s.Gate);
        Assert.That(s.Game.OrderHandler.HandleOrder(order), Is.True);

        ProcessInStep(s, fleet);

        foreach (var ship in ships)
        {
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            Assert.That(actionQueueDB.ActionList.OfType<ShipJumpAction>(), Is.Empty, "no jump queued");
        }
        Assert.That(order.Status, Is.EqualTo(ActionStatus.Failed));
        Assert.That(order.FailureMessage, Does.Contain("jump drive"));
        Assert.That(s.Game.Transfers.Count, Is.Zero, "the fleet entity does not jump on its own");
    }

    [Test]
    public void AShipWithBoth_Jumps_AndPaysTheJumpEnergy()
    {
        var s = Build();
        Assert.That(Snapshot(s).CanJump, Is.True, "the projector");
        double need = JumpDrive.EnergyNeeded(s.Ship);
        if (!s.Ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double dry = massVolumeDB.MassDry;
        if (!s.Ship.TryGetDataBlob<JumpDriveAbilityDB>(out var shipJumpDriveAbilityDB)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        Assert.That(need, Is.EqualTo(shipJumpDriveAbilityDB.EnergyPerTonne_kJ * dry / 1000).Within(1e-6));
        Assert.That(need, Is.GreaterThan(0));

        // The draw itself: exactly the jump energy, at the time asked.
        if (!s.Ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        var now = s.Ship.StarSysDateTime;
        EnergyGenProcessor.EnergyGen(s.Ship, now);
        power.EnergyStored[Electricity(s.Ship)] = power.EnergyStoreMax[Electricity(s.Ship)];
        double before = power.EnergyStored[Electricity(s.Ship)];
        Assert.That(JumpDrive.TryPayEnergy(s.Ship, now), Is.True);
        Assert.That(before - power.EnergyStored[Electricity(s.Ship)], Is.EqualTo(need).Within(need * 1e-6));

        // Through the order: a full store pays and the ship goes through.
        power.EnergyStored[Electricity(s.Ship)] = power.EnergyStoreMax[Electricity(s.Ship)];
        var jump = HandInJump(s);
        ProcessInStep(s, s.Ship);
        Assert.That(jump.Status, Is.Not.EqualTo(ActionStatus.Failed), jump.FailureMessage);
        Assert.That(s.Game.Transfers.Count, Is.EqualTo(1));
        Assert.That(power.EnergyStored[Electricity(s.Ship)], Is.LessThanOrEqualTo(power.EnergyStoreMax[Electricity(s.Ship)] - need + 1e-6),
            "the jump drew its energy");
        s.Game.Transfers.ApplyPending();
        Assert.That(s.Ship.Manager, Is.SameAs(s.FarSide.Manager));
    }

    [Test]
    public void AShortStore_Waits_ThenJumpsOnceCharged()
    {
        var s = Build();
        if (!s.Ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double need = JumpDrive.EnergyNeeded(s.Ship);
        EnergyGenProcessor.EnergyGen(s.Ship, s.Ship.StarSysDateTime);
        power.EnergyStored[Electricity(s.Ship)] = 0;
        // An hour of the plant cannot cover it.
        Assert.That(power.TotalOutputMax * 3600, Is.LessThan(need));

        var jump = HandInJump(s);
        ProcessInStep(s, s.Ship);
        Assert.That(jump.Status, Is.Not.EqualTo(ActionStatus.Failed), jump.FailureMessage);
        Assert.That(jump.IsRunning, Is.False);
        Assert.That(jump.Details, Is.EqualTo("Charging the jump drive"));
        Assert.That(s.Game.Transfers.Count, Is.Zero, "waiting for charge");
        Assert.That(s.Ship.Manager, Is.SameAs(s.Sol));

        power.EnergyStored[Electricity(s.Ship)] = power.EnergyStoreMax[Electricity(s.Ship)];
        ProcessInStep(s, s.Ship);
        Assert.That(s.Game.Transfers.Count, Is.EqualTo(1), "charged: the jump goes ahead");
        s.Game.Transfers.ApplyPending();
        Assert.That(s.Ship.Manager, Is.SameAs(s.FarSide.Manager));
    }

    [Test]
    public void AStoreThatCanNeverHoldTheJump_OrAHullTooHeavy_FailsTheJump()
    {
        var s = Build();
        if (!s.Ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double need = JumpDrive.EnergyNeeded(s.Ship);
        power.EnergyStoreMax[Electricity(s.Ship)] = need / 2;
        Assert.That(JumpDrive.CanJump(s.Ship, out var reason), Is.False);
        Assert.That(reason, Does.Contain("cannot store"));
        var jump = HandInJump(s);
        ProcessInStep(s, s.Ship);
        Assert.That(jump.Status, Is.EqualTo(ActionStatus.Failed));
        Assert.That(s.Game.Transfers.Count, Is.Zero);

        var heavy = Build();
        if (!heavy.Ship.TryGetDataBlob<JumpDriveAbilityDB>(out var jumpDriveAbilityDB)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        jumpDriveAbilityDB.MaxJumpMass_kg = 1;
        Assert.That(JumpDrive.CanJump(heavy.Ship, out reason), Is.False);
        Assert.That(reason, Does.Contain("too heavy"));
    }

    [Test]
    public void RoutePlanning_DoesNotTakeAWarpOnlyShipThroughAJumpPoint()
    {
        var store = new ModDataStore();
        var loader = new ModLoader();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 4, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateFaction(game, "Haulers");
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        var (here, hereStar) = SystemWithStar(game, "Here");
        var (there, thereStar) = SystemWithStar(game, "There");
        var gateHere = Place(here, hereStar, new Vector3(3e11, 0, 0), Game.NeutralFactionId);
        var gateThere = Place(there, thereStar, new Vector3(3e11, 0, 0), Game.NeutralFactionId);
        gateHere.SetDataBlob(new JumpPointDB(gateThere));
        gateThere.SetDataBlob(new JumpPointDB(gateHere));
        info.KnownSystems.Add(here.ID);
        info.KnownSystems.Add(there.ID);
        info.RememberJumpPoint(gateHere);
        info.RememberJumpPoint(gateThere);
        var nearPlace = Place(here, hereStar, new Vector3(2e11, 0, 0), faction.Id);
        var farPlace = Place(there, thereStar, new Vector3(1e11, 0, 0), faction.Id);

        var ship = Entity.Create(faction.Id);
        here.AddEntity(ship, new List<BaseDataBlob>
        {
            new ShipInfoDB(),
            new PositionDB(new Vector3(1.496e11, 0, 0), hereStar),
            new ActionQueueDB(),
            new WarpAbilityDB { MaxSpeed = 1e9 },
            MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
        });

        Assert.That(TravelTime.TryHours(ship, nearPlace, out _), Is.True, "warp alone still travels in its own system");
        Assert.That(TravelTime.TryHours(ship, farPlace, out _), Is.False, "no jump drive: the far system is out of reach");
        Assert.That(JumpRoute.CanReach(ship, farPlace), Is.False);
        Assert.That(TravelTime.TryNearest(ship, new[] { farPlace, nearPlace }, out var nearest, out _, out _), Is.True);
        Assert.That(nearest, Is.SameAs(nearPlace));

        ship.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 0));
        Assert.That(TravelTime.TryHours(ship, farPlace, out _), Is.True, "with a jump drive the known jump is used");
        Assert.That(JumpRoute.CanReach(ship, farPlace), Is.True);
    }

    static (StarSystem System, Entity Star) SystemWithStar(Game game, string name)
    {
        var system = new StarSystem();
        system.Initialize(game, name, -1);
        var star = Entity.Create();
        system.AddEntity(star, new List<BaseDataBlob>
        {
            new PositionDB(0, 0, 0),
            MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
        });
        return (system, star);
    }

    static Entity Place(StarSystem system, Entity star, Vector3 at, int owner)
    {
        var place = Entity.Create(owner);
        system.AddEntity(place, new List<BaseDataBlob>
        {
            new PositionDB(at, star),
            new NameDB("Place"),
        });
        return place;
    }

    [Test]
    public void AnOldSave_GivesEveryWarpShipAJumpDrive_AndWarpBuildersTheTemplate()
    {
        var created = GameSetup.NewFromScenario("Data", WarpTechStart, 503);
        var game = created.Game;
        var ships = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).ToList();
        var warpIds = ships.Where(s => s.HasDataBlob<WarpAbilityDB>()).Select(s => s.Id).ToList();
        var otherIds = ships.Where(s => !s.HasDataBlob<WarpAbilityDB>()).Select(s => s.Id).ToList();
        Assert.That(warpIds, Is.Not.Empty);
        Assert.That(otherIds, Is.Not.Empty, "a ship without warp (the sensor sat)");

        // Make it a save from before item 19: no ship has the ability and no faction knows the template.
        foreach (var ship in ships.Where(s => s.HasDataBlob<JumpDriveAbilityDB>()))
            ship.RemoveDataBlob<JumpDriveAbilityDB>();
        var warpBuilders = new List<int>();
        foreach (var faction in game.Factions.Values)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            if (data.ComponentTemplates.ContainsKey("alcubierre-warp-drive"))
                warpBuilders.Add(faction.Id);
            data.ComponentTemplates.Remove(JumpDriveMigration.TemplateId);
            data.LockedComponentTemplates.Remove(JumpDriveMigration.TemplateId);
        }
        Assert.That(warpBuilders, Does.Contain(created.Faction.Id));

        var (loaded, _) = GameSetup.LoadSaveJson(Game.Save(game));

        foreach (int id in warpIds)
        {
            Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(id, out var ship), Is.True);
            if (!ship.TryGetDataBlob<NameDB>(out var shipNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            Assert.That(ship.TryGetDataBlob<JumpDriveAbilityDB>(out var drive), Is.True, shipNameDB.DefaultName);
            Assert.That(drive!.MaxJumpMass_kg, Is.EqualTo(double.MaxValue), "no hull limit for an old ship");
            Assert.That(JumpDrive.CanJump(ship, out var reason), Is.True, reason);
        }
        foreach (int id in otherIds)
        {
            Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(id, out var ship), Is.True);
            Assert.That(ship.HasDataBlob<JumpDriveAbilityDB>(), Is.False);
        }
        foreach (int id in warpBuilders)
        {
            if (!loaded.Factions[id].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(factionInfoDB2.Data.ComponentTemplates, Does.ContainKey(JumpDriveMigration.TemplateId));
        }

        // Running it again changes nothing.
        JumpDriveMigration.AfterLoad(loaded);
        Assert.That(loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<JumpDriveAbilityDB>()).Count(), Is.EqualTo(warpIds.Count));
    }
}
