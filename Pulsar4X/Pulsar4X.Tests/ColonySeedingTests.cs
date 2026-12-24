using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Construction bay seeding 1219: seeding a bare colony. The shipboard Construction Bay follows cargo-transfer rules both ways (its team
/// shuttles down and back up); Prefab Infrastructure and the Prefab Construction Office set themselves up where drop pods land them, with
/// built-in power from a tech-gated dropdown; other prefabs land packed; colonists come down in drop pods; and the staffed, powered
/// office assembles the packed prefabs.
/// </summary>
[TestFixture]
public class ColonySeedingTests
{
    Game _game = null!;
    Entity _faction = null!;
    FactionInfoDB _info = null!;
    StarSystem _sol = null!;

    [SetUp]
    public void SetUp()
    {
        (_game, _faction) = NewGame("Pulsar4x.Scenario.WarpTechStart");
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
    }

    static (Game, Entity) NewGame(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        created!.Value.game.Settings.EnforceSingleThread = true;
        return (created.Value.game, created.Value.faction);
    }

    Entity Body(string name) => NameLookup.GetFirstEntityWithName(_sol, name);

    Entity BareColony(string body) => ColonyFactory.CreateColony(_faction, _info.Species[0], Body(body), 0);

    ComponentDesign Named(string name) => _info.ComponentDesigns.Values.Single(d => d.Name == name);

    ComponentDesign Office => _info.ComponentDesigns["default-design-local-construction"];

    ComponentDesign MarsInfra => _info.ComponentDesigns["default-design-infrastructure-mars"];

    /// <summary>The stock low-gravity infrastructure, which keeps its window once Low-Gravity Habitat Engineering is researched.</summary>
    ComponentDesign LunaInfra()
    {
        const string id = "default-design-infrastructure-luna";
        if (_info.ComponentDesigns.TryGetValue(id, out var have))
            return have;
        _info.Data.Unlock("tech-infra-gravity-min-extension");
        _info.Data.IncrementTechLevel("tech-infra-gravity-min-extension");
        return ComponentDesignFromJson.Create(_faction, _info.Data, _game.StartingGameData.ComponentDesigns[id]);
    }

    /// <summary>A stock ship in a circular orbit <paramref name="altitude_m"/> over <paramref name="body"/>, fully crewed.</summary>
    Entity ShipOver(string design, string body, double altitude_m = 250_000)
    {
        var shipDesign = _info.ShipDesigns.Values.Single(d => d.Name == design);
        shipDesign.GetOrCreateLayout(_game.StartingGameData);
        var planet = Body(body);
        if (!planet.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var ship = ShipFactory.CreateShip(shipDesign, _faction, new Vector3(massVolumeDB.RadiusInM + altitude_m, 0, 0), planet, design);
        if (ship.TryGetDataBlob<ShipCrewDB>(out var crew))
        {
            var split = ShipCrew.SplitOf(ship);
            crew.Aboard = split.Engine + split.Bridge + split.Work;
        }
        return ship;
    }

    static ComponentInstance Aboard(Entity ship, ComponentDesign design)
    {
        CargoTransferProcessor.AddStartingCount(ship, design, 1);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        return cargoStorageDB.TypeStores.Values.SelectMany(t => t.GetCargoables().Values)
            .OfType<ComponentInstance>().Last(c => c.Design == design);
    }

    SpeciesCargo Colonists(Entity ship, long count)
    {
        var people = new SpeciesCargo(_info.Species[0]);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(shipCargoStorageDB.AddCargoByUnit(people, count), Is.EqualTo(count), "the passengers board");
        return people;
    }

    static void RunTransfer(Entity primary, Entity secondary, List<(ICargoable, long)> items, int seconds, int step = 60)
    {
        var data = new CargoTransferDataDB(primary, secondary, items);
        foreach (var end in new[] { primary, secondary })
        {
            if (!end.TryGetDataBlob<CargoStorageDB>(out var endCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            end.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = endCargoStorageDB });
        }
        var processor = new CargoTransferProcessor();
        for (int t = 0; t < seconds; t += step)
        {
            if (!primary.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(cargoTransferDB, step);
            if (!secondary.TryGetDataBlob<CargoTransferDB>(out var secondaryCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(secondaryCargoTransferDB, step);
        }
    }

    static bool Installed(Entity colony, ComponentDesign design)
        => (colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).ComponentsByDesign.TryGetValue(design.UniqueID, out var list) && list.Count > 0;

    static long Packed(Entity colony, ComponentInstance crate) => (colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB) ? colonyCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(crate, false);

    /// <summary>Days of hiring: the workforce ramps toward what the installations need while there are civilians.</summary>
    static void HireFor(Entity colony, int days)
    {
        for (int d = 1; d <= days; d++)
            Workforce.RunDay(colony, colony.StarSysDateTime.AddDays(d));
    }

    // ---- task 1: the shipboard Construction Bay follows cargo-transfer rules ----

    [Test]
    public void ShipBay_CannotWorkOnBareMars_AndSaysWhy()
    {
        var colony = BareColony("Mars");
        var ship = ShipOver("Colony Ship", "Mars");
        if (!ship.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.PointsPerDay, Is.GreaterThan(0), "the Colony Ship has a Construction Bay");
        Assert.That(DropPods.CanDrop(ship, colony), "drop pods would land");
        Assert.That(LocalConstructionProcessor.InMountRange(ship, colony), Is.False, "but the team cannot get back up");

        string? why = LocalConstructionProcessor.MountBlockedReason(ship, colony, _faction.Id);
        Assert.That(why, Does.StartWith("Out of range for the Construction Bay"));
        Assert.That(why, Does.Contain("without a Spaceport"));
        Assert.That(LocalConstructionProcessor.ColoniesInRange(ship), Does.Not.Contain(colony));
        Assert.That(LocalConstructionProcessor.ColoniesBlocked(ship).Single(b => b.Colony == colony).Reason, Is.EqualTo(why));

        // The command and the colony view say so too.
        var crate = Aboard(ship, Named("Prefab Spaceport"));
        var rejected = new CommandTranslator(_game).Translate(_faction, ship, new InstallComponentCommand(ship.Id, crate.ID, colony.Id));
        Assert.That(rejected.Accepted, Is.False);
        Assert.That(rejected.RejectionReason, Is.EqualTo(why));
        var view = new GameProjector(_game).ProjectEntity(ship, _faction.Id).GetView<ConstructionView>();
        Assert.That(view!.ColoniesBlocked.Single(c => c.EntityId == colony.Id).Blocked, Is.EqualTo(why));
        Assert.That(BootstrapColonyPlan.NeverReaches(colony), "no orbit helps the Bootstrap order either");
    }

    [Test]
    public void ShipBay_WorksOnMars_OnceTheColonyHasASpaceport()
    {
        var colony = BareColony("Mars");
        var ship = ShipOver("Colony Ship", "Mars");
        colony.AddComponent(Named("Prefab Spaceport"));
        Assert.That(LocalConstructionProcessor.InMountRange(ship, colony), "the Spaceport reaches low orbit both ways");
        Assert.That(LocalConstructionProcessor.MountBlockedReason(ship, colony, _faction.Id), Is.Null);
        Assert.That(BootstrapColonyPlan.NeverReaches(colony), Is.False);

        var crate = Aboard(ship, Named("Prefab Factory"));
        var accepted = new CommandTranslator(_game).Translate(_faction, ship, new InstallComponentCommand(ship.Id, crate.ID, colony.Id));
        Assert.That(accepted.Accepted, accepted.RejectionReason);
    }

    [Test]
    public void ShipBay_OnAirlessLuna_NeedsShuttlesThatReachAndComeBack()
    {
        var colony = BareColony("Luna");
        var ship = ShipOver("Colony Ship", "Luna", 100_000);
        var leg = SurfaceLaunch.LegOf(ship, colony);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assume.That(cargoStorageDB.TransferRangeDv_mps, Is.LessThan(leg.Dv_mps), "Standard shuttles fall short of Luna");
        Assert.That(LocalConstructionProcessor.InMountRange(ship, colony), Is.False);
        Assert.That(LocalConstructionProcessor.MountBlockedReason(ship, colony, _faction.Id), Does.Contain("shuttlebay whose shuttles reach Luna Colony and back"));
        Assert.That(BootstrapColonyPlan.NeverReaches(colony), Is.False, "Luna needs no Spaceport: better shuttles do");

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB2.TransferRangeDv_mps = leg.Dv_mps + 100; // longer-range shuttles
        Assert.That(LocalConstructionProcessor.InMountRange(ship, colony), "shuttles that land and lift off again");
    }

    [Test]
    public void ShipBay_OffTheSurface_IsUnchanged()
    {
        // Ship to ship (a refit yard, a station) is the plain transfer, both ways.
        var ship = ShipOver("Colony Ship", "Mars");
        var other = ShipOver("Freighter", "Mars");
        Assert.That(SurfaceLaunch.LegOf(ship, other).Surface, Is.Null);
        Assert.That(LocalConstructionProcessor.InTransferRange(ship, other), Is.EqualTo(LocalConstructionProcessor.InTransferRange(other, ship)));
    }

    // ---- tasks 2-4: what sets itself up, what lands packed ----

    [Test]
    public void OnBareMars_InfraAndTheOffice_SetThemselvesUp_OtherPrefabsLandPacked()
    {
        var colony = BareColony("Mars");
        var ship = ShipOver("Freighter", "Mars");
        Assert.That(DropPods.SelfDeploys(MarsInfra) && DropPods.SelfDeploys(Office));
        var others = new[] { "Prefab Spaceport", "Prefab Factory", "Prefab Auto Mine" }.Select(Named).ToList();
        Assert.That(others.Any(DropPods.SelfDeploys), Is.False);

        var infra = Aboard(ship, MarsInfra);
        var office = Aboard(ship, Office);
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (infra, -1), (office, -1) }, seconds: 4 * 3600);
        Assert.That(Installed(colony, MarsInfra), "Prefab Infrastructure inflated where it landed");
        Assert.That(Installed(colony, Office), "the Prefab Construction Office folded out where it landed");
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var colonyLocalConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(colonyLocalConstructionDB.PointsPerDay, Is.EqualTo(5));

        var crates = others.Select(d => Aboard(ship, d)).ToList();
        RunTransfer(ship, colony, crates.Select(c => ((ICargoable)c, -1L)).ToList(), seconds: 3 * 86400, step: 600);
        foreach (var crate in crates)
        {
            Assert.That(Installed(colony, crate.Design), Is.False, crate.Name + " does not set itself up");
            Assert.That(Packed(colony, crate), Is.EqualTo(1), crate.Name + " is packed on the colony");
        }
        if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        var landings = dropPodLandingsDB.Landings;
        Assert.That(landings.Where(l => l.Deployed).Select(l => l.Name), Is.EquivalentTo(new[] { MarsInfra.Name, Office.Name }));
        Assert.That(landings.Where(l => !l.Deployed).Select(l => l.Name), Is.EquivalentTo(others.Select(d => d.Name)));

        // More than the infrastructure's 200 m3 warehouse: the rest waits on the ground, and the Construction tab lists every crate.
        var view = new GameProjector(_game).ProjectEntity(colony, _faction.Id).GetView<ConstructionView>();
        Assert.That(view!.Crates.Select(c => c.ComponentId), Is.SupersetOf(crates.Select(c => c.ID)));
    }

    [Test]
    public void APackedPrefab_WithNoWarehouseAtAll_WaitsOnTheGround_AndIsKeptWhenAWarehouseArrives()
    {
        var colony = BareColony("Mars");
        var ship = ShipOver("Freighter", "Mars");
        var port = Aboard(ship, Named("Prefab Spaceport"));
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (port, -1) }, seconds: 3600);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(Packed(colony, port), Is.EqualTo(1), "not refused, not installed");
        Assert.That(store.TypeStores[port.CargoTypeID].MaxVolume, Is.EqualTo(0), "on the ground: the colony has no warehouse");

        // Prefab Infrastructure's warehouse comes later; recounting the store keeps the crate.
        var infra = Aboard(ship, MarsInfra);
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (infra, -1) }, seconds: 3600);
        Assert.That(Installed(colony, MarsInfra));
        Assert.That(Packed(colony, port), Is.EqualTo(1));
        Assert.That(store.TypeStores[port.CargoTypeID].MaxVolume, Is.GreaterThan(0));
    }

    [Test]
    public void BroughtDownByShuttle_ASelfDeployingPrefab_GoesIntoTheWarehouse_AsBefore()
    {
        var colony = BareColony("Mars");
        colony.AddComponent(MarsInfra);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var office = new ComponentInstance(Office);
        Assert.That(DropPods.Land(colony, store, office, 1, dropped: false), Is.EqualTo((1L, 0L)), "a crate, to mount when wanted");
        Assert.That(Installed(colony, Office), Is.False);

        var dropped = new ComponentInstance(Office);
        Assert.That(DropPods.Land(colony, store, dropped, 1, dropped: true), Is.EqualTo((0L, 1L)), "by drop pod it folds out");
        Assert.That(Installed(colony, Office));
    }

    // ---- task 2: workforce, speed, power ----

    [Test]
    public void TheDeployedOffice_BuildsNothing_WithNoColonists()
    {
        var colony = BareColony("Mars");
        colony.AddComponent(MarsInfra);
        colony.AddComponent(Office);
        var port = new ComponentInstance(Named("Prefab Spaceport"));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnitUnbounded(port, 1), Is.EqualTo(1));
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var queue)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        queue.BuildQueue.Enqueue(new LocalConstructionJob(port.Design, port));
        ColonyPowerProcessor.Recalc(colony);
        HireFor(colony, 3);

        new LocalConstructionProcessor().ProcessEntity(colony, 0);
        Assert.That(queue.BuildQueue.Single().PointsAccumulated, Is.EqualTo(0), "no one to work the office");
        Assert.That(Installed(colony, port.Design), Is.False);
        Assert.That(LocalConstructionProcessor.ColonyRate(colony), Is.EqualTo(0));
        Assert.That(LocalConstructionProcessor.ColonyRateNote(colony), Does.StartWith("Needs a workforce"));
        var view = new GameProjector(_game).ProjectEntity(colony, _faction.Id).GetView<ConstructionView>();
        Assert.That((view!.PointsPerDay, view.EffectivePointsPerDay), Is.EqualTo((5L, 0L)));
        Assert.That(view.RateNote, Does.Contain("workforce"));
    }

    [Test]
    public void ThePrefabOffice_IsSlowerThanTheSiteOffice_AndPrefabsAssembleFarFasterThanSiteFacilities()
    {
        // The stock designs are both level 1.
        int Points(string templateId)
            => _info.ComponentDesigns.Values.First(d => d.TemplateID == templateId).GetAttribute<ConstructionAtb>().ConstructionPoints["installation"];
        Assert.That(Points("local-construction"), Is.EqualTo(5));
        Assert.That(Points("local-construction-site"), Is.EqualTo(8));

        // Mounting a prefab is a handful of points; the site-built twin is thousands.
        foreach (var (prefab, site) in new[] { ("Prefab Spaceport", "planetary-spaceport"), ("Prefab Construction Office", "local-construction-site") })
        {
            var crate = Named(prefab);
            var siteDesign = _info.ComponentDesigns.Values.FirstOrDefault(d => d.TemplateID == site);
            long mount = LocalConstructionJob.MountCost(crate.MassPerUnit);
            Assert.That(mount, Is.LessThanOrEqualTo(5), prefab + " mounts in a day on a level-1 prefab office");
            if (siteDesign != null)
                Assert.That(mount * 100, Is.LessThan(siteDesign.IndustryPointCosts), $"{prefab} vs {siteDesign.Name}");
        }
    }

    [Test]
    public void TheOfficesFoldOutPanels_RunItOnMars_SoABareColonyDoesNotDeadlock()
    {
        var colony = BareColony("Mars");
        colony.AddComponent(Office);
        ColonyPowerProcessor.Recalc(colony);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var panels = power.Plants.Single(p => p.Name == Office.Name);
        double working = Office.GetAttribute<PowerConsumerAtb>().Draw_kW;
        Assert.That(panels.Output_kW, Is.GreaterThanOrEqualTo(working), $"{panels.Output_kW:0} kW of fold-out panels on Mars for a {working:0} kW office");
        Assert.That(ColonyPowerProcessor.Satisfaction(colony, PowerTier.Industry), Is.EqualTo(1));
        Assert.That(Workforce.TierOf(Office), Is.EqualTo(StaffTier.Industry), "its own power does not make it an Essential post");
    }

    [Test]
    public void TheRtgAndFuelCellOptions_PowerTheGrid_TheFuelCellOnFuel()
    {
        ComponentDesign Variant(string option)
        {
            _info.Data.Unlock("local-construction");
            return ComponentDesignFromJson.Create(_faction, _info.Data, new ComponentDesignBlueprint
            {
                UniqueID = "seed-office-" + option.Replace(' ', '-'),
                Name = option + " office",
                TemplateId = "local-construction",
                Properties = new List<ComponentDesignBlueprint.Property> { new() { Key = "Power Source", Value = new Newtonsoft.Json.Linq.JValue(option) } },
            });
        }
        var rtg = Variant("RTG");
        var cell = Variant("Fuel cell");
        Assert.That(rtg.HasAttribute<EnergySolarGenerationAtb>() || cell.HasAttribute<EnergySolarGenerationAtb>(), Is.False);
        Assert.That(rtg.GetAttribute<PowerPlantAtb>().FuelAtFull_kgPerS, Is.EqualTo(0), "an RTG burns nothing");
        Assert.That(cell.GetAttribute<PowerPlantAtb>().FuelId, Is.EqualTo("methalox"));
        Assert.That(rtg.MassPerUnit, Is.GreaterThan(cell.MassPerUnit), "an RTG is the heaviest");

        var colony = BareColony("Ceres"); // far from the Sun: panels would fall short
        colony.AddComponent(rtg);
        ColonyPowerProcessor.Recalc(colony);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var colonyPowerDB)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(colonyPowerDB.Generation_kW, Is.EqualTo(rtg.GetAttribute<PowerConsumerAtb>().Draw_kW).Within(1e-6));

        var dry = BareColony("Ceres");
        dry.AddComponent(cell);
        ColonyPowerProcessor.Recalc(dry);
        if (!dry.TryGetDataBlob<ColonyPowerDB>(out var dryColonyPowerDB)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var plant = dryColonyPowerDB.Plants.Single(p => p.Name == cell.Name);
        Assert.That((plant.Output_kW, plant.Note), Is.EqualTo((0.0, ColonyPowerProcessor.OutOfFuelNote)), "no methalox, no power");
    }

    [Test]
    public void PowerSourceOptions_FollowTheTechs_FromAnEarlyTechStart()
    {
        var (_, faction) = NewGame("Pulsar4x.Scenario.EarlyTech");
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        Assume.That(data.LockedComponentTemplates.ContainsKey("fuel-cell") && data.LockedComponentTemplates.ContainsKey("rtg"),
            "Early Tech starts without Fuel Cells and Nuclear Power");

        foreach (var template in new[] { "local-construction", "infrastructure" })
        {
            data.Unlock(template);
            List<string> Options() => DesignerWidgetHelper.VisibleOptions(data,
                new ComponentDesigner(data.ComponentTemplates[template], data, techs).ComponentDesignProperties["Power Source"], null);
            Assert.That(Options(), Is.EqualTo(new[] { "Fold-out solar panels" }), template);
            Assert.That(new ComponentDesigner(data.ComponentTemplates[template], data, techs).ComponentDesignProperties["Power Source"].ResultAsString,
                Is.EqualTo("solar"), "the default");
        }

        data.Unlock("fuel-cell");
        data.Unlock("rtg");
        foreach (var template in new[] { "local-construction", "infrastructure" })
            Assert.That(DesignerWidgetHelper.VisibleOptions(data,
                    new ComponentDesigner(data.ComponentTemplates[template], data, techs).ComponentDesignProperties["Power Source"], null),
                Is.EqualTo(new[] { "Fold-out solar panels", "Fuel cell", "RTG" }), template);
    }

    [Test]
    public void SwitchingThePowerSource_InTheDesigner_DropsTheOldSourcesAttribute()
    {
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(_info.Data.ComponentTemplates["local-construction"], _info.Data, techs);
        var source = designer.ComponentDesignProperties["Power Source"];
        designer.SetAttributes(); // as the designer window does on opening
        Assert.That(designer.Draft.HasAttribute<EnergySolarGenerationAtb>(), "solar by default");

        source.SetValueFromDictionaryExpression("RTG");
        Assert.That(designer.Draft.HasAttribute<EnergySolarGenerationAtb>(), Is.False, "no panels left on an RTG office");
        Assert.That(designer.Draft.GetAttribute<PowerPlantAtb>().FuelId, Is.EqualTo(""));

        source.SetValueFromDictionaryExpression("Fold-out solar panels");
        Assert.That(designer.Draft.HasAttribute<EnergySolarGenerationAtb>());
        Assert.That(designer.Draft.HasAttribute<PowerPlantAtb>(), Is.False, "nor an RTG on a solar office");
    }

    // ---- task 5: colonists by drop pod ----

    [TestCase("Mars", 250_000)]
    [TestCase("Luna", 100_000)]
    public void Colonists_DropOntoABareColony_ButCannotLiftOffWithoutASpaceport(string body, double altitude)
    {
        var colony = BareColony(body);
        colony.AddComponent(body == "Mars" ? MarsInfra : LunaInfra()); // room for them
        var ship = ShipOver("Freighter", body, altitude);
        var people = Colonists(ship, 20);
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(0), "no shuttle way down");
        string blocked = SurfaceLaunch.BlockedReason(ship, colony, _faction.Id)!;
        Assert.That(DropPods.TransferRejection(ship, colony, new ICargoable[] { people }, blocked, _faction.Id), Is.Null, "the command takes them");
        Assert.That(DropPods.PodsFor(people, 20), Is.EqualTo(3), "750 kg of people to a pod");

        long room = PassengerAdapter.Room(colony, ship, _info.Species[0].Id);
        Assert.That(room, Is.GreaterThan(0));
        long landed = Math.Min(20, room);
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (people, -20) }, seconds: 3600);
        Assert.That(Workforce.PopulationOf(colony), Is.EqualTo(landed), $"room for {room}");
        if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var colonyDropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        var landing = colonyDropPodLandingsDB.Landings.Single();
        Assert.That((landing.People, landing.Units, landing.Deployed), Is.EqualTo((true, landed, false)));
        Assert.That(landing.Pods, Is.InRange(DropPods.PodsFor(people, landed), DropPods.PodsFor(people, landed) + 1), "a pass's part-pod rounded up");
        if (!ship.TryGetDataBlob<DropPodDropsDB>(out var dropPodDropsDB)) throw new KeyNotFoundException(nameof(DropPodDropsDB));
        Assert.That(dropPodDropsDB.Drops.Single().Pods, Is.EqualTo(3), "the map shows them leaving the ship");

        // Back up: no.
        string up = SurfaceLaunch.BlockedReason(colony, ship, _faction.Id)!;
        Assert.That(up, Is.Not.Null);
        Assert.That(DropPods.Rate(colony, ship), Is.EqualTo(0));
        Assert.That(DropPods.TransferRejection(colony, ship, new ICargoable[] { people }, up, _faction.Id), Is.EqualTo(up));
    }

    [Test]
    public void DroppedColonists_LandOnlyAsFarAsThereIsRoom()
    {
        var colony = BareColony("Mars");
        var ship = ShipOver("Freighter", "Mars");
        var people = Colonists(ship, 20);
        long room = PassengerAdapter.Room(colony, ship, _info.Species[0].Id);
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (people, -20) }, seconds: 3600);
        Assert.That(Workforce.PopulationOf(colony), Is.EqualTo(Math.Min(20, room)));
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(people, false), Is.EqualTo(20 - Math.Min(20, room)), "the rest stay aboard");
    }

    // ---- task 6: the whole seeding loop on bare Mars ----

    [Test]
    public void SeedingBareMars_DropTheKit_DropColonists_TheOfficeAssemblesThePrefabs_ThenTheBayAndSiteBuildsWork()
    {
        var colony = BareColony("Mars");
        var freighter = ShipOver("Freighter", "Mars");
        var colonyShip = ShipOver("Colony Ship", "Mars");
        Assert.That(LocalConstructionProcessor.InMountRange(colonyShip, colony), Is.False, "the bay cannot help yet");

        // 1. The self-deploying kit.
        var kit = new[] { MarsInfra, Office }.Select(d => (ICargoable)Aboard(freighter, d)).ToList();
        RunTransfer(freighter, colony, kit.Select(k => (k, -1L)).ToList(), seconds: 4 * 3600);
        Assert.That(Installed(colony, MarsInfra) && Installed(colony, Office));

        // 2. The packed prefabs.
        var crates = new[] { "Prefab Spaceport", "Prefab Factory", "Prefab Auto Mine" }.Select(n => Aboard(freighter, Named(n))).ToList();
        RunTransfer(freighter, colony, crates.Select(c => ((ICargoable)c, -1L)).ToList(), seconds: 3 * 86400, step: 600);
        Assert.That(crates.All(c => Packed(colony, c) == 1));
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var queue)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        foreach (var crate in crates)
            Assert.That(_game.OrderHandler.HandleOrder(Pulsar4X.Industry.Orders.AddToConstructionQueueOrder.CreateMount(colony, crate)), crate.Name);
        ColonyPowerProcessor.Recalc(colony);
        new LocalConstructionProcessor().ProcessEntity(colony, 0);
        Assert.That(queue.BuildQueue.Sum(j => j.PointsAccumulated), Is.EqualTo(0), "3. no one works the office yet");

        // 3. Colonists by drop pod; they take the posts over a few days.
        var people = Colonists(freighter, 30);
        RunTransfer(freighter, colony, new List<(ICargoable, long)> { (people, -30) }, seconds: 3600);
        Assert.That(Workforce.PopulationOf(colony), Is.EqualTo(30));
        HireFor(colony, 10);
        ColonyPowerProcessor.Recalc(colony);
        Assert.That(Workforce.Share(colony, StaffTier.Industry), Is.EqualTo(1));
        Assert.That(LocalConstructionProcessor.ColonyRate(colony), Is.GreaterThan(0.2), LocalConstructionProcessor.ColonyRateNote(colony));

        // 4. The staffed, self-powered office assembles the packed prefabs within days.
        for (int day = 0; day < 5 && queue.BuildQueue.Count > 0; day++)
        {
            Workforce.RunDay(colony, colony.StarSysDateTime.AddDays(11 + day)); // new posts are filled day by day
            ColonyPowerProcessor.Recalc(colony);
            new LocalConstructionProcessor().ProcessEntity(colony, 0);
        }
        Assert.That(queue.BuildQueue, Is.Empty, string.Join("; ", queue.BuildQueue.Select(j => $"{j.Design.Name} {j.PointsAccumulated}/{j.PointCost}"))
            + " " + LocalConstructionProcessor.ColonyRateNote(colony));
        Assert.That(crates.All(c => Installed(colony, c.Design)));

        // The assembled Spaceport takes the grid ahead of industry; the office still runs on its own panels.
        Assert.That(ColonyPowerProcessor.Satisfaction(colony, PowerTier.Industry), Is.LessThan(1));
        Assert.That(LocalConstructionProcessor.PowerShare(colony), Is.EqualTo(1));

        // 5. Now the colony has a Spaceport: the Colony Ship's bay can work here.
        Assert.That(LocalConstructionProcessor.InMountRange(colonyShip, colony));

        // 6. Site facilities: the site Construction Office assembles from resources as ever.
        var site = _info.ComponentDesigns.Values.First(d => d.TemplateID == "local-construction-site");
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        foreach (var (id, amount) in site.ResourceCosts)
            Assert.That(LocalConstructionProcessor.TryResolve(_info, id, out var good) && store.AddCargoByUnitUnbounded(good, amount) == amount, id);
        Assert.That(_game.OrderHandler.HandleOrder(Pulsar4X.Industry.Orders.AddToConstructionQueueOrder.CreateAssemble(colony, site)));
        new LocalConstructionProcessor().ProcessEntity(colony, 0);
        Assert.That(queue.BuildQueue.Single().PointsAccumulated, Is.GreaterThan(0));
    }
}
