using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// The jump-drive read surface for the UI: <see cref="JumpDriveView"/>, <see cref="JumpRefusalReason"/> on the ship
/// snapshot, and <see cref="FleetSnapshot.AnyShipCanJump"/>. The existing CanJump flags stay "has a drive".
/// </summary>
[TestFixture]
[NonParallelizable]
public class JumpApiTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    sealed record Scene(Game Game, StarSystem Sol, Entity Faction, Entity Ship);

    /// <summary>The warp-tech start: a faction ship in Sol with warp and a jump drive.</summary>
    static Scene Build()
    {
        var created = GameSetup.NewFromScenario("Data", WarpTechStart, 503);
        var sol = created.Game.Systems.Single(s => s.ManagerID == "system-sol");
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .First(s => s.FactionOwnerID == created.Faction.Id && s.HasDataBlob<WarpAbilityDB>());
        return new Scene(created.Game, sol, created.Faction, ship);
    }

    static string EnergyType(Entity ship) => (ship.TryGetDataBlob<JumpDriveAbilityDB>(out var jumpDriveAbilityDB) ? jumpDriveAbilityDB : throw new KeyNotFoundException(nameof(JumpDriveAbilityDB))).EnergyType;

    static void SetStored(Entity ship, double kJ) => (ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB) ? energyGenAbilityDB : throw new KeyNotFoundException(nameof(EnergyGenAbilityDB))).EnergyStored[EnergyType(ship)] = kJ;

    static void FillStore(Entity ship)
    {
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        power.EnergyStored[EnergyType(ship)] = power.EnergyStoreMax[EnergyType(ship)];
    }

    static IEnumerable<ShipSnapshot> EveryShip(IEnumerable<FleetSnapshot> fleets)
        => fleets.SelectMany(f => f.Ships.Concat(EveryShip(f.SubFleets)));

    static IEnumerable<FleetSnapshot> EveryFleet(IEnumerable<FleetSnapshot> fleets)
        => fleets.SelectMany(f => new[] { f }.Concat(EveryFleet(f.SubFleets)));

    static ShipSnapshot Snapshot(Scene s, Entity ship)
    {
        var hierarchy = new GameProjector(s.Game).ProjectFleetHierarchy(s.Faction.Id);
        return EveryShip(hierarchy.Fleets).Concat(hierarchy.UnattachedShips).Single(snap => snap.Id == ship.Id);
    }

    static FleetSnapshot FleetSnap(Scene s, Entity fleet)
        => EveryFleet(new GameProjector(s.Game).ProjectFleetHierarchy(s.Faction.Id).Fleets).Single(f => f.Id == fleet.Id);

    /// <summary>Asserts the engine refusal, its text against CanJump's, and the ship snapshot agree.</summary>
    static void AssertRefusal(Scene s, Entity ship, JumpRefusalReason expected, bool canJump)
    {
        bool can = JumpDrive.CanJump(ship, out string canJumpReason);
        Assert.That(can, Is.EqualTo(canJump), "JumpDrive.CanJump: " + canJumpReason);
        var refusal = JumpDrive.Refusal(ship, out string text);
        Assert.That(refusal, Is.EqualTo(expected));
        if (!can)
            Assert.That(text, Is.EqualTo(canJumpReason), "the refusal reuses CanJump's words");
        else if (expected == JumpRefusalReason.None)
            Assert.That(text, Is.Empty);

        var snap = Snapshot(s, ship);
        Assert.That(snap.JumpRefusal, Is.EqualTo(expected), "the projector");
        Assert.That(snap.JumpRefusalText, Is.EqualTo(text));
        Assert.That(snap.CanJump, Is.EqualTo(ship.HasDataBlob<JumpDriveAbilityDB>()), "CanJump is still \"has a drive\"");
    }

    [Test]
    public void AFullStore_IsNone()
    {
        var s = Build();
        FillStore(s.Ship);
        AssertRefusal(s, s.Ship, JumpRefusalReason.None, canJump: true);
    }

    [Test]
    public void AShortStore_IsStillCharging_AndCanJumpStaysTrue()
    {
        var s = Build();
        double need = JumpDrive.EnergyNeeded(s.Ship);
        SetStored(s.Ship, need / 2);
        AssertRefusal(s, s.Ship, JumpRefusalReason.StillCharging, canJump: true);
        Assert.That(Snapshot(s, s.Ship).JumpRefusalText, Is.EqualTo("charging the jump drive"));

        SetStored(s.Ship, need);
        AssertRefusal(s, s.Ship, JumpRefusalReason.None, canJump: true);
    }

    [Test]
    public void AStoreThatCanNeverHoldTheJump_IsBatteriesTooSmall()
    {
        var s = Build();
        if (!s.Ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double need = JumpDrive.EnergyNeeded(s.Ship);
        power.EnergyStoreMax[EnergyType(s.Ship)] = need / 2;
        SetStored(s.Ship, need / 2);
        AssertRefusal(s, s.Ship, JumpRefusalReason.BatteriesTooSmall, canJump: false);
        Assert.That(Snapshot(s, s.Ship).JumpRefusalText, Is.EqualTo("the ship cannot store the energy a jump takes"));
    }

    [Test]
    public void AHullTooHeavy_IsHullTooHeavy()
    {
        var s = Build();
        FillStore(s.Ship);
        if (!s.Ship.TryGetDataBlob<JumpDriveAbilityDB>(out var shipJumpDriveAbilityDB)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        shipJumpDriveAbilityDB.MaxJumpMass_kg = 1;
        AssertRefusal(s, s.Ship, JumpRefusalReason.HullTooHeavy, canJump: false);
        Assert.That(Snapshot(s, s.Ship).JumpRefusalText, Is.EqualTo("the hull is too heavy for its jump drive"));
    }

    [Test]
    public void AShipWithNoDrive_HasNoView_AndIsNoDrive()
    {
        var s = Build();
        s.Ship.RemoveDataBlob<JumpDriveAbilityDB>();
        AssertRefusal(s, s.Ship, JumpRefusalReason.NoDrive, canJump: false);
        var snap = Snapshot(s, s.Ship);
        Assert.That(snap.JumpDrive, Is.Null);
        Assert.That(snap.CanJump, Is.False);
        Assert.That(snap.JumpRefusalText, Is.EqualTo("no jump drive"));
    }

    [Test]
    public void TheView_CarriesTheDrive_AndOneJumpsEnergy()
    {
        var s = Build();
        if (!s.Ship.TryGetDataBlob<JumpDriveAbilityDB>(out var drive)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        var view = Snapshot(s, s.Ship).JumpDrive;
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.MaxJumpMassKg, Is.EqualTo(drive.MaxJumpMass_kg));
        Assert.That(view.EnergyPerTonneKJ, Is.EqualTo(drive.EnergyPerTonne_kJ));
        Assert.That(view.EnergyTypeId, Is.EqualTo(drive.EnergyType));
        Assert.That(view.EnergyTypeId, Is.EqualTo("electricity"));
        Assert.That(view.EnergyForJumpKJ, Is.EqualTo(JumpDrive.EnergyNeeded(s.Ship)));
        Assert.That(view.EnergyForJumpKJ, Is.GreaterThan(0));

        // Twice the dry mass, twice the energy.
        if (!s.Ship.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double dry = mass.MassDry;
        mass.MassDry = dry * 2;
        var heavier = Snapshot(s, s.Ship).JumpDrive!;
        Assert.That(heavier.EnergyForJumpKJ, Is.EqualTo(JumpDrive.EnergyNeeded(s.Ship)));
        Assert.That(heavier.EnergyForJumpKJ, Is.EqualTo(view.EnergyForJumpKJ * 2).Within(view.EnergyForJumpKJ * 1e-9));
    }

    // ----- fleets -----

    /// <summary>Takes <paramref name="ship"/> out of whichever fleets hold it.</summary>
    static void Detach(Scene s, Entity ship)
    {
        foreach (var fleet in s.Sol.GetAllEntitiesWithDataBlob<FleetDB>().Concat(s.Game.GlobalManager.GetAllEntitiesWithDataBlob<FleetDB>()))
        {
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.RemoveChild(ship);
        }
    }

    /// <summary>A root fleet holding <paramref name="other"/> and a sub-fleet holding the scene ship.</summary>
    static (Entity Outer, Entity Inner, Entity Other) NestedFleets(Scene s)
    {
        var other = s.Sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(e => e.FactionOwnerID == s.Faction.Id && e != s.Ship);
        Detach(s, s.Ship);
        Detach(s, other);
        var outer = FleetFactory.Create(s.Sol, s.Faction.Id, "Outer");
        var inner = FleetFactory.Create(s.Sol, s.Faction.Id, "Inner");
        if (!outer.TryGetDataBlob<FleetDB>(out var outerFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        outerFleetDB.SetParent(s.Faction);
        if (!inner.TryGetDataBlob<FleetDB>(out var innerFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        innerFleetDB.SetParent(outer);
        if (!outer.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetDB.AddChild(other);
        if (!inner.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetDB2.AddChild(s.Ship);
        return (outer, inner, other);
    }

    [Test]
    public void AFleet_WithOneShipThatCanJump_AmongOthers_CanJump()
    {
        var s = Build();
        var other = s.Sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(e => e.FactionOwnerID == s.Faction.Id && e != s.Ship);
        Detach(s, s.Ship);
        Detach(s, other);
        var fleet = FleetFactory.Create(s.Sol, s.Faction.Id, "Mixed");
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetFleetDB.SetParent(s.Faction);
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetDB.AddChild(s.Ship);
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetDB2.AddChild(other);
        if (other.HasDataBlob<JumpDriveAbilityDB>())
            other.RemoveDataBlob<JumpDriveAbilityDB>();
        FillStore(s.Ship);

        var snap = FleetSnap(s, fleet);
        Assert.That(snap.Ships.Select(x => x.Id), Is.EquivalentTo(new[] { s.Ship.Id, other.Id }));
        Assert.That(snap.AnyShipCanJump, Is.True);
        Assert.That(snap.CanJump, Is.True);

        // Charging still counts: the ship can jump, its order waits.
        SetStored(s.Ship, 0);
        Assert.That(FleetSnap(s, fleet).AnyShipCanJump, Is.True);
    }

    [Test]
    public void AFleet_LooksIntoItsSubFleets()
    {
        var s = Build();
        var (outer, inner, other) = NestedFleets(s);
        if (other.HasDataBlob<JumpDriveAbilityDB>())
            other.RemoveDataBlob<JumpDriveAbilityDB>();
        FillStore(s.Ship);

        var snap = FleetSnap(s, outer);
        Assert.That(snap.Ships.Single().Id, Is.EqualTo(other.Id));
        Assert.That(snap.SubFleets.Single().Id, Is.EqualTo(inner.Id));
        Assert.That(snap.AnyShipCanJump, Is.True, "the sub-fleet's ship can jump");
        Assert.That(snap.CanJump, Is.True);
        Assert.That(FleetSnap(s, inner).AnyShipCanJump, Is.True);
    }

    [Test]
    public void AFleet_WhereNoShipHasADrive_CannotJump()
    {
        var s = Build();
        var (outer, _, other) = NestedFleets(s);
        foreach (var ship in new[] { s.Ship, other })
            if (ship.HasDataBlob<JumpDriveAbilityDB>())
                ship.RemoveDataBlob<JumpDriveAbilityDB>();

        var snap = FleetSnap(s, outer);
        Assert.That(snap.AnyShipCanJump, Is.False);
        Assert.That(snap.CanJump, Is.False);
    }

    [Test]
    public void AFleet_WhoseDrivesCannotTakeItsShips_CannotJump_ButCanJumpStaysTrue()
    {
        var s = Build();
        var (outer, _, other) = NestedFleets(s);
        FillStore(s.Ship);

        // Too heavy: the scene ship's drive takes 1 kg; the other's drive needs energy it cannot store.
        if (!s.Ship.TryGetDataBlob<JumpDriveAbilityDB>(out var jumpDriveAbilityDB)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        jumpDriveAbilityDB.MaxJumpMass_kg = 1;
        other.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 1e12));
        Assert.That(JumpDrive.Refusal(s.Ship, out _), Is.EqualTo(JumpRefusalReason.HullTooHeavy));
        Assert.That(JumpDrive.Refusal(other, out _), Is.EqualTo(JumpRefusalReason.BatteriesTooSmall));

        var snap = FleetSnap(s, outer);
        Assert.That(snap.AnyShipCanJump, Is.False);
        Assert.That(snap.CanJump, Is.True, "both ships still have a drive");

        // Batteries too small on both.
        if (!s.Ship.TryGetDataBlob<JumpDriveAbilityDB>(out var jumpDriveAbilityDB2)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        jumpDriveAbilityDB2.MaxJumpMass_kg = double.MaxValue;
        if (!s.Ship.TryGetDataBlob<EnergyGenAbilityDB>(out var shipEnergyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        shipEnergyGenAbilityDB.EnergyStoreMax[EnergyType(s.Ship)] = JumpDrive.EnergyNeeded(s.Ship) / 2;
        Assert.That(JumpDrive.Refusal(s.Ship, out _), Is.EqualTo(JumpRefusalReason.BatteriesTooSmall));
        Assert.That(FleetSnap(s, outer).AnyShipCanJump, Is.False);
    }
}
