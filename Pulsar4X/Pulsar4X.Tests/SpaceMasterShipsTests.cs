using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Auth;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Tests.Salvage;

namespace Pulsar4X.Tests;

/// <summary>Space master spawn and edit ship commands (<see cref="SpaceMasterShips"/>), item 61 slice a.</summary>
[TestFixture]
public class SpaceMasterShipsTests : SalvageTestBase
{
    AuthenticationToken SmToken => new(_game.SpaceMaster);

    Entity Spawn(ShipPlacement placement, string name = "SM Test")
    {
        var ship = SpaceMasterShips.Spawn(_game, SmToken, _design, _faction.Id, placement, name);
        Assert.That(ship, Is.Not.Null);
        return ship!;
    }

    static double EarthRadius(Entity earth) => earth.GetDataBlob<MassVolumeDB>().RadiusInM;

    [Test]
    public void Spawn_InOrbit_HasTheAskedPeriapsisApoapsisAndInclination()
    {
        var ship = Spawn(ShipPlacement.Orbit(_earth, 400_000, 2_000_000, 30));
        var orbit = ship.GetDataBlob<OrbitDB>();
        double r = EarthRadius(_earth);
        Assert.That(orbit.Parent, Is.EqualTo(_earth));
        Assert.That(orbit.Periapsis, Is.EqualTo(r + 400_000).Within(1_000));
        Assert.That(orbit.Apoapsis, Is.EqualTo(r + 2_000_000).Within(1_000));
        Assert.That(orbit.Inclination * 180 / Math.PI, Is.EqualTo(30).Within(0.1));
        Assert.That(ship.FactionOwnerID, Is.EqualTo(_faction.Id));
        Assert.That(ship.GetDataBlob<NameDB>().GetName(_faction.Id), Is.EqualTo("SM Test"));
    }

    [Test]
    public void Spawn_Retrograde_FliesTheOtherWay()
    {
        var pro = Spawn(ShipPlacement.Circular(_earth, 1_000_000));
        var retro = Spawn(ShipPlacement.Circular(_earth, 1_000_000, 0, retrograde: true));
        var now = _earth.StarSysDateTime;
        var hPro = Vector3.Cross(OrbitMath.GetPosition(pro.GetDataBlob<OrbitDB>(), now), pro.GetDataBlob<OrbitDB>().InstantaneousOrbitalVelocityVector_m(now));
        var hRetro = Vector3.Cross(OrbitMath.GetPosition(retro.GetDataBlob<OrbitDB>(), now), retro.GetDataBlob<OrbitDB>().InstantaneousOrbitalVelocityVector_m(now));
        Assert.That(hPro.Z, Is.GreaterThan(0));
        Assert.That(hRetro.Z, Is.LessThan(0));
    }

    [Test]
    public void Spawn_AtPositionAndVelocity_StartsThere()
    {
        double r = EarthRadius(_earth) + 1_500_000;
        double v = Math.Sqrt(GeneralMath.StandardGravitationalParameter(_earth.GetDataBlob<MassVolumeDB>().MassDry) / r);
        var ship = Spawn(ShipPlacement.At(_earth, new Vector3(0, r, 0), new Vector3(-v, 0, 0)));
        var position = ship.GetDataBlob<PositionDB>();
        Assert.That(position.Parent, Is.EqualTo(_earth));
        Assert.That((position.RelativePosition - new Vector3(0, r, 0)).Length(), Is.LessThan(1_000));
        Assert.That(ship.GetDataBlob<OrbitDB>().Eccentricity, Is.LessThan(0.01));
    }

    [Test]
    public void Spawn_AtEarthL4_IsSixtyDegreesAheadOfEarthRoundTheSun()
    {
        var ship = Spawn(ShipPlacement.Lagrange(_earth, 4));
        var sun = _earth.GetDataBlob<OrbitDB>().Parent!;
        Assert.That(ship.GetDataBlob<PositionDB>().Parent, Is.EqualTo(sun));
        var shipAbs = ship.GetDataBlob<PositionDB>().AbsolutePosition;
        var earthAbs = _earth.GetDataBlob<PositionDB>().AbsolutePosition;
        var sunAbs = sun.GetDataBlob<PositionDB>().AbsolutePosition;
        double earthToSun = (earthAbs - sunAbs).Length();
        // L4 and L5 make an equilateral triangle with the sun and the earth.
        Assert.That((shipAbs - sunAbs).Length() / earthToSun, Is.EqualTo(1).Within(0.01));
        Assert.That((shipAbs - earthAbs).Length() / earthToSun, Is.EqualTo(1).Within(0.01));
    }

    [Test]
    public void Spawn_AtEarthL1_IsBetweenTheSunAndTheEarth()
    {
        var ship = Spawn(ShipPlacement.Lagrange(_earth, 1));
        var sun = _earth.GetDataBlob<OrbitDB>().Parent!;
        var sunAbs = sun.GetDataBlob<PositionDB>().AbsolutePosition;
        double earth = (_earth.GetDataBlob<PositionDB>().AbsolutePosition - sunAbs).Length();
        double l1 = (ship.GetDataBlob<PositionDB>().AbsolutePosition - sunAbs).Length();
        // About 1.5 million km sunward of the earth.
        Assert.That(earth - l1, Is.EqualTo(1.5e9).Within(0.1e9));
    }

    [Test]
    public void Spawn_AtJumpPoint_IsAtTheJumpPoint()
    {
        var jp = _sol.GetAllEntitiesWithDataBlob<JumpPointDB>().FirstOrDefault();
        Assert.That(jp, Is.Not.Null, "Sol has no jump point in this scenario.");
        var ship = Spawn(ShipPlacement.AtJumpPoint(jp!));
        var gap = (ship.GetDataBlob<PositionDB>().AbsolutePosition - jp!.GetDataBlob<PositionDB>().AbsolutePosition).Length();
        Assert.That(gap, Is.LessThan(1_000));
    }

    [Test]
    public void Spawn_ForAnotherFaction_IsOwnedByIt_AndWritesAnSmEvent()
    {
        var rival = Rival();
        var seen = new List<Event>();
        void OnEvent(Event e) => seen.Add(e);
        _game.Events.Subscribe(EventType.SpaceMasterAction, OnEvent);
        try
        {
            var ship = SpaceMasterShips.Spawn(_game, SmToken, _design, rival.Id, ShipPlacement.Circular(_earth, 800_000));
            Assert.That(ship, Is.Not.Null);
            Assert.That(ship!.FactionOwnerID, Is.EqualTo(rival.Id));
        }
        finally
        {
            _game.Events.Unsubscribe(EventType.SpaceMasterAction, OnEvent);
        }
        Assert.That(seen, Has.Count.EqualTo(1));
        Assert.That(seen[0].FactionId, Is.EqualTo(_game.GameMasterFaction.Id));
    }

    [Test]
    public void NonSpaceMasterTokens_AreRefused()
    {
        var player = new Player("Not the SM", "pw");
        var tokens = new[] { new AuthenticationToken(player, "pw"), new AuthenticationToken(_game.SpaceMaster, "wrong"), null! };
        var ship = Spawn(ShipPlacement.Circular(_earth, 800_000), "Victim");
        int shipsBefore = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Count;
        foreach (var token in tokens)
        {
            Assert.That(AccessControl.IsSpaceMaster(_game, token), Is.False);
            Assert.That(SpaceMasterShips.Spawn(_game, token, _design, _faction.Id, ShipPlacement.Circular(_earth, 800_000)), Is.Null);
            Assert.That(SpaceMasterShips.Edit(_game, token, ship, new ShipEdit { Name = "Hacked", OwnerFactionId = _game.GameMasterFaction.Id }), Is.False);
        }
        Assert.That(_sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Count, Is.EqualTo(shipsBefore));
        Assert.That(ship.GetDataBlob<NameDB>().GetName(_faction.Id), Is.EqualTo("Victim"));
        Assert.That(ship.FactionOwnerID, Is.EqualTo(_faction.Id));
    }

    [Test]
    public void Edit_SetsFuelCrewRepairOwnerNameAndOrbit()
    {
        var rival = Rival();
        var ship = Spawn(ShipPlacement.Circular(_earth, 800_000));
        var thrust = ship.GetDataBlob<NewtonThrustAbilityDB>();
        var cargo = ship.GetDataBlob<CargoStorageDB>();
        var fuel = _info.Data.CargoGoods.GetAny(thrust.FuelType)!;

        Assert.That(SpaceMasterShips.Edit(_game, SmToken, ship, new ShipEdit { FuelFraction = 1, ComponentHealth = 0.5f, CrewAboard = 0 }), Is.True);
        long full = cargo.GetUnitsStored(fuel, false);
        Assert.That(full, Is.GreaterThan(0));
        Assert.That(cargo.GetFreeVolume(fuel), Is.LessThan(fuel.VolumePerUnit));
        Assert.That(ship.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.All(c => c.HealthPercent == 0.5f));
        Assert.That(ship.GetDataBlob<ShipCrewDB>().Aboard, Is.EqualTo(0));

        Assert.That(SpaceMasterShips.Edit(_game, SmToken, ship, new ShipEdit
        {
            FuelFraction = 0.5,
            ComponentHealth = 1,
            CrewAboard = 3,
            OwnerFactionId = rival.Id,
            Name = "Renamed",
            MoveTo = ShipPlacement.Circular(_earth, 5_000_000, 45),
        }), Is.True);
        Assert.That(cargo.GetUnitsStored(fuel, false), Is.EqualTo(full / 2).Within(2));
        Assert.That(ship.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.All(c => c.HealthPercent == 1f));
        Assert.That(ship.GetDataBlob<ShipCrewDB>().Aboard, Is.EqualTo(3));
        Assert.That(ship.FactionOwnerID, Is.EqualTo(rival.Id));
        Assert.That(ship.GetDataBlob<NameDB>().GetName(rival.Id), Is.EqualTo("Renamed"));
        var orbit = ship.GetDataBlob<OrbitDB>();
        Assert.That(orbit.Periapsis, Is.EqualTo(EarthRadius(_earth) + 5_000_000).Within(1_000));
        Assert.That(orbit.Inclination * 180 / Math.PI, Is.EqualTo(45).Within(0.1));
    }

    [Test]
    public void Edit_SetsCargoAndFleet()
    {
        var ship = Spawn(ShipPlacement.Circular(_earth, 800_000));
        var cargo = ship.GetDataBlob<CargoStorageDB>();
        var good = _info.Data.CargoGoods.GetAll().Values.First(g => g.VolumePerUnit > 0 && cargo.Accepts(g) && cargo.GetFreeVolume(g) > 10 * g.VolumePerUnit);
        var fleet = Pulsar4X.Fleets.FleetFactory.Create(_sol, _faction.Id, "SM Fleet");

        Assert.That(SpaceMasterShips.Edit(_game, SmToken, ship, new ShipEdit
        {
            CargoUnits = new Dictionary<string, long> { [good.UniqueID] = 5 },
            FleetId = fleet.Id,
        }), Is.True);
        Assert.That(cargo.GetUnitsStored(good, false), Is.EqualTo(5));
        Assert.That(fleet.GetDataBlob<Pulsar4X.Fleets.FleetDB>().Children, Does.Contain(ship));

        Assert.That(SpaceMasterShips.Edit(_game, SmToken, ship, new ShipEdit { CargoUnits = new Dictionary<string, long> { [good.UniqueID] = 2 } }), Is.True);
        Assert.That(cargo.GetUnitsStored(good, false), Is.EqualTo(2));
    }

    [Test]
    public void Edit_SetVelocity_GivesTheNewOrbit()
    {
        var ship = Spawn(ShipPlacement.Circular(_earth, 800_000));
        double r = EarthRadius(_earth) + 800_000;
        double vCircular = Math.Sqrt(GeneralMath.StandardGravitationalParameter(_earth.GetDataBlob<MassVolumeDB>().MassDry) / r);
        Assert.That(SpaceMasterShips.Edit(_game, SmToken, ship, new ShipEdit
        {
            MoveTo = ShipPlacement.At(_earth, new Vector3(r, 0, 0), new Vector3(0, vCircular * 1.2, 0)),
        }), Is.True);
        var orbit = ship.GetDataBlob<OrbitDB>();
        Assert.That(orbit.Periapsis, Is.EqualTo(r).Within(1_000));
        Assert.That(orbit.Apoapsis, Is.GreaterThan(r * 1.5));
    }

    [Test]
    public void Spawn_AtMaximumTech_LeavesTheOwnersTechsAndDesignsAlone()
    {
        var levels = _info.Data.Techs.ToDictionary(t => t.Key, t => t.Value.Level);
        var locked = _info.Data.LockedTechs.Keys.ToHashSet();
        int components = _info.ComponentDesigns.Count, ships = _info.ShipDesigns.Count, goods = _info.Data.CargoGoods.GetAll().Count;
        var techDB = _faction.GetDataBlob<FactionTechDB>();
        int points = techDB.ResearchPoints;

        var smDesign = SpaceMasterShips.DesignAtTech(_game, _design, _faction.Id, SpawnTechPreset.Maximum);
        var ship = SpaceMasterShips.Spawn(_game, SmToken, smDesign, _faction.Id, ShipPlacement.Circular(_earth, 800_000));

        Assert.That(ship, Is.Not.Null);
        Assert.That(_info.Data.Techs.ToDictionary(t => t.Key, t => t.Value.Level), Is.EqualTo(levels));
        Assert.That(_info.Data.LockedTechs.Keys.ToHashSet(), Is.EquivalentTo(locked));
        Assert.That(_info.ComponentDesigns.Count, Is.EqualTo(components));
        Assert.That(_info.ShipDesigns.Count, Is.EqualTo(ships));
        Assert.That(_info.Data.CargoGoods.GetAll().Count, Is.EqualTo(goods));
        Assert.That(techDB.ResearchPoints, Is.EqualTo(points));
        Assert.That(smDesign.Components.Select(c => c.count), Is.EqualTo(_design.Components.Select(c => c.count)));
        Assert.That(smDesign.Components.Select(c => c.design.TemplateID), Is.EqualTo(_design.Components.Select(c => c.design.TemplateID)));
        Assert.That(ship!.FactionOwnerID, Is.EqualTo(_faction.Id));
    }

    [Test]
    public void DesignAtTech_PerTechOverride_ChangesTheBuiltParts()
    {
        // Every tech at 0 against every tech at its maximum: some part of the Starship is built differently.
        var zero = _info.Data.Techs.Values.Concat(_info.Data.LockedTechs.Values).ToDictionary(t => t.UniqueID, _ => 0);
        var low = SpaceMasterShips.DesignAtTech(_game, _design, _faction.Id, SpawnTechPreset.SameAsOwner, zero);
        var high = SpaceMasterShips.DesignAtTech(_game, _design, _faction.Id, SpawnTechPreset.Maximum);
        string Stats(ShipDesign d) => string.Join(";", d.Components.Select(c => c.design.MassPerUnit + "/" + string.Join(",", c.design.DisplayProperties.OrderBy(p => p.Key).Select(p => p.Value))));
        Assert.That(Stats(high), Is.Not.EqualTo(Stats(low)));
    }

    [Test]
    public void SpawnAndEdit_ThenTenDays_RunsWithoutFaults()
    {
        var a = Spawn(ShipPlacement.Orbit(_earth, 500_000, 3_000_000, 20), "A");
        var maxed = SpaceMasterShips.DesignAtTech(_game, _design, _faction.Id, SpawnTechPreset.Maximum);
        var b = SpaceMasterShips.Spawn(_game, SmToken, maxed, _faction.Id, ShipPlacement.Lagrange(_earth, 5), "B")!;
        var c = Spawn(ShipPlacement.Circular(_earth, 2_000_000, 0, retrograde: true), "C");
        Assert.That(SpaceMasterShips.Edit(_game, SmToken, a, new ShipEdit { FuelFraction = 0.25, ComponentHealth = 0.7f, Name = "A2" }), Is.True);
        Assert.That(SpaceMasterShips.Edit(_game, SmToken, c, new ShipEdit { OwnerFactionId = Rival().Id, MoveTo = ShipPlacement.Lagrange(_earth, 3) }), Is.True);
        Run(TimeSpan.FromDays(10), TimeSpan.FromDays(1));
        Assert.That(a.IsValid && b.IsValid && c.IsValid);
    }
}

static class SpaceMasterShipsTestBlobs
{
    public static T GetDataBlob<T>(this Entity entity) where T : BaseDataBlob
    {
        if (!entity.TryGetDataBlob<T>(out var db)) throw new KeyNotFoundException(typeof(T).Name);
        return db;
    }

    [Test]
    public static void GetPlayerForToken_RejectsInvalidPlayerToken_AndAcceptsValidTokens()
    {
        var game = new Game();
        var player = new Player("Alice", "secret");
        game.Players.Add(player);
        var validToken = new AuthenticationToken(player, "secret");
        var wrongPasswordToken = new AuthenticationToken(player, "wrong");
        var smToken = new AuthenticationToken(game.SpaceMaster);

        Assert.That(game.GetPlayerForToken(validToken), Is.SameAs(player));
        Assert.That(game.GetPlayerForToken(wrongPasswordToken), Is.Null, "invalid password must not authenticate a player");
        Assert.That(game.GetPlayerForToken(smToken), Is.SameAs(game.SpaceMaster));
    }
}
