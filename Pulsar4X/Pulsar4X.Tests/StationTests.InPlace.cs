using System;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Energy;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Stations, slice 3 (docs/plans/stations.md): a station with a Construction Bay builds parts onto itself, trades with the colony below
/// by itself on that colony's launch fuel, and carries a Flag Bridge as a fleet's headquarters.
/// </summary>
public partial class StationTests
{
    const string Steel = "structural-steel";

    CommandResult Send(Entity target, GameCommand command) => new CommandTranslator(_game).Translate(_player, target, command);
    T View<T>(Entity entity) where T : class, IComponentView => new GameProjector(_game).ProjectEntity(entity, _player.Id).GetView<T>()!;

    /// <summary>The core with a Construction Bay, and room in its hold.</summary>
    Entity Builder() => Deployed(Saved("Builder", Core().Append((Design("ship-construction", ("Size", 5)), 1)).ToArray()));

    CommandResult BuildOn(Entity station, ComponentDesign part, int? componentId = null)
        => Send(station, new AddToConstructionQueueCommand(station.Id, part.UniqueID, componentId));

    static long Aboard(Entity place, ICargoable item) => place.Blob<CargoStorageDB>().GetUnitsStoredByDesign(item, false);
    void Stock(Entity place, string id, long units) => Assert.That(place.Blob<CargoStorageDB>().AddCargoByUnit(Good(id), units), Is.EqualTo(units), id);

    void StockFor(Entity station, ComponentDesign part)
    {
        foreach (var (id, units) in Stations.InPlaceJob(_info, part, null).ResourcesRemaining)
            Stock(station, id, units);
    }

    static void Work(Entity station, int days = 400)
    {
        for (int day = 0; day < days && station.Blob<LocalConstructionDB>().BuildQueue.Count > 0; day++)
            new LocalConstructionProcessor().ProcessEntity(station, 86400);
    }

    /// <summary>The station is what its design says: parts, slots, dry mass, volume.</summary>
    static void AssertMatchesDesign(Entity station)
    {
        var design = station.Blob<ShipInfoDB>().Design;
        var parts = station.Blob<ComponentInstancesDB>();
        foreach (var (part, count) in design.Components)
            Assert.That(parts.AllComponents.Values.Count(c => c.Design.UniqueID == part.UniqueID), Is.EqualTo(count), part.Name);
        Assert.That(parts.AllComponents.Values.Select(c => c.SlotId), Is.Unique);
        Assert.That(parts.AllComponents.Values.Select(c => c.SlotId), Is.EquivalentTo(design.Layout!.Slots.Select(s => s.SlotId)));
        Assert.That(station.Blob<MassVolumeDB>().MassDry, Is.EqualTo(design.MassPerUnit).Within(1));
        Assert.That(station.Blob<MassVolumeDB>().MassTotal,
            Is.EqualTo(design.MassPerUnit + station.Blob<CargoStorageDB>().TotalStoredMass).Within(1));
    }

    // ---- building onto itself ----

    [TestCase("general-cargo-hold", true)]
    [TestCase("steam-turbine-reactor", true)]
    [TestCase("battery-bank", true)]
    [TestCase("crew-quarters", true)]
    [TestCase("cargo-Shuttlebay", true)]
    [TestCase("ship-construction", true)]
    [TestCase("flag-bridge", true)]
    [TestCase("zero-g-module", true)]
    [TestCase("orbital-drydock", true)]
    [TestCase("electronics-fab", true)]
    [TestCase("dedicated-mine", false)]
    [TestCase("farm-site", false)]
    [TestCase("hydroponics", false)]
    [TestCase("factory-site", false)]
    [TestCase("shipyard", false)]
    [TestCase("spaceport", false)]
    [TestCase("munitions-plant", false)]
    [TestCase("construction-yard", false)]
    [TestCase("conventional-engine", false)]
    public void AStation_BuildsOntoItself_OnlyWhatAStationCarries(string templateId, bool allowed)
    {
        var station = Builder();
        var part = Design(templateId);
        ResearchProcessor.RegisterConstructableDesign(_info, part);
        var result = BuildOn(station, part);
        Assert.That(result.Accepted, Is.EqualTo(allowed), result.RejectionReason);
        Assert.That(View<ConstructionView>(station).OwnDesigns.Any(d => d.DesignId == part.UniqueID), Is.EqualTo(allowed));
    }

    [Test]
    public void OnlyAStationWithAConstructionBay_BuildsOntoItself()
    {
        Assert.That(BuildOn(Deployed(Saved("Core", Core())), _battery).Accepted, Is.False);
    }

    [Test]
    public void APartFromTheHold_IsMounted_OnSteelForHalfItsMass()
    {
        var station = Builder();
        var design = station.Blob<ShipInfoDB>().Design;
        double power = station.Blob<EnergyGenAbilityDB>().EnergyStoreMax.Values.Sum();
        var spare = new ComponentInstance(_battery);
        Assert.That(station.Blob<CargoStorageDB>().AddCargoByUnit(spare, 1), Is.EqualTo(1));
        Assert.That(View<ConstructionView>(station).OwnParts.Single().ComponentId, Is.EqualTo(spare.ID));
        var queued = BuildOn(station, _battery, spare.ID);
        Assert.That(queued.Accepted, queued.RejectionReason);

        Work(station, 5);
        Assert.That(station.Blob<LocalConstructionDB>().BuildQueue, Has.Count.EqualTo(1), "no steel");
        Assert.That(View<ConstructionView>(station).BuildQueue.Single().WaitReason, Does.StartWith("Needs "));

        long steel = Stations.StructureUnits(_info, _battery);
        Assert.That(steel * Good(Steel).MassPerUnit, Is.GreaterThanOrEqualTo(_battery.MassPerUnit / 2));
        Stock(station, Steel, steel);
        Work(station);

        Assert.That(station.Blob<LocalConstructionDB>().BuildQueue, Is.Empty);
        Assert.That(Aboard(station, Good(Steel)), Is.EqualTo(0));
        Assert.That(Aboard(station, _battery), Is.EqualTo(0));
        var grown = station.Blob<ShipInfoDB>().Design;
        Assert.That(grown.Components.Single(c => c.design == _battery).count, Is.EqualTo(2));
        Assert.That(design.Components.Single(c => c.design == _battery).count, Is.EqualTo(1), "the design it was built from is as it was");
        Assert.That(_info.ShipDesigns.Values, Does.Not.Contain(grown), "its own, not one to build");
        Assert.That(station.Blob<EnergyGenAbilityDB>().EnergyStoreMax.Values.Sum(), Is.GreaterThan(1.9 * power), "a second bank");
        AssertMatchesDesign(station);
    }

    [Test]
    public void PartsMadeInPlace_WorkAtOnce_AndSurviveASave()
    {
        var station = Builder();
        var fab = Design("electronics-fab", ("Size", 200));
        double hold = station.Blob<CargoStorageDB>().TypeStores["general-storage"].MaxVolume;
        int berths = ShipCrew.SplitOf(station).Berths;
        foreach (var part in new[] { _hold, _quarters, fab })
        {
            ResearchProcessor.RegisterConstructableDesign(_info, part);
            StockFor(station, part);
            var queued = BuildOn(station, part);
            Assert.That(queued.Accepted, queued.RejectionReason);
            Work(station, 4000);
            Assert.That(station.Blob<LocalConstructionDB>().BuildQueue, Is.Empty, part.Name);
        }
        Assert.That(station.Blob<CargoStorageDB>().TypeStores["general-storage"].MaxVolume, Is.EqualTo(2 * hold).Within(1));
        Assert.That(ShipCrew.SplitOf(station).Berths, Is.EqualTo(berths * 3 / 2));
        Assert.That(Line(station, fab).Orbital);
        Assert.That(Sectors.IsZeroGLine(Line(station, fab)));
        Assert.That(station.Blob<ShipInfoDB>().Design.Name, Is.EqualTo("Builder (extended)"));
        AssertMatchesDesign(station);

        var design = station.Blob<ShipInfoDB>().Design;
        var loaded = Game.Load(Game.Save(_game));
        var again = loaded.Systems.Single(s => s.ID == _sol.ID).GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(Stations.IsStation);
        AssertMatchesDesign(again);
        var after = again.Blob<ShipInfoDB>().Design;
        Assert.That(after.Name, Is.EqualTo(design.Name));
        Assert.That(after.LayoutFaction, Is.Not.Null, "its looks are its owner's");
        Assert.That(after.MassPerUnit, Is.EqualTo(design.MassPerUnit));
        Assert.That(again.Blob<IndustryAbilityDB>().ProductionLines.Values.All(l => l.Orbital));
    }

    [Test]
    public void ALostPart_IsReplaced_InItsOwnPlace()
    {
        var station = Builder();
        var design = station.Blob<ShipInfoDB>().Design;
        var parts = station.Blob<ComponentInstancesDB>();
        var lost = parts.AllComponents.Values.First(c => c.Design == _quarters);
        string? slot = lost.SlotId;
        station.RemoveComponent(lost);
        ResearchProcessor.RegisterConstructableDesign(_info, _quarters);
        StockFor(station, _quarters);
        Assert.That(BuildOn(station, _quarters).Accepted);
        Work(station, 4000);
        Assert.That(station.Blob<ShipInfoDB>().Design, Is.SameAs(design));
        Assert.That(parts.AllComponents.Values.Where(c => c.Design == _quarters).Select(c => c.SlotId), Does.Contain(slot));
        AssertMatchesDesign(station);
    }

    // ---- the flag ----

    [Test]
    public void AFlagBridgeBuiltOn_MakesTheStationAFleetsHeadquarters()
    {
        var station = Builder();
        var flag = Design("flag-bridge", ("Flag Reach", 2), ("Console Space", 8));
        ResearchProcessor.RegisterConstructableDesign(_info, flag);
        StockFor(station, flag);
        Assert.That(BuildOn(station, flag).Accepted);
        Work(station, 4000);
        Assert.That(station.Blob<FlagBridgeDB>().Rated, Is.EqualTo(FlagReach.System));

        var officer = CommanderFactory.Create(_sol, _player.Id, new CommanderDB("Flag", 10, CommanderTypes.Navy));
        var seated = Send(station, new AssignFlagOfficerCommand(station.Id, officer.Id));
        Assert.That(seated.Accepted, seated.RejectionReason);
        var ship = ShipFactory.CreateShip(Tender(), _player, station.Blob<Pulsar4X.Orbits.OrbitDB>().GetElements(), _planet, "Tender");
        BridgeTestKit.SeatCaptain(ship);
        var fleet = FleetFactory.Create(_sol, _player.Id, "Fleet");
        fleet.Blob<FleetDB>().AddChild(ship);
        var named = Send(fleet, new SetFleetHeadquartersCommand(fleet.Id, station.Id));
        Assert.That(named.Accepted, named.RejectionReason);
        Assert.That(CommandGate.FlagHolderOf(fleet, out bool fromHeadquarters), Is.SameAs(station));
        Assert.That(fromHeadquarters);
        Assert.That(CommandGate.LevelOf(fleet), Is.EqualTo(CommandLevel.System));
        Assert.That(View<ShipView>(station).IsStation);
    }

    // ---- the surface link ----

    ICargoable LaunchFuel => Good(SpaceportFuel.FuelIdOf(_earth));

    /// <summary>A core over Earth with an alloy job queued, and Earth with the titanium and tungsten for it.</summary>
    Entity Linked(double fuel_t = 5000)
    {
        var station = Deployed(Saved("Core", Core()));
        Stock(_earth, "titanium", 5000);
        Stock(_earth, "tungsten", 2000);
        SetFuel(fuel_t * 1000);
        var queued = Send(station, new QueueIndustryJobCommand(station.Id, LineId(station, _module), "zero-g-alloy", 3, false, false));
        Assert.That(queued.Accepted, queued.RejectionReason);
        return station;
    }

    void SetFuel(double kg)
    {
        double now = Aboard(_earth, LaunchFuel) * (double)LaunchFuel.MassPerUnit;
        CargoTransferProcessor.AddRemoveCargoMass(_earth, LaunchFuel, kg - now);
    }

    static void RunLink(Entity station, int hours = 24)
    {
        for (int hour = 0; hour < hours; hour++)
            SurfaceLink.Run(station, 3600);
    }

    [Test]
    public void TheLink_BringsUpAJobsInputs_AndLandsWhatItMade_OnLaunchFuel()
    {
        var station = Linked();
        var wanted = SurfaceLink.Wanted(station);
        Assert.That(wanted["titanium"], Is.GreaterThan(0));
        long titanium = Aboard(_earth, Good("titanium")), fuel = Aboard(_earth, LaunchFuel);

        RunLink(station, 72);

        Assert.That(Aboard(station, Good("titanium")), Is.EqualTo(wanted["titanium"]));
        Assert.That(Aboard(station, Good("tungsten")), Is.EqualTo(wanted["tungsten"]));
        Assert.That(titanium - Aboard(_earth, Good("titanium")), Is.EqualTo(wanted["titanium"]));
        var link = View<SurfaceLinkView>(station);
        double burned = (fuel - Aboard(_earth, LaunchFuel)) * LaunchFuel.MassPerUnit;
        Assert.That(link.Today.Lifted_kg, Is.EqualTo(wanted.Sum(w => w.Value * Good(w.Key).MassPerUnit)));
        Assert.That(burned, Is.EqualTo(link.Today.Lifted_kg * link.UpFuelPerKg).Within(100), "the fuel an ordered lift would burn");
        Assert.That(link.UpFuelPerKg, Is.EqualTo(SpaceportFuel.FuelPerKg(SurfaceLaunch.LegOf(_earth, station).Dv_mps,
            SpaceportFuel.ExhaustVelocity_mps(_earth, LaunchFuel.UniqueID))).Within(1e-9));
        Assert.That(link.DownFuelPerKg, Is.InRange(0, link.UpFuelPerKg / 20), "the air brakes the way down");
        Assert.That((link.ColonyId, link.UpBlocker, link.DownBlocker), Is.EqualTo(((int?)_earth.Id, (string?)null, (string?)null)));

        for (int day = 0; day < 60 && Line(station, _module).Jobs.Count > 0; day++)
        {
            new IndustryProcessor().ProcessEntity(station, 86400);
            RunLink(station);
        }
        Assert.That(Line(station, _module).Jobs, Is.Empty);
        RunLink(station, 72);
        Assert.That(Aboard(station, Good("zero-g-alloy")), Is.EqualTo(0));
        Assert.That(Aboard(_earth, Good("zero-g-alloy")), Is.GreaterThanOrEqualTo(300));
        Assert.That(station.Blob<MassVolumeDB>().MassTotal,
            Is.EqualTo(station.Blob<MassVolumeDB>().MassDry + station.Blob<CargoStorageDB>().TotalStoredMass).Within(1));
    }

    [Test]
    public void WithNoFuelNoSpaceportOrTheSwitchOff_NothingGoesUp()
    {
        var station = Linked(fuel_t: 0);
        RunLink(station);
        Assert.That(Aboard(station, Good("titanium")), Is.EqualTo(0));
        Assert.That(View<SurfaceLinkView>(station).UpBlocker, Does.StartWith("No launch fuel."));

        SetFuel(3000);
        RunLink(station, 72);
        long lifted = Aboard(station, Good("titanium")) * Good("titanium").MassPerUnit + Aboard(station, Good("tungsten")) * Good("tungsten").MassPerUnit;
        Assert.That(lifted * View<SurfaceLinkView>(station).UpFuelPerKg, Is.InRange(1, 3000), "as far as the fuel goes");
        Assert.That(Aboard(_earth, LaunchFuel), Is.GreaterThanOrEqualTo(0));

        SetFuel(5_000_000);
        long before = Aboard(station, Good("titanium"));
        var off = Send(station, new SetSurfaceLinkCommand(station.Id, false));
        Assert.That(off.Accepted, off.RejectionReason);
        RunLink(station);
        Assert.That(Aboard(station, Good("titanium")), Is.EqualTo(before));
        Assert.That(Send(_earth, new SetSurfaceLinkCommand(_earth.Id, false)).Accepted, Is.False);

        Assert.That(Send(station, new SetSurfaceLinkCommand(station.Id, true)).Accepted);
        foreach (var port in _earth.Blob<ComponentInstancesDB>().AllComponents.Values.Where(c => c.Design.HasAttribute<LaunchComplexAtb>()).ToList())
            _earth.RemoveComponent(port);
        StorageSpaceProcessor.RecalcVolumeCapacityAndRates(_earth);
        RunLink(station);
        Assert.That(Aboard(station, Good("titanium")), Is.EqualTo(before));
        Assert.That(View<SurfaceLinkView>(station).UpBlocker, Does.StartWith("No Spaceport."));
        Assert.That(View<SurfaceLinkView>(station).DownBlocker, Does.StartWith("Landing cargo on"), "nor down: the shuttles do not reach the ground");
    }

    [Test]
    public void AStationsStockRules_KeepAndSendDown_AndTheLinkIsSaved()
    {
        var station = Linked();
        Stock(_earth, Steel, 3000);
        Assert.That(Send(station, new SetStockRuleCommand(station.Id, Steel, 500, 800)).Accepted);
        RunLink(station, 72);
        Assert.That(Aboard(station, Good(Steel)), Is.EqualTo(500));
        Stock(station, Steel, 700);
        RunLink(station, 72);
        Assert.That(Aboard(station, Good(Steel)), Is.EqualTo(800));
        var row = View<SurfaceLinkView>(station).Goods.Single(g => g.CargoId == Steel);
        Assert.That((row.Held, row.Wanted, row.Keep, row.SendAbove), Is.EqualTo((800L, 500L, (long?)500, (long?)800)));

        Assert.That(Send(station, new SetSurfaceLinkCommand(station.Id, false)).Accepted);
        var link = station.Blob<SurfaceLinkDB>();
        link.Products.Add("zero-g-alloy");
        var loaded = Game.Load(Game.Save(_game));
        var again = loaded.Systems.Single(s => s.ID == _sol.ID).GetAllEntitiesWithDataBlob<SurfaceLinkDB>().Single().Blob<SurfaceLinkDB>();
        Assert.That(again.Enabled, Is.False);
        Assert.That(again.Products, Is.EquivalentTo(link.Products));
        Assert.That(again.Today.Fuel_kg, Is.EqualTo(link.Today.Fuel_kg).Within(1e-6).And.GreaterThan(0));
    }

    [Test]
    public void TheLink_FeedsAPartBeingBuilt_AndRunsWithTheClock()
    {
        var station = Builder();
        SetFuel(5_000_000);
        ResearchProcessor.RegisterConstructableDesign(_info, _battery);
        foreach (var (id, units) in Stations.InPlaceJob(_info, _battery, null).ResourcesRemaining)
            Stock(_earth, id, units);
        _sol.SetActivityStateInternal(SystemActivityState.Foreground);
        Assert.That(station.Blob<SurfaceLinkDB>().Enabled, "on from the start");
        Assert.That(BuildOn(station, _battery).Accepted);
        _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime.AddDays(1));
        Assert.That(station.Blob<SurfaceLinkDB>().Today.Lifted_kg + station.Blob<SurfaceLinkDB>().Yesterday.Lifted_kg, Is.GreaterThan(0));
        _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime.AddDays(1));
        Assert.That(station.Blob<LocalConstructionDB>().BuildQueue.Count == 0
                    || station.Blob<LocalConstructionDB>().BuildQueue.Peek().PointsAccumulated > 0, "it is being built");
    }
}
