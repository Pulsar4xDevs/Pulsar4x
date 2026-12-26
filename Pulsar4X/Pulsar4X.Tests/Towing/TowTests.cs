using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Tests.Salvage;
using Pulsar4X.Towing;

namespace Pulsar4X.Tests.Towing;

/// <summary>
/// Ship towing (docs/design/towing.md): a ship with a towing rig takes a ship, a station or a wreck in tow. The hull hangs off the
/// tug, its mass is on the tug, it takes no move orders, and let go (or its tug lost) it is left on the tug's path.
/// </summary>
[TestFixture]
public class TowTests : SalvageTestBase
{
    DateTime Now => _sol.StarSysDateTime;

    static double Total(Entity ship) => ship.Blob<MassVolumeDB>().MassTotal;
    static double DeltaV(Entity ship) => ship.Blob<NewtonThrustAbilityDB>().DeltaV;
    static double Fuel(Entity ship) => ship.Blob<NewtonThrustAbilityDB>().TotalFuel_kg;
    static double Apart(Entity a, Entity b) => (a.Blob<PositionDB>().AbsolutePosition - b.Blob<PositionDB>().AbsolutePosition).Length();
    static double Line(Entity tug, Entity towed) => Tow.LineLength_m + tug.Blob<MassVolumeDB>().RadiusInM + towed.Blob<MassVolumeDB>().RadiusInM;

    void AddFuel(Entity ship, double kg)
    {
        var fuel = _info.Data.CargoGoods.GetAny(ship.Blob<NewtonThrustAbilityDB>().FuelType)!;
        CargoTransferProcessor.AddRemoveCargoMass(ship, fuel, kg);
    }

    /// <summary>The stock Newton Tug beside the others, fuelled.</summary>
    Entity Tug(double xOffset = 100, double fuelKg = 200_000)
    {
        var tug = NewShip(_faction, "Tug", xOffset, _info.ShipDesigns["early-ship-design-newton-tug"]);
        AddFuel(tug, fuelKg);
        Assert.That(DeltaV(tug), Is.GreaterThan(0));
        return tug;
    }

    /// <summary>A bare hull: the Starship's parts with no engine.</summary>
    Entity Hulk(string name = "Hulk", bool station = false)
    {
        var parts = _design.Components.Where(c => !c.design.HasAttribute<NewtonionThrustAtb>()).ToList();
        var design = new ShipDesign(_info, name, parts, _design.Armor) { Station = station };
        return NewShip(_faction, name, 0, design);
    }

    (Entity tug, Entity towed) InTow(Entity? towed = null)
    {
        towed ??= Hulk();
        var tug = Tug();
        Assert.That(Tow.Attach(tug, towed, Now), Is.Null);
        return (tug, towed);
    }

    static void AssertFree(Entity tug, Entity towed)
    {
        Assert.That(towed.HasDataBlob<TowedDB>(), Is.False);
        Assert.That(towed.Blob<PositionDB>().Parent, Is.Not.EqualTo(tug));
        if (!tug.IsValid)
            return;
        Assert.That(tug.HasDataBlob<TowingDB>(), Is.False);
        Assert.That(tug.Blob<MassVolumeDB>().TowedMass, Is.Zero);
    }

    void AssertSameOrbit(Entity towed, KeplerElements tugs, Entity parent)
    {
        var orbit = towed.Blob<OrbitDB>();
        Assert.That(orbit.Parent, Is.EqualTo(parent));
        Assert.That(towed.Blob<PositionDB>().Parent, Is.EqualTo(parent));
        Assert.That(orbit.SemiMajorAxis, Is.EqualTo(tugs.SemiMajorAxis).Within(1).Percent);
        Assert.That(orbit.Eccentricity, Is.EqualTo(tugs.Eccentricity).Within(1e-3));
    }

    // ---- the part ----

    [Test]
    public void TheNewtonTug_CarriesARig_AndNeedsNoMoreCrewForIt()
    {
        var design = _info.ShipDesigns["early-ship-design-newton-tug"];
        var rig = design.Components.Single(c => c.design.HasAttribute<TowAtb>()).design;
        Assert.That(rig.GetAttribute<TowAtb>().MaxMass_kg, Is.EqualTo(5_000_000));
        Assert.That(rig.CrewReq, Is.Zero);
        Assert.That(_info.ComponentDesigns.ContainsKey(rig.UniqueID), "built like any part");
        Assert.That(_info.Data.ComponentTemplates.ContainsKey("towing-rig"), "and designed like one");
        Assert.That(design.IsValid);
        Assert.That(Tow.RatingOf(Tug()), Is.EqualTo(5_000_000));
    }

    // ---- taking in tow ----

    [TestCase("intact")]
    [TestCase("out of fuel")]
    [TestCase("disabled")]
    public void AShip_IsTakenInTow_WhateverStateItIsIn(string state)
    {
        var ship = NewShip(_faction, "Ajax");
        if (state != "out of fuel")
            AddFuel(ship, 50_000);
        if (state == "disabled")
            foreach (var engine in Parts(ship, d => d.HasAttribute<NewtonionThrustAtb>()))
                Damage(ship, engine, 0.05f);
        var target = ship.Blob<OrbitDB>().GetElements();
        double mass = Tow.MassOf(ship);

        var tug = Tug();
        double alone = Total(tug);
        Assert.That(Tow.Attach(tug, ship, Now), Is.Null);

        Assert.That(Tow.TowedBy(tug), Is.EqualTo(ship));
        Assert.That(Tow.TugOf(ship), Is.EqualTo(tug));
        Assert.That(Total(tug), Is.EqualTo(alone + mass).Within(1));
        Assert.That(ship.HasDataBlob<OrbitDB>(), Is.False);
        Assert.That(tug.Blob<OrbitDB>().SemiMajorAxis, Is.EqualTo(target.SemiMajorAxis).Within(1), "the tug came to it");
        Assert.That(Apart(tug, ship), Is.EqualTo(Line(tug, ship)).Within(0.1));
    }

    [Test]
    public void AHeavyStation_IsTowed_ByARigThatHoldsIt()
    {
        var station = Hulk("Outpost", station: true);
        Assert.That(Stations.IsStation(station));
        AddHold(station, 2000);
        CargoTransferProcessor.AddRemoveCargoMass(station, _info.Data.CargoGoods.GetAny("structural-steel")!, 1_500_000);
        var before = station.Blob<PositionDB>().AbsolutePosition;
        var small = Tug();
        foreach (var rig in Parts(small, d => d.HasAttribute<TowAtb>()))
            small.RemoveComponent(rig);
        Assert.That(Tow.Attach(small, station, Now), Is.EqualTo(Tow.NoRig));
        small.AddComponent(new ComponentInstance(DesignFrom(_faction, "towing-rig", "Small rig", d => d.ComponentDesignProperties["Tow Rating"].SetValueFromInput(100))));
        Assert.That(Tow.MassOf(station), Is.GreaterThan(1_500_000));
        Assert.That(Tow.Attach(small, station, Now), Does.StartWith("It is too heavy"));

        var tug = Tug();
        Assert.That(Tow.Attach(tug, station, Now), Is.Null);
        Assert.That((station.Blob<PositionDB>().AbsolutePosition - before).Length(), Is.LessThan(1000), "it was not moved to the tug");
        Assert.That(Total(tug), Is.GreaterThan(Tow.MassOf(station)));

        // It goes where the tug takes it.
        double r = tug.Blob<OrbitDB>().SemiMajorAxis;
        Assert.That(_game.OrderHandler.HandleOrder(ChangeOrbitalAltitudeAction.CreateCommand(tug, r * 1.05)), Is.True);
        Run(TimeSpan.FromHours(12), TimeSpan.FromHours(1));
        Assert.That(tug.Blob<OrbitDB>().SemiMajorAxis, Is.EqualTo(r * 1.05).Within(0.5).Percent);
        Tow.Release(tug, Now);
        AssertFree(tug, station);
        AssertSameOrbit(station, tug.Blob<OrbitDB>().GetElements(), _earth);
    }

    [Test]
    public void WhatCannotBeTowed_IsRefused()
    {
        var hulk = Hulk();
        var tug = Tug();
        Assert.That(Tow.Refusal(tug, tug), Is.EqualTo(Tow.Self));
        Assert.That(Tow.Refusal(tug, NewShip(Rival(), "Raider")), Is.EqualTo(Tow.NotTowable));
        Assert.That(Tow.Refusal(tug, _earth), Is.EqualTo(Tow.NotTowable));
        Assert.That(Tow.Refusal(hulk, tug), Is.EqualTo(Tow.NoRig));

        Assert.That(Tow.Attach(tug, hulk, Now), Is.Null);
        var second = Tug();
        Assert.That(Tow.Refusal(tug, second), Is.EqualTo(Tow.AlreadyTowing));
        Assert.That(Tow.Refusal(second, tug), Is.EqualTo(Tow.TargetTows));
        Assert.That(Tow.Refusal(second, hulk), Does.Contain("already in tow behind Tug"));

        var far = Tug(20_000_000);
        Assert.That(Tow.Attach(far, Hulk("Other"), Now), Is.EqualTo(Tow.NotAlongside));
    }

    // ---- mass ----

    [Test]
    public void TheTugsDeltaV_AndTheFuelABurnTakes_AreForBothHulls()
    {
        var alone = Tug();
        var (tug, hulk) = InTow();
        double mass = Total(tug), ve = tug.Blob<NewtonThrustAbilityDB>().ExhaustVelocity;
        Assert.That(mass, Is.EqualTo(Total(alone) + Tow.MassOf(hulk)).Within(1));
        Assert.That(DeltaV(tug), Is.EqualTo(ve * Math.Log(mass / (mass - Fuel(tug)))).Within(0.01).Percent);
        Assert.That(DeltaV(tug), Is.LessThan(DeltaV(alone)));

        // The planner's numbers, and the burn itself.
        var plan = MoveCostShip.FromEntity(tug);
        Assert.That(plan.MassTotal_kg, Is.EqualTo(mass).Within(1));
        Assert.That(plan.CargoMass_kg, Is.EqualTo(MoveCostShip.FromEntity(alone).CargoMass_kg).Within(1), "the tow is not cargo");
        double r = tug.Blob<OrbitDB>().SemiMajorAxis;
        double fuelTug = Fuel(tug), fuelAlone = Fuel(alone);
        foreach (var ship in new[] { tug, alone })
            Assert.That(_game.OrderHandler.HandleOrder(ChangeOrbitalAltitudeAction.CreateCommand(ship, r * 1.05)), Is.True);
        Run(TimeSpan.FromHours(12), TimeSpan.FromHours(1));
        double burnedTug = fuelTug - Fuel(tug), burnedAlone = fuelAlone - Fuel(alone);
        Assert.That(burnedAlone, Is.GreaterThan(0));
        Assert.That(burnedTug / burnedAlone, Is.EqualTo(mass / Total(alone)).Within(5).Percent, "the same Δv for the combined mass");

        // Let go, the tug is itself again.
        Tow.Release(tug, Now);
        Assert.That(Total(tug), Is.EqualTo(mass - Tow.MassOf(hulk) - burnedTug).Within(1));
        Assert.That(DeltaV(tug), Is.EqualTo(ve * Math.Log(Total(tug) / (Total(tug) - Fuel(tug)))).Within(0.01).Percent);
    }

    [Test]
    public void TheTugsMass_FollowsWhatItsTowLoads_AndTheTowPartsWhenTheRigIsLost()
    {
        var ship = NewShip(_faction, "Ajax");
        var (tug, _) = InTow(ship);
        double before = tug.Blob<MassVolumeDB>().TowedMass;
        AddFuel(ship, 30_000);
        Run(TimeSpan.FromHours(2), TimeSpan.FromMinutes(30));
        Assert.That(tug.Blob<MassVolumeDB>().TowedMass, Is.EqualTo(before + 30_000).Within(50));
        Assert.That(SalvageOps.InRange(tug, ship, 100), "they can move cargo and fuel between them");

        Destroy(tug, Parts(tug, d => d.HasAttribute<TowAtb>()).Single());
        Run(TimeSpan.FromHours(2), TimeSpan.FromMinutes(30));
        AssertFree(tug, ship);
        AssertSameOrbit(ship, tug.Blob<OrbitDB>().GetElements(), _earth);
    }

    // ---- moving together ----

    [Test]
    public void TheTowedHull_FollowsThroughBurnsAndOrbits_AndIsLeftOnTheTugsOrbit()
    {
        var (tug, hulk) = InTow();
        double r = tug.Blob<OrbitDB>().SemiMajorAxis;
        Assert.That(_game.OrderHandler.HandleOrder(ChangeOrbitalAltitudeAction.CreateCommand(tug, r * 1.2)), Is.True);
        double most = 0;
        for (int i = 0; i < 48; i++)
        {
            Run(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30));
            Assert.That(Apart(tug, hulk), Is.EqualTo(Line(tug, hulk)).Within(0.1));
            var ahead = Now.AddHours(1);
            Assert.That((MoveMath.GetAbsoluteFuturePosition(tug, ahead) - MoveMath.GetAbsoluteFuturePosition(hulk, ahead)).Length(), Is.EqualTo(Line(tug, hulk)).Within(1));
            Assert.That((MoveMath.GetAbsoluteState(tug).velocity - MoveMath.GetAbsoluteState(hulk).velocity).Length(), Is.LessThan(1e-3));
            most = Math.Max(most, hulk.Blob<PositionDB>().AbsolutePosition.Length());
        }
        Assert.That(tug.Blob<OrbitDB>().SemiMajorAxis, Is.EqualTo(r * 1.2).Within(1).Percent);

        Tow.Release(hulk, Now);
        AssertFree(tug, hulk);
        AssertSameOrbit(hulk, tug.Blob<OrbitDB>().GetElements(), _earth);
        Run(TimeSpan.FromHours(6), TimeSpan.FromHours(1));
        Assert.That(Apart(tug, hulk), Is.LessThan(5000), "they drift together on the same orbit");
    }

    [Test]
    public void LetGoInTheMiddleOfABurn_ItKeepsTheVelocityItHad()
    {
        var (tug, hulk) = InTow();
        var orbit = tug.Blob<OrbitDB>();
        double r = orbit.SemiMajorAxis;
        var start = orbit.GetElements();
        var state = OrbitMath.GetStateVectors(orbit, Now);
        double sgp = GeneralMath.StandardGravitationalParameter(Total(tug) + _earth.Blob<MassVolumeDB>().MassTotal);
        var end = OrbitMath.KeplerFromPositionAndVelocity(sgp, state.pos, state.Velocity * 1.05, Now);
        tug.SetDataBlob(new NewtonSimpleMoveDB(_earth, start, end, Now));
        NewtonSimpleProcessor.ProcessEntity(tug, Now.AddSeconds(5));
        Assert.That(tug.HasDataBlob<NewtonSimpleMoveDB>(), "still burning");
        var path = tug.Blob<NewtonSimpleMoveDB>().CurrentTrajectory;
        Assert.That(path.SemiMajorAxis, Is.GreaterThan(r));

        Tow.Release(tug, Now);

        AssertFree(tug, hulk);
        AssertSameOrbit(hulk, path, _earth);
    }

    // ---- orders ----

    [Test]
    public void AHullInTow_TakesNoMoveOrders_AndItsOldOnesAreDropped()
    {
        var ship = NewShip(_faction, "Ajax");
        AddFuel(ship, 100_000);
        double r = ship.Blob<OrbitDB>().SemiMajorAxis;
        Assert.That(_game.OrderHandler.HandleOrder(ChangeOrbitalAltitudeAction.CreateCommand(ship, r * 1.1, Now.AddDays(1))), Is.True);
        var (tug, _) = InTow(ship);
        Assert.That(ship.Blob<ActionQueueDB>().ActionList.Any(a => Stations.IsMovement(a)), Is.False);

        Assert.That(_game.OrderHandler.HandleOrder(ChangeOrbitalAltitudeAction.CreateCommand(ship, r * 1.1)), Is.False);
        Assert.That(MovePlanner.CanMove(ship, out var reason), Is.False);
        Assert.That(reason, Is.EqualTo("in tow behind Tug"));
        var luna = Pulsar4X.Names.NameLookup.GetFirstEntityWithName(_sol, "Luna");
        foreach (GameCommand order in new GameCommand[] { new MoveToBodyCommand(ship.Id, luna.Id), new ChangeAltitudeCommand(ship.Id, r * 1.1), new NewtonThrustCommand(ship.Id, Now.AddHours(1), new Vec3(10, 0, 0)) })
            Assert.That(new CommandTranslator(_game).Translate(_faction, ship, order).RejectionReason, Does.StartWith("In tow behind Tug"), order.GetType().Name);

        Tow.Release(tug, Now);
        Assert.That(_game.OrderHandler.HandleOrder(ChangeOrbitalAltitudeAction.CreateCommand(ship, r * 1.1)), Is.True, "free to move again");
    }

    [Test]
    public void ATowOrder_FliesAlongside_TakesItInTow_AndAQueuedReleaseLetsGo()
    {
        var hulk = Hulk();
        double r = hulk.Blob<OrbitDB>().SemiMajorAxis;
        var tug = Tug(-r * 0.1);
        var translator = new CommandTranslator(_game);
        var projector = new GameProjector(_game);
        Assert.That(translator.Translate(_faction, hulk, new TowShipCommand(hulk.Id, tug.Id)).RejectionReason, Is.EqualTo(Tow.NoRig));

        var result = translator.Translate(_faction, tug, new TowShipCommand(tug.Id, hulk.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(tug.HasDataBlob<TowingDB>(), Is.False, "it has to get there first");
        for (int day = 0; day < 30 && !tug.HasDataBlob<TowingDB>(); day++)
            Run(TimeSpan.FromDays(1), TimeSpan.FromHours(4));
        var queue = tug.Blob<ActionQueueDB>().ActionList;
        Assert.That(Tow.TowedBy(tug), Is.EqualTo(hulk), string.Join("; ", queue.Select(a => $"{a.Name} {a.Status} {a.DetailText}")));
        Assert.That(hulk.Blob<PositionDB>().Parent, Is.EqualTo(tug));

        var towing = projector.ProjectEntity(tug, _faction.Id).GetView<TowView>()!;
        var towed = projector.ProjectEntity(hulk, _faction.Id).GetView<TowView>()!;
        Assert.That(towing.TowingEntityId, Is.EqualTo(hulk.Id));
        Assert.That(towing.TowedByEntityId, Is.Null);
        Assert.That(towing.RatingKg, Is.EqualTo(5_000_000));
        Assert.That(towed.TowedByEntityId, Is.EqualTo(tug.Id));
        Assert.That(towed.TowedMassKg, Is.EqualTo(Tow.MassOf(hulk)));
        Assert.That(projector.ProjectEntity(tug, _faction.Id).GetView<MassVolumeView>()!.TowedMassKg, Is.EqualTo(Tow.MassOf(hulk)));

        // Tow it higher, then let go.
        Assert.That(translator.Translate(_faction, tug, new ChangeAltitudeCommand(tug.Id, r * 1.1)).Accepted, Is.True);
        Assert.That(translator.Translate(_faction, tug, new ReleaseTowCommand(tug.Id) { AfterOrders = true }).Accepted, Is.True);
        Assert.That(Tow.TowedBy(tug), Is.EqualTo(hulk));
        Run(TimeSpan.FromDays(2), TimeSpan.FromHours(4));
        AssertFree(tug, hulk);
        Assert.That(hulk.Blob<OrbitDB>().SemiMajorAxis, Is.EqualTo(r * 1.1).Within(1).Percent);
        Assert.That(translator.Translate(_faction, tug, new ReleaseTowCommand(tug.Id)).RejectionReason, Is.EqualTo(Tow.NothingInTow));
        Assert.That(projector.ProjectEntity(hulk, _faction.Id).GetView<TowView>(), Is.Null);
    }

    // ---- losing one end ----

    [Test]
    public void TheTugWrecked_LeavesTheTowedHullOnItsOrbit()
    {
        var (tug, hulk) = InTow();
        var orbit = tug.Blob<OrbitDB>().GetElements();
        Assert.That(Destroy(tug, Bridges(tug)).ShipDestroyed, Is.True);
        AssertFree(tug, hulk);
        AssertSameOrbit(hulk, orbit, _earth);
        Run(TimeSpan.FromHours(3), TimeSpan.FromHours(1));
        Assert.That((hulk.Blob<PositionDB>().AbsolutePosition - _earth.Blob<PositionDB>().AbsolutePosition).Length(), Is.EqualTo(orbit.SemiMajorAxis).Within(1).Percent);
        Assert.That(MovePlanner.CanMove(hulk, out var why), Is.False);
        Assert.That(why, Does.Not.Contain("tow"));
    }

    [Test]
    public void TheTugRemoved_OrTheTowedHullWrecked_FreesTheOther()
    {
        var (tug, hulk) = InTow();
        var orbit = tug.Blob<OrbitDB>().GetElements();
        tug.Destroy();
        AssertFree(tug, hulk);
        AssertSameOrbit(hulk, orbit, _earth);

        var ship = NewShip(_faction, "Ajax");
        var (second, _) = InTow(ship);
        double mass = Total(second), towed = Tow.MassOf(ship);
        var wreck = WreckByBridge(ship);
        Assert.That(second.HasDataBlob<TowingDB>(), Is.False);
        Assert.That(Total(second), Is.EqualTo(mass - towed).Within(1));
        Assert.That(wreck.Blob<OrbitDB>().Parent, Is.EqualTo(_earth), "the wreck is round Earth, not round the tug");
    }

    [Test]
    public void AWreck_IsTowed_AndClaimedFromTheTow()
    {
        var wreck = WreckByBridge(NewShip(_faction, "Ajax"));
        var (tug, _) = InTow(wreck);
        Run(TimeSpan.FromHours(6), TimeSpan.FromHours(1));
        Assert.That(Apart(tug, wreck), Is.EqualTo(Line(tug, wreck)).Within(0.1));
        Assert.That(new GameProjector(_game).ProjectEntity(wreck, _faction.Id).GetView<TowView>()!.TowedByEntityId, Is.EqualTo(tug.Id));

        var claimer = NewShip(_faction, "Claimer", 100);
        claimer.AddComponent(new ComponentInstance(_shuttlebay));
        claimer.Blob<ShipCrewDB>().Aboard = 50;
        Assert.That(SalvageOps.ClaimRefusal(claimer, wreck), Is.Null);
        var prize = SalvageOps.Claim(claimer, wreck)!;
        Assert.That(prize.Blob<OrbitDB>().Parent, Is.EqualTo(_earth));
        Assert.That(tug.HasDataBlob<TowingDB>(), Is.False);
    }

    // ---- warp and jumps ----

    /// <summary>A Starship that warps (the alien core's drive and plant) and has a rig.</summary>
    Entity WarpTug()
    {
        var rock = DoomAsteroidBeltSightingTests.SolStartRock(_sol, _earth, 10);
        DoomAsteroidScan.Scan(rock, _faction.Id, Now);
        var site = Artefacts.FoundSite(rock, _faction.Id)!;
        var parts = _design.Components.ToList();
        foreach (var id in new[] { "alcubierre-warp-drive", DoomAsteroidScan.CorePowerPlant })
        {
            var part = site.Parts.Single(p => p.TemplateID == id);
            ReverseEngineering.Learn(_info, part);
            parts.Add((part, id == DoomAsteroidScan.CorePowerPlant ? 2 : 1));
        }
        parts.Add((_info.ComponentDesigns["default-design-battery-2t"], 2));
        parts.Add((_info.ComponentDesigns["default-design-towing-rig-5000"], 1));
        var tug = NewShip(_faction, "Warp Tug", 100, new ShipDesign(_info, "Warp Tug", parts, _design.Armor));
        AddFuel(tug, 300_000);
        tug.Blob<ShipCrewDB>().Aboard = ShipCrew.SplitOf(tug).Required;
        Run(TimeSpan.FromDays(1), TimeSpan.FromHours(6)); // charge
        return tug;
    }

    void WarpToMars(Entity tug)
    {
        var mars = Pulsar4X.Names.NameLookup.GetFirstEntityWithName(_sol, "Mars");
        foreach (var action in MovePlanner.BuildWarpAndCircularise(tug, mars, Now))
            Assert.That(_game.OrderHandler.HandleOrder(action), Is.True, action.Name);
    }

    [Test]
    public void InWarp_TheTugIsSlower_TheHullFollows_AndIsLeftInOrbitIfTheTugIsLost()
    {
        var tug = WarpTug();
        var hulk = Hulk();
        var target = tug.Blob<OrbitDB>().GetElements();
        hulk.SetDataBlob(OrbitDB.FromKeplerElements(_earth, Tow.MassOf(hulk), target, Now));
        OrbitProcessor.ProcessEntity(hulk, Now);
        double alone = tug.Blob<WarpAbilityDB>().MaxSpeed, dry = tug.Blob<MassVolumeDB>().MassDry;
        Assert.That(Tow.Attach(tug, hulk, Now), Is.Null);
        double towing = tug.Blob<WarpAbilityDB>().MaxSpeed;
        TestContext.Out.WriteLine($"warp {alone / 1000:0} km/s alone, {towing / 1000:0} km/s with {Tow.MassOf(hulk) / 1000:0} t in tow behind {dry / 1000:0} t");
        Assert.That(towing, Is.LessThan(alone));

        WarpToMars(tug);
        for (int i = 0; i < 48 && tug.Blob<PositionDB>().MoveType != PositionDB.MoveTypes.Warp; i++)
            Run(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30));
        Run(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(10));
        Assert.That(tug.Blob<PositionDB>().MoveType, Is.EqualTo(PositionDB.MoveTypes.Warp), string.Join("; ", tug.Blob<ActionQueueDB>().ActionList.Select(a => $"{a.Name} {a.Status} {a.DetailText}")));
        Assert.That(Apart(tug, hulk), Is.EqualTo(Line(tug, hulk)).Within(1));
        Assert.That(new CommandTranslator(_game).Translate(_faction, tug, new ReleaseTowCommand(tug.Id)).RejectionReason, Is.EqualTo(Tow.InWarp));

        var here = tug.Blob<PositionDB>().AbsolutePosition;
        tug.Destroy();
        AssertFree(tug, hulk);
        Assert.That(hulk.HasDataBlob<OrbitDB>(), "on an orbit of its own");
        Assert.That((hulk.Blob<PositionDB>().AbsolutePosition - here).Length(), Is.LessThan(1e7));
        Run(TimeSpan.FromHours(6), TimeSpan.FromHours(1));
        Assert.That(double.IsFinite(hulk.Blob<PositionDB>().AbsolutePosition.Length()));
    }

    [Test]
    public void AWarpWithATow_ArrivesWithIt()
    {
        var tug = WarpTug();
        var hulk = Hulk();
        hulk.SetDataBlob(OrbitDB.FromKeplerElements(_earth, Tow.MassOf(hulk), tug.Blob<OrbitDB>().GetElements(), Now));
        OrbitProcessor.ProcessEntity(hulk, Now);
        Assert.That(Tow.Attach(tug, hulk, Now), Is.Null);
        WarpToMars(tug);
        for (int day = 0; day < 60 && (tug.HasDataBlob<WarpMovingDB>() || tug.Blob<PositionDB>().Parent == _earth); day++)
            Run(TimeSpan.FromDays(1), TimeSpan.FromHours(12));
        Assert.That(tug.HasDataBlob<OrbitDB>(), "out of warp and on an orbit");
        Assert.That(tug.Blob<PositionDB>().Parent, Is.Not.EqualTo(_earth));
        Assert.That(Apart(tug, hulk), Is.EqualTo(Line(tug, hulk)).Within(1));
        Tow.Release(tug, Now);
        AssertSameOrbit(hulk, tug.Blob<OrbitDB>().GetElements(), tug.Blob<PositionDB>().Parent!);
    }

    [Test]
    public void AShipWithATow_DoesNotJump()
    {
        var (tug, hulk) = InTow();
        tug.SetDataBlob(new JumpDriveAbilityDB { MaxJumpMass_kg = 1e12, EnergyPerTonne_kJ = 0 });
        Assert.That(JumpDrive.Refusal(tug, out var reason), Is.EqualTo(JumpRefusalReason.Towing));
        Assert.That(reason, Is.EqualTo(Tow.CannotJump));
        Tow.Release(tug, Now);
        Assert.That(JumpDrive.Refusal(tug, out _), Is.EqualTo(JumpRefusalReason.None));
    }

    // ---- the client ----

    sealed class StubSystem(DateTime now, IReadOnlyCollection<EntitySnapshot> entities) : IClientSystem
    {
        public string SystemId => "system-sol";
        public string Name => "Sol";
        public DateTime DateTime => now;
        public IReadOnlyCollection<EntitySnapshot> Entities => entities;
        public EntitySnapshot? GetEntity(int entityId) => entities.FirstOrDefault(e => e.Id == entityId);
        public int Version => 0;
    }

    StubSystem Seen(params Entity[] ships)
    {
        var projector = new GameProjector(_game);
        return new StubSystem(Now, ships.Append(_earth).Append(_earth.Blob<PositionDB>().Parent!).Select(e => projector.ProjectEntity(e, _faction.Id)).ToList());
    }

    [Test]
    public void OnTheMap_ATowedHullStaysWithItsTug_BetweenSnapshots()
    {
        var (tug, hulk) = InTow();
        var system = Seen(tug, hulk);
        var tugSeen = system.GetEntity(tug.Id)!;
        var hulkSeen = system.GetEntity(hulk.Id)!;
        foreach (double hours in new[] { 0.0, 0.5, 3 })
        {
            var at = Now.AddHours(hours);
            Assert.That((tugSeen.AbsolutePositionM(system, at) - hulkSeen.AbsolutePositionM(system, at)).Length(), Is.EqualTo(Line(tug, hulk)).Within(1));
            var (tugState, hulkState) = (tugSeen.GetAbsoluteState(system, at), hulkSeen.GetAbsoluteState(system, at));
            Assert.That((tugState.pos - hulkState.pos).Length(), Is.EqualTo(Line(tug, hulk)).Within(1));
            Assert.That(hulkState.vel, Is.EqualTo(tugState.vel));
        }
    }

    [Test]
    public void TheCard_SaysWhatIsInTow_AndOffersTheTugsThatAreFree()
    {
        var hulk = Hulk();
        var other = Hulk("Other");
        var tug = Tug();
        EntitySnapshot Of(IClientSystem system, Entity e) => system.GetEntity(e.Id)!;

        var before = Seen(tug, hulk, other);
        Assert.That(TowUi.Status(Of(before, tug).GetView<TowView>()), Is.EqualTo("Rig free: holds " + Stringify.Mass(5_000_000)));
        Assert.That(TowUi.Status(Of(before, hulk).GetView<TowView>()), Is.Null);
        Assert.That(TowUi.Tugs(before, Of(before, hulk)).Select(t => t.Id), Is.EqualTo(new[] { tug.Id }));
        Assert.That(TowUi.Tugs(before, Of(before, tug)), Is.Empty, "it does not tow itself");
        Assert.That(TowUi.IsTowable(Of(before, _earth)), Is.False);

        Assert.That(Tow.Attach(tug, hulk, Now), Is.Null);
        var after = Seen(tug, hulk, other);
        Assert.That(TowUi.Status(Of(after, tug).GetView<TowView>()), Is.EqualTo("Towing Hulk, " + Stringify.Mass(Tow.MassOf(hulk))));
        Assert.That(TowUi.Status(Of(after, hulk).GetView<TowView>()), Is.EqualTo("In tow behind Tug"));
        Assert.That(TowUi.IsTowable(Of(after, hulk)), Is.False);
        Assert.That(TowUi.Tugs(after, Of(after, other)), Is.Empty, "its rig is taken");
    }

    // ---- saves ----

    [Test]
    public void ATow_AndAnUnfinishedTowOrder_SurviveASave()
    {
        var (tug, hulk) = InTow();
        var other = Hulk("Other");
        var coming = Tug(-other.Blob<OrbitDB>().SemiMajorAxis * 0.1);
        Assert.That(_game.OrderHandler.HandleOrder(TowShipAction.Create(coming, other)), Is.True);

        var loaded = Game.Load(Game.Save(_game));
        var sol = loaded.Systems.Single(s => s.ID == "system-sol");
        loaded.Settings.EnforceSingleThread = true;
        Assert.That(sol.TryGetEntityById(tug.Id, out var tug2) & sol.TryGetEntityById(hulk.Id, out var hulk2) & sol.TryGetEntityById(coming.Id, out var coming2), Is.True);
        Assert.That(Tow.TowedBy(tug2), Is.EqualTo(hulk2));
        Assert.That(tug2.Blob<MassVolumeDB>().TowedMass, Is.EqualTo(tug.Blob<MassVolumeDB>().TowedMass));
        Assert.That(Total(tug2), Is.EqualTo(Total(tug)).Within(1));
        Assert.That(Apart(tug2, hulk2), Is.EqualTo(Line(tug2, hulk2)).Within(0.1));
        for (int day = 0; day < 30 && !coming2.HasDataBlob<TowingDB>(); day++)
        {
            loaded.TimePulse.TimeStep(loaded.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(1));
            loaded.TimePulse.WaitUntilStopped();
        }
        Assert.That(coming2.HasDataBlob<TowingDB>(), string.Join("; ", coming2.Blob<ActionQueueDB>().ActionList.Select(a => $"{a.Name} {a.Status} {a.DetailText}")));
    }
}
