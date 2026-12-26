using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Stations, slice 1 (docs/plans/stations.md): a ship design with the station flag needs no thrust, takes no move order, runs its
/// orbital facilities on its own crew, power and stores, trades cargo with the colony below, and releases hulls into its orbit.
/// </summary>
[TestFixture]
public partial class StationTests
{
    Game _game = null!;
    Entity _player = null!;
    StarSystem _sol = null!;
    Entity _planet = null!;
    Entity _earth = null!;
    FactionInfoDB _info = null!;
    ComponentDesign _module = null!, _dock = null!, _bridge = null!, _quarters = null!, _reactor = null!, _battery = null!, _hold = null!, _bay = null!;
    int _designs;

    [SetUp]
    public void SetUp()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(_game, store.Systems["system-sol"]);
        _player = FactionFactory.CreateBasicFaction(_game, "United Earth Corp", "UEC", 0);
        _player.FactionOwnerID = _player.Id;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(_sol, store.Species["species-human"]);
        species.FactionOwnerID = _player.Id;
        _info = _player.Blob<FactionInfoDB>();
        _info.Species.Add(species);
        _planet = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        _earth = ColonyFactory.CreateFromBlueprint(_game, _player, species, _sol, _planet, store.Colonies["colony-earth"]);
        foreach (var id in new[] { "zero-g-alloy", "titanium", "tungsten", "structural-steel", "light-structure", "stainless-steel-armor" })
            _info.Data.Unlock(id);
        ResearchProcessor.RegisterConstructableDesign(_info, _info.Data.CargoGoods.GetMaterial("zero-g-alloy"));

        _module = Design("zero-g-module", ("Size", 1000));
        _dock = Design("orbital-drydock", ("Slip Size", 60_000), ("Crew Size", 250));
        _bridge = Design("ship-command", ("Flag Deck", 0));
        _quarters = Design("crew-quarters", ("Berths", 100));
        _reactor = Design("steam-turbine-reactor", ("Mass", 72_000));
        _battery = Design("battery-bank", ("Mass", 2000));
        _hold = Design("general-cargo-hold", ("Storage Volume", 5000));
        _bay = Design("cargo-Shuttlebay", ("Shuttle Count", 4), ("Shuttle Class", 2));
    }

    ComponentDesign Design(string templateId, params (string Key, double Value)[] properties)
    {
        _info.Data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "station-test-" + ++_designs,
            Name = templateId,
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property { Key = p.Key, Value = new JValue(p.Value) }).ToList(),
        };
        return ComponentDesignFromJson.Create(_player, _info.Data, blueprint);
    }

    /// <summary>The first core a colony on Earth can put up: a module, its crew, power and stores.</summary>
    (ComponentDesign, int)[] Core() => new[] { (_bridge, 1), (_quarters, 2), (_reactor, 1), (_battery, 1), (_hold, 1), (_bay, 1), (_module, 1) };

    /// <summary>The core with a drydock of its own.</summary>
    (ComponentDesign, int)[] Shipyard() => Core().Append((_quarters, 2)).Append((_dock, 1)).ToArray();

    CommandResult Save(string name, bool station, params (ComponentDesign Part, int Count)[] parts)
        => new CommandTranslator(_game).Translate(_player, _player, new SaveShipDesignCommand(_player.Id, null, name,
            parts.Select(p => new ShipComponentCount(p.Part.UniqueID, p.Count)).ToList(), "stainless-steel-armor", 1, false) { Station = station });

    ShipDesign Saved(string name, params (ComponentDesign, int)[] parts)
    {
        var result = Save(name, true, parts);
        Assert.That(result.Accepted, result.RejectionReason);
        return _info.ShipDesigns.Values.Single(d => d.Name == name);
    }

    /// <summary>A station in low orbit over Earth with a full crew and power, as after a launch.</summary>
    Entity Deployed(ShipDesign design)
    {
        var station = ShipFactory.CreateShip(design, _player, new Vector3(OrbitMath.LowOrbitRadius(_planet), 0, 0), _planet, design.Name);
        EnergyGenProcessor.EnergyGen(station, _sol.ManagerSubpulses.NextSafeInterruptTime);
        return station;
    }

    ICargoable Good(string id) => _info.Data.CargoGoods.GetAny(id)!;
    static IndustryAbilityDB.ProductionLine Line(Entity station, ComponentDesign facility)
        => station.Blob<IndustryAbilityDB>().ProductionLines[station.Blob<ComponentInstancesDB>().AllComponents.Values.Single(c => c.Design == facility).UniqueID];
    static string LineId(Entity station, ComponentDesign facility)
        => station.Blob<ComponentInstancesDB>().AllComponents.Values.Single(c => c.Design == facility).UniqueID;

    // ---- the design ----

    [Test]
    public void AStationDesign_IsValidWithNoThrust_AndIsHeavy()
    {
        var design = Saved("Core", Core());
        Assert.That(design.Station);
        Assert.That(design.IsValid, "no engine needed");
        long parts = design.Components.Sum(c => c.design.MassPerUnit * c.count);
        TestContext.Out.WriteLine($"core {design.MassPerUnit / 1000} t (parts {parts / 1000} t), {design.CrewReq} crew, {design.CrewBerths} bunks, {design.IndustryPointCosts} points");
        Assert.That(design.MassPerUnit, Is.GreaterThan(parts * 1.5 + 20_000));
        Assert.That(design.ResourceCosts["structural-steel"], Is.GreaterThanOrEqualTo(20_000 + parts / 2), "its structure is steel");
        Assert.That(design.ResourceCosts.Keys, Does.Not.Contain(_module.UniqueID), "no factory makes a module as a crate");
        Assert.That(design.ResourceCosts.Keys, Is.SupersetOf(_module.ResourceCosts.Keys), "the yard builds it in");
        Assert.That(design.IndustryPointCosts, Is.GreaterThan(_module.IndustryPointCosts));
        Assert.That(design.MassPerUnit, Is.LessThan(SurfaceLimits.EarthCap_kg), "Earth can launch a small core");
        Assert.That(design.Clone(_info).MassPerUnit, Is.EqualTo(design.MassPerUnit), "a copy is a station too");
    }

    [Test]
    public void OrbitalFacilities_AreForStations_AndIndustryNeedsACrewAndAHold()
    {
        Assert.That(Save("Ship", false, Core()).RejectionReason, Does.Contain("goes on a station"));
        Assert.That(Saved("No bridge", Core().Where(p => p.Item1 != _bridge).ToArray()).IsValid, Is.False);
        Assert.That(Saved("No hold", Core().Where(p => p.Item1 != _hold).ToArray()).IsValid, Is.False);
        Assert.That(Saved("Relay", (_reactor, 1), (_battery, 1)).IsValid, "one with no industry may be automated");
    }

    // ---- orders ----

    [Test]
    public void AStation_TakesNoMoveOrder()
    {
        var station = Deployed(Saved("Core", Core()));
        var translator = new CommandTranslator(_game);
        var luna = NameLookup.GetFirstEntityWithName(_sol, "Luna");
        foreach (GameCommand order in new GameCommand[]
                 {
                     new NewtonThrustCommand(station.Id, station.StarSysDateTime.AddHours(1), new Vec3(10, 0, 0)),
                     new WarpToBodyCommand(station.Id, luna.Id),
                     new MoveToBodyCommand(station.Id, luna.Id),
                     new ChangeAltitudeCommand(station.Id, 9_000_000),
                 })
        {
            var result = translator.Translate(_player, station, order);
            Assert.That(result.Accepted, Is.False, order.GetType().Name);
            Assert.That(result.RejectionReason, Does.StartWith(Stations.CannotMove), order.GetType().Name);
        }
        // An order made in the engine is stopped as well.
        var circularise = CirculariseAction.CreateCommand(station);
        Assert.That(_game.OrderHandler.HandleOrder(circularise), Is.False);
        Assert.That(station.Blob<ActionQueueDB>().ActionList, Is.Empty);
    }

    // ---- into orbit ----

    [Test]
    public void AColonysDrydock_BuildsAndReleasesAStation_ThatNoGroundPadCouldLaunch()
    {
        var design = Saved("Yard", Shipyard());
        TestContext.Out.WriteLine($"with a 60 t drydock {design.MassPerUnit / 1000} t, {design.CrewReq} crew, {design.CrewBerths} bunks");
        Assert.That(design.MassPerUnit, Is.GreaterThan(SurfaceLimits.EarthCap_kg));
        _earth.AddComponent(Design("orbital-drydock", ("Slip Size", 600_000), ("Crew Size", 2000)));
        var dock = _earth.Blob<IndustryAbilityDB>().ProductionLines.Values.Single(l => l.Orbital);
        var ground = _earth.Blob<IndustryAbilityDB>().ProductionLines.Values.First(l => !l.Orbital && IndustryTools.IsShipyardLine(l));
        Assert.That(SurfaceLimits.OverSlip(_earth, ground, design.MassPerUnit));
        Assert.That(SurfaceLimits.OverSlip(_earth, dock, design.MassPerUnit), Is.False);
        Assert.That(IndustryTools.LineAccepts(dock, design));

        var job = new IndustryJob(_info, design.UniqueID);
        design.OnConstructionComplete(_earth, _earth.Blob<CargoStorageDB>(),
            _earth.Blob<IndustryAbilityDB>().ProductionLines.Single(l => l.Value == dock).Key, job, design);
        foreach (var pad in _earth.Blob<LaunchComplexDB>().Pads.Values)
            CargoTransferProcessor.AddRemoveCargoMass(_earth, Good(pad.LaunchFuel), 20_000_000);
        ColonyCrewPoolDB.Of(_earth).Add(_info.Species[0].Id, 1000);
        new LaunchComplexProcessor().ProcessEntity(_earth, 86400);

        Assert.That(dock.Hulls, Is.Empty);
        var station = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(Stations.IsStation);
        Assert.That(station.Blob<OrbitDB>().Parent, Is.EqualTo(_planet));
        Assert.That(ShipCrew.CrewAboard(station), Is.EqualTo(Math.Min(design.CrewReq, design.CrewBerths)), "crewed from the colony's pool");
        Assert.That(station.Blob<IndustryAbilityDB>().ProductionLines, Has.Count.EqualTo(2));
        Assert.That(station.Blob<IndustryAbilityDB>().ProductionLines.Values.All(l => l.Orbital));
        Assert.That(SurfaceLaunch.SurfaceBodyOf(station), Is.Null);
    }

    // ---- running ----

    [Test]
    public void AStation_FeedsItsCrewsLifeSupport_AndItsLines()
    {
        var design = Saved("Core", Core());
        var station = Deployed(design);
        var power = station.Blob<EnergyGenAbilityDB>();
        Assert.That(ShipCrew.LifeSupport(station), Is.GreaterThan(0));
        Assert.That(power.Demand, Is.EqualTo(ShipCrew.LifeSupportNeed(station)).Within(1e-6), "life support is must-run");

        double idle = power.AuxDemand;
        var storage = station.Blob<CargoStorageDB>();
        storage.AddCargoByUnit(Good("titanium"), 850);
        storage.AddCargoByUnit(Good("tungsten"), 200);
        var queued = new CommandTranslator(_game).Translate(_player, station,
            new QueueIndustryJobCommand(station.Id, LineId(station, _module), "zero-g-alloy", 5, false, false));
        Assert.That(queued.Accepted, queued.RejectionReason);
        Assert.That(power.AuxDemand - idle, Is.EqualTo(400).Within(1), "the line's 500 kW, up from a fifth of it");
        Assert.That(ColonyPowerProcessor.Satisfaction(station, PowerTier.Industry), Is.EqualTo(1).Within(1e-9));

        for (int day = 0; day < 5; day++)
            new IndustryProcessor().ProcessEntity(station, 86400);
        Assert.That(storage.GetUnitsStored(Good("zero-g-alloy"), false), Is.EqualTo(200), "100 points a day, 200 a batch");

        // Half the crew work at a quarter of the rate (F²), and with no power the lines stand still.
        long left = JobPoints(station);
        station.Blob<ShipCrewDB>().Aboard = (ShipCrew.SplitOf(station).Bridge + ShipCrew.SplitOf(station).Work / 2);
        new IndustryProcessor().ProcessEntity(station, 86400);
        Assert.That(left - JobPoints(station), Is.InRange(15, 35));
        left = JobPoints(station);
        power.LocalFuel = 0;
        power.EnergyStored[power.EnergyType.UniqueID] = 0;
        Assert.That(ColonyPowerProcessor.Satisfaction(station, PowerTier.Industry), Is.EqualTo(0));
        new IndustryProcessor().ProcessEntity(station, 86400);
        Assert.That(JobPoints(station), Is.EqualTo(left));
    }

    long JobPoints(Entity station) => IndustryTools.RemainingIndustryPoints(Line(station, _module).Jobs.Single());

    [Test]
    public void Cargo_MovesBothWaysBetweenTheColonyAndTheStation_AndToAShip()
    {
        var station = Deployed(Saved("Core", Core()));
        var ground = _earth.Blob<CargoStorageDB>();
        var hold = station.Blob<CargoStorageDB>();
        var steel = Good("structural-steel");
        ground.AddCargoByUnit(steel, 5000);
        CargoTransferProcessor.AddRemoveCargoMass(_earth, Good(SpaceportFuel.FuelIdOf(_earth)), 1_000_000);

        long before = ground.GetUnitsStored(steel, false);
        Move(_earth, station, steel, 1000);
        Assert.That(hold.GetUnitsStored(steel, false), Is.EqualTo(1000), "up by the Spaceport");
        Assert.That(ground.GetUnitsStored(steel, false), Is.EqualTo(before - 1000));
        Move(station, _earth, steel, 400);
        Assert.That(hold.GetUnitsStored(steel, false), Is.EqualTo(600), "and down again");

        var ship = ShipFactory.CreateShip(Tender(), _player, station.Blob<OrbitDB>().GetElements(), _planet, "Tender");
        Move(station, ship, steel, 600);
        Assert.That(ship.Blob<CargoStorageDB>().GetUnitsStored(steel, false), Is.EqualTo(600));
    }

    void Move(Entity from, Entity to, ICargoable item, long units)
    {
        var result = new CommandTranslator(_game).Translate(_player, from, new TransferCargoCommand(from.Id, to.Id, new[] { new CargoTransferItem(item.ID, units) }));
        Assert.That(result.Accepted, result.RejectionReason);
        var processor = new CargoTransferProcessor();
        for (int minute = 0; minute < 24 * 60; minute++)
            foreach (var end in new[] { from, to })
                if (end.TryGetDataBlob<CargoTransferDB>(out var transfer))
                    processor.ProcessEntity(transfer, 60);
    }

    /// <summary>A small ship: a bridge, a bunk, power and a hold.</summary>
    ShipDesign Tender()
    {
        Assert.That(Save("Tender", false, (_bridge, 1), (_battery, 1), (_hold, 1), (Design("steam-turbine-reactor", ("Mass", 2000)), 1)).Accepted);
        return _info.ShipDesigns.Values.Single(d => d.Name == "Tender");
    }

    // ---- its yard ----

    [Test]
    public void AStationsYard_ReleasesAHullIntoItsOrbit_WithNoPadOrFuel()
    {
        var station = Deployed(Saved("Yard", Shipyard()));
        var tender = Tender();
        var line = Line(station, _dock);
        Assert.That(SurfaceLimits.Slip_kg(station, line), Is.EqualTo(60_000));
        ColonyCrewPoolDB.Of(_earth).Add(_info.Species[0].Id, 100);
        tender.OnConstructionComplete(station, station.Blob<CargoStorageDB>(), LineId(station, _dock), new IndustryJob(_info, tender.UniqueID), tender);
        Assert.That(line.Hulls, Has.Count.EqualTo(1));
        Assert.That(LaunchComplexProcessor.HoldReason(station, tender.MassPerUnit, orbital: true), Is.Empty);

        new IndustryProcessor().ProcessEntity(station, 86400);

        Assert.That(line.Hulls, Is.Empty);
        var ship = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.Blob<ShipInfoDB>().Design == tender);
        var now = station.StarSysDateTime;
        var apart = OrbitMath.GetPosition(ship.Blob<OrbitDB>(), now) - OrbitMath.GetPosition(station.Blob<OrbitDB>(), now);
        Assert.That(apart.Length(), Is.LessThan(1000), "beside the station");
        Assert.That(ship.Blob<OrbitDB>().Parent, Is.EqualTo(_planet));
        Assert.That(_player.Blob<FleetDB>().Children, Does.Contain(ship));
        Assert.That(LocalConstructionProcessor.InTransferRange(station, ship), "so the yard can refit it");
    }

    [Test]
    public void AStationsYard_RefitsAShipBesideIt()
    {
        var station = Deployed(Saved("Yard", Shipyard()));
        var ship = ShipFactory.CreateShip(Tender(), _player, station.Blob<OrbitDB>().GetElements(), _planet, "Tender");
        var spare = new ComponentInstance(_battery);
        Assert.That(station.Blob<CargoStorageDB>().AddCargoByUnit(spare, 1), Is.EqualTo(1));
        var queued = new CommandTranslator(_game).Translate(_player, station,
            new QueueShipRefitCommand(station.Id, LineId(station, _dock), ship.Id, Array.Empty<int>(), new[] { spare.ID }));
        Assert.That(queued.Accepted, queued.RejectionReason);
        for (int day = 0; day < 60 && Line(station, _dock).Jobs.Count > 0; day++)
            new IndustryProcessor().ProcessEntity(station, 86400);
        Assert.That(Line(station, _dock).Jobs, Is.Empty);
        Assert.That(ship.Blob<ComponentInstancesDB>().AllComponents.Values.Count(c => c.Design == _battery), Is.EqualTo(2));
    }

    // ---- sector workshops ----

    /// <summary>The core with a sector's workshop in the module's place.</summary>
    (ComponentDesign, int)[] Workshop(ComponentDesign shop) => Core().Where(p => p.Item1 != _module).Append((shop, 1)).ToArray();

    void Know(params string[] recipes)
    {
        foreach (var id in recipes)
        {
            _info.Data.Unlock(id);
            ResearchProcessor.RegisterConstructableDesign(_info, _info.Data.CargoGoods.GetMaterial(id));
        }
    }

    CommandResult Queue(Entity station, ComponentDesign shop, string recipe, int batches = 1)
        => new CommandTranslator(_game).Translate(_player, station, new QueueIndustryJobCommand(station.Id, LineId(station, shop), recipe, batches, false, false));

    [TestCase("smelter-foundry", Sectors.Smelting)]
    [TestCase("electronics-fab", Sectors.Electronics)]
    [TestCase("precision-works", Sectors.Precision)]
    [TestCase("chemical-plant", Sectors.Chemical)]
    [TestCase("bio-lab", Sectors.Bio)]
    public void ASectorsWorkshop_GoesOnAStation_AsAZeroGLineOfItsSector(string templateId, string sector)
    {
        var shop = Design(templateId, ("Size", 1000));
        Assert.That(Save("Ship", false, Workshop(shop)).RejectionReason, Does.Contain("goes on a station"));
        var design = Saved("Workshop", Workshop(shop));
        Assert.That(design.IsValid);
        var line = Line(Deployed(design), shop);
        Assert.That(line.Orbital);
        Assert.That(line.Sector, Is.EqualTo(sector));
        Assert.That(Sectors.IsZeroGLine(line));

        _earth.AddComponent(shop);
        Assert.That(Line(_earth, shop).Orbital, Is.False, "the same workshop on the ground is a ground line");
    }

    [TestCase("dedicated-mine")]
    [TestCase("mantle-mine")]
    [TestCase("farm-site")]
    [TestCase("hydroponics")]
    [TestCase("shipyard")]
    [TestCase("refinery-site")]
    [TestCase("factory-site")]
    [TestCase("construction-yard")]
    [TestCase("munitions-plant")]
    [TestCase("research-lab")]
    public void AGroundFacility_StaysOffAStation(string templateId)
    {
        var facility = Design(templateId);
        Assert.That(Stations.IsStationFacility(facility), Is.False);
        Assert.That(Save("Grounded", true, Core().Append((facility, 1)).ToArray()).RejectionReason, Does.Contain("stands on a colony's ground"));
    }

    [Test]
    public void AStationsFab_MakesOrdinaryBonusAndZeroGGoods()
    {
        Know("power-harness", "electronics", "control-unit", "zero-g-crystal", "zero-g-optics", "casimir-lattice");
        var fab = Design("electronics-fab", ("Size", 1000));
        var station = Deployed(Saved("Fab", Workshop(fab)));
        _earth.AddComponent(fab);
        Assert.That(Queue(_earth, fab, "zero-g-crystal").RejectionReason, Does.Contain("Only a zero-G line"));

        var storage = station.Blob<CargoStorageDB>();
        foreach (var id in new[] { "copper", "plastic", "aluminium", "silicon", "rare-earth-elements", "titanium", "tungsten", "electronics" })
            storage.AddCargoByUnit(Good(id), 2000);
        long Made(string recipe)
        {
            var queued = Queue(station, fab, recipe);
            Assert.That(queued.Accepted, queued.RejectionReason);
            long had = storage.GetUnitsStored(Good(recipe), false);
            for (int day = 0; day < 60 && Line(station, fab).Jobs.Count > 0; day++)
                new IndustryProcessor().ProcessEntity(station, 86400);
            Assert.That(Line(station, fab).Jobs, Is.Empty, recipe);
            return storage.GetUnitsStored(Good(recipe), false) - had;
        }
        Assert.That(Made("power-harness"), Is.EqualTo(100), "ordinary work");
        Assert.That(Made("control-unit"), Is.EqualTo(102), "bonus: half the 5 kg of scrap is more product");
        Assert.That(Made("zero-g-crystal"), Is.EqualTo(100));
        Assert.That(Made("casimir-lattice"), Is.EqualTo(100), "from the crystal it has just made");
        Assert.That(Made("zero-g-crystal"), Is.EqualTo(100));
        Assert.That(Made("zero-g-optics"), Is.EqualTo(100), "another sector's, at half speed");
    }

    [Test]
    public void AWorkshopPutBackOnItsStation_IsStillInOrbit()
    {
        var smelter = Design("smelter-foundry", ("Size", 1000));
        var station = Deployed(Saved("Smelter", Workshop(smelter)));
        // What a refit does with a part it could not stow.
        var part = station.Blob<ComponentInstancesDB>().AllComponents.Values.Single(c => c.Design == smelter);
        station.RemoveComponent(part);
        Assert.That(station.Blob<IndustryAbilityDB>().ProductionLines, Is.Empty);
        station.AddComponent(part);
        Assert.That(Line(station, smelter).Orbital);
        Assert.That(Line(station, smelter).Sector, Is.EqualTo(Sectors.Smelting));
    }

    // ---- save and load ----

    [Test]
    public void AWorkshopsLineAndZeroGJobs_ComeBackFromASave()
    {
        Know("control-unit", "power-harness", "zero-g-crystal");
        var fab = Design("electronics-fab", ("Size", 1000));
        var station = Deployed(Saved("Fab", Workshop(fab)));
        foreach (var recipe in new[] { "zero-g-crystal", "control-unit", "power-harness" })
            Assert.That(Queue(station, fab, recipe).Accepted, recipe);

        var loaded = Game.Load(Game.Save(_game));
        var back = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(Stations.IsStation);
        var line = back.Blob<IndustryAbilityDB>().ProductionLines[LineId(station, fab)];
        Assert.That(line.Orbital);
        Assert.That(line.Sector, Is.EqualTo(Sectors.Electronics));
        Assert.That(line.Jobs.Select(j => j.ZeroG), Is.EqualTo(new[] { Sectors.ZeroGRequired, Sectors.ZeroGBonus, null }));
        var info = loaded.Factions[_player.Id].Blob<FactionInfoDB>();
        Assert.That(line.Jobs.All(j => IndustryTools.LineAccepts(line, info.IndustryDesigns[j.ItemGuid])));
        Assert.That(Sectors.PointFactor(line, info.IndustryDesigns["control-unit"]), Is.EqualTo(1.5 * 1.25));
    }

    [Test]
    public void AStation_ComesBackFromASave_AndGoesOnWorking()
    {
        var design = Saved("Yard", Shipyard());
        var station = Deployed(design);
        var storage = station.Blob<CargoStorageDB>();
        storage.AddCargoByUnit(Good("titanium"), 850);
        storage.AddCargoByUnit(Good("tungsten"), 200);
        var queued = new CommandTranslator(_game).Translate(_player, station,
            new QueueIndustryJobCommand(station.Id, LineId(station, _module), "zero-g-alloy", 5, false, false));
        Assert.That(queued.Accepted, queued.RejectionReason);

        var loaded = Game.Load(Game.Save(_game));
        var back = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(Stations.IsStation);
        Assert.That(back.Blob<ShipInfoDB>().Design.MassPerUnit, Is.EqualTo(design.MassPerUnit));
        var lines = back.Blob<IndustryAbilityDB>().ProductionLines;
        Assert.That(lines.Keys, Is.EquivalentTo(station.Blob<IndustryAbilityDB>().ProductionLines.Keys));
        Assert.That(lines.Values.All(l => l.Orbital));
        Assert.That(lines[LineId(station, _module)].Jobs.Single().ZeroG, Is.EqualTo(Sectors.ZeroGRequired));
        Assert.That(back.Blob<EnergyGenAbilityDB>().PriorityOrder, Is.EqualTo(station.Blob<EnergyGenAbilityDB>().PriorityOrder));
        for (int day = 0; day < 3; day++)
            new IndustryProcessor().ProcessEntity(back, 86400);
        var info = loaded.Factions[_player.Id].Blob<FactionInfoDB>();
        Assert.That(back.Blob<CargoStorageDB>().GetUnitsStored(info.Data.CargoGoods.GetAny("zero-g-alloy")!, false), Is.EqualTo(100));
    }

    /// <summary>A station has a model of its own on the map and in the designer: a ring for its quarters, a cradle for its drydock.</summary>
    [Test]
    public void AStation_LooksLikeAStation()
    {
        var core = Saved("Core", Core());
        var yard = Saved("Yard", Shipyard());
        var data = _game.StartingGameData;
        core.GetOrCreateLayout(data);
        yard.GetOrCreateLayout(data);
        var model = ShipMapModels.Of(core, data)!;
        foreach (var kind in new[] { ExternalPartKind.Habitat, ExternalPartKind.Truss, ExternalPartKind.Cargo, ExternalPartKind.Reactor, ExternalPartKind.Radiator, ExternalPartKind.Sensor })
            Assert.That(model.Fine.Parts, Does.Contain((byte)kind), kind.ToString());
        Assert.That(model.Fine.Points.All(float.IsFinite));
        Assert.That(model.Fine.Parts, Does.Not.Contain(ShipMapModel.Hull), "no lofted hull");
        Assert.That(model.Coarse.TriangleCount, Is.LessThan(model.Fine.TriangleCount));
        double Nose(ShipMapModel m) => Enumerable.Range(0, m.Fine.Points.Length / 3).Max(i => m.Fine.Points[3 * i]);
        Assert.That(Nose(ShipMapModels.Of(yard, data)!), Is.GreaterThan(Nose(model) + 5), "the cradle stands out ahead");
        var fab = Saved("Fab", Workshop(Design("electronics-fab", ("Size", 1000))));
        fab.GetOrCreateLayout(data);
        Assert.That(ShipMapModels.Of(fab, data)!.Fine.Parts, Does.Contain((byte)ExternalPartKind.Sensor), "a sector's workshop stands on an arm like a module");
        TestContext.Out.WriteLine($"core {model.Coarse.TriangleCount} / {model.Fine.TriangleCount} triangles");
    }
}
