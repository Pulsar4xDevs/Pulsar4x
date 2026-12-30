using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Launch Pad merged into Spaceport (1219): the standalone Launch Complex is gone. A site-built Spaceport's launch pads
/// launch the colony's finished shipyard hulls (and its launch queue) as well as flying cargo: one ship pad per Launch
/// Pad, each lifting by the cargo rockets' own curve (100 t with the stock design, what the old Launch Complex took),
/// burning the design's Launch Fuel. The Prefab Spaceport stays cargo-only.
/// </summary>
[TestFixture]
public class SpaceportShipLaunchTests
{
    Game _game = null!;
    Entity _player = null!;
    StarSystem _sol = null!;
    Entity _planet = null!;
    Entity _earth = null!;
    FactionInfoDB _info = null!;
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
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        _info.Species.Add(species);
        _planet = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        _earth = ColonyFactory.CreateFromBlueprint(_game, _player, species, _sol, _planet, store.Colonies["colony-earth"]);
    }

    ComponentDesign Design(string templateId, params (string Key, double Value)[] properties)
    {
        _info.Data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "launch-test-" + (++_designs),
            Name = "Launch Test " + _designs,
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property { Key = p.Key, Value = new JValue(p.Value) }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_player, _info.Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    LaunchComplexDB Launch => _earth.TryGetDataBlob<LaunchComplexDB>(out var launchComplexDB) ? launchComplexDB : throw new KeyNotFoundException(nameof(LaunchComplexDB));

    IndustryAbilityDB.ProductionLine Yard
        => (_earth.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB) ? industryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB))).ProductionLines.Values.First(l => l.IndustryTypeRates.ContainsKey("ship-assembly"));

    ICargoable Rp1 => _info.Data.CargoGoods.GetAny("rp-1")!;

    double Rp1Kg() => (_earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetMassStored(Rp1, false);

    List<Entity> ShipsNamed(string name)
        => _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(_player.Id) == name).ToList();

    // ---- the Spaceport design ----

    [TestCase(10_000, 64_600)]
    [TestCase(14_000, 100_000)]
    [TestCase(18_000, 100_000)]
    public void SiteSpaceport_LaunchesShips_ByItsRatedDeltaV_OnePadPerLaunchPad(int ratedDv, double tonnage)
    {
        var port = Design("spaceport", ("Launch Pads", 4), ("Rated Delta-v", ratedDv));
        Assert.That(port.TryGetAttribute<LaunchComplexAtb>(out var launch), Is.True, "a site-built Spaceport launches ships");
        Assert.That(launch!.MaxTonnage, Is.EqualTo(tonnage).Within(100));
        Assert.That(launch.PadCount, Is.EqualTo(4));
        Assert.That(launch.LaunchFuel, Is.EqualTo("rp-1"), "the template's default launch fuel");
        Assert.That(port.TryGetAttribute<CargoTransferAtb>(out _), Is.True, "and still moves cargo");

        var six = Design("spaceport", ("Launch Pads", 6), ("Rated Delta-v", ratedDv)).GetAttribute<LaunchComplexAtb>();
        Assert.That(six.PadCount, Is.EqualTo(6), "ship pads scale with the Spaceport's Launch Pads");
        Assert.That(launch.AtbDescription(), Does.Contain("4 pads").And.Contain("rp-1"));
    }

    [Test]
    public void DefaultSpaceport_LiftsAtLeastWhatTheOldLaunchComplexDid()
    {
        var launch = _info.ComponentDesigns["default-design-spaceport"].GetAttribute<LaunchComplexAtb>();
        Assert.That(launch.MaxTonnage, Is.GreaterThanOrEqualTo(100_000), "the old Launch Complex default: 100 t");
        Assert.That(launch.PadCount, Is.EqualTo(4));
        Assert.That(launch.LaunchFuel, Is.EqualTo("rp-1"));

        var freighter = _info.ShipDesigns["default-ship-design-freighter"];
        Assert.That(freighter.MassPerUnit, Is.LessThanOrEqualTo(launch.MaxTonnage), "ISS Hermes fits a pad");
    }

    // ---- Earth's pads ----

    [Test]
    public void Earth_GetsItsShipPadsFromItsSpaceport_AndTheStartingLaunchQueue()
    {
        if (!_earth.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var port = componentInstancesDB.ComponentsByDesign["default-design-spaceport"].Single();
        Assert.That(Launch.Pads.Keys, Is.EquivalentTo(Enumerable.Range(0, 4).Select(i => LaunchComplexAtb.PadKey(port.UniqueID, i))));
        Assert.That(Launch.Pads.Values.Select(p => p.MaxTonnage), Is.All.EqualTo(100_000));
        Assert.That(Launch.Pads.Values.Select(p => p.LaunchFuel), Is.All.EqualTo("rp-1"));
        Assert.That(Launch.LaunchQueue.Select(e => e.ShipName), Does.Contain("ISS Hermes"));

        var view = new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<IndustryView>()!;
        Assert.That(view.Pads, Has.Count.EqualTo(4));
        Assert.That(view.Pads.Select(p => p.MaxTonnage), Is.All.EqualTo(100_000));
    }

    [Test]
    public void InstallingAndRemovingASpaceport_AddsAndTakesAwayItsPads()
    {
        var port = new ComponentInstance(Design("spaceport", ("Launch Pads", 2), ("Rated Delta-v", 14_000)));
        _earth.AddComponent(port);
        Assert.That(Launch.Pads, Has.Count.EqualTo(6));
        Assert.That(Launch.Pads.Where(kv => kv.Key.StartsWith(port.UniqueID)).Select(kv => kv.Value.MaxTonnage), Is.EqualTo(new long[] { 100_000, 100_000 }));

        _earth.RemoveComponent(port);
        Assert.That(Launch.Pads, Has.Count.EqualTo(4));
        Assert.That(Launch.Pads.Keys.Any(k => k.StartsWith(port.UniqueID)), Is.False);
    }

    [Test]
    public void Spaceport_LaunchesAFinishedYardHull_BurningRp1_AndHoldsOneOverItsTonnage()
    {
        Launch.LaunchQueue.Clear(); // only yard hulls this time
        var freighter = _info.ShipDesigns["default-ship-design-freighter"];
        Yard.Hulls.Clear();
        Yard.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = freighter.UniqueID, Name = "Yard Test", Mass = freighter.MassPerUnit });
        Yard.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = freighter.UniqueID, Name = "Too Heavy", Mass = 100_001 });
        Assert.That(LaunchComplexProcessor.HoldReason(_earth, freighter.MassPerUnit), Is.Empty, "a free pad with fuel");
        Assert.That(LaunchComplexProcessor.HoldReason(_earth, 100_001), Is.EqualTo(LaunchComplexProcessor.OverTonnage));

        double cost = SpaceportFuel.ShipLaunchFuel_kg(_earth, _planet, freighter.MassPerUnit, 0, "rp-1");
        double rp1 = Rp1Kg();
        Assert.That(rp1, Is.GreaterThan(cost));

        new LaunchComplexProcessor().ProcessEntity(_earth, 0);

        Assert.That(ShipsNamed("Yard Test"), Has.Count.EqualTo(1), "the Spaceport put the hull in orbit");
        Assert.That(ShipsNamed("Too Heavy"), Is.Empty);
        Assert.That(Yard.Hulls.Select(h => h.Name), Is.EqualTo(new[] { "Too Heavy" }), "over the pads' 100 t, it waits on the yard");
        Assert.That(Rp1Kg(), Is.EqualTo(rp1 - cost).Within(Rp1.MassPerUnit + 1), "the launch burned RP-1");
    }

    /// <summary>The date and ship a pad shows are what the next daily run launches; a pad with nothing due shows none.</summary>
    [Test]
    public void NextLaunch_IsWhatTheNextRunSendsUp()
    {
        var freighter = _info.ShipDesigns["default-ship-design-freighter"];
        Yard.Hulls.Clear();
        Yard.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = freighter.UniqueID, Name = "Too Heavy", Mass = 100_001 });
        Yard.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = freighter.UniqueID, Name = "Yard Test", Mass = freighter.MassPerUnit });
        var run = _sol.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(LaunchComplexDB)];
        Assert.That(run, Is.Not.Null.And.GreaterThanOrEqualTo(_earth.StarSysDateTime));

        var pads = new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<IndustryView>()!.Pads;
        var due = pads.Where(p => p.NextLaunch != null).ToList();
        Assert.That(due.Select(p => p.NextLaunch), Is.All.EqualTo(run));
        var names = due.SelectMany(p => p.NextShipName.Split(", ")).ToList();
        Assert.That(names, Does.Contain("ISS Hermes").And.Contain("Yard Test").And.Not.Contain("Too Heavy"));
        Assert.That(due, Has.Count.LessThan(pads.Count), "a pad with no ship due has no date");

        new LaunchComplexProcessor().ProcessEntity(_earth, 0);
        foreach (var name in names)
            Assert.That(ShipsNamed(name), Has.Count.EqualTo(1), name);
        Assert.That(Yard.Hulls.Select(h => h.Name), Is.EqualTo(new[] { "Too Heavy" }));
        Assert.That(LaunchComplexProcessor.NextLaunches(_earth), Is.Empty, "only the hull over the tonnage is left");
    }

    [Test]
    public void NextLaunch_HasNoDate_WithoutTheFuel()
    {
        Assert.That(LaunchComplexProcessor.NextLaunches(_earth), Is.Not.Empty);
        CargoTransferProcessor.AddRemoveCargoMass(_earth, Rp1, -Rp1Kg());
        Assert.That(LaunchComplexProcessor.NextLaunches(_earth), Is.Empty);
    }

    /// <summary>A Spaceport rated for a light world is cheap, but its rockets do not reach low orbit from Earth: no ship goes up on it.</summary>
    [Test]
    public void Spaceport_RatedTooLowForTheClimb_HoldsItsShips()
    {
        if (!_earth.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        foreach (var port in instances.ComponentsByDesign["default-design-spaceport"].ToList())
            _earth.RemoveComponent(port);
        _earth.AddComponent(new ComponentInstance(Design("spaceport", ("Launch Pads", 1), ("Rated Delta-v", 2000))));
        var freighter = _info.ShipDesigns["default-ship-design-freighter"];
        Yard.Hulls.Clear();
        Yard.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = freighter.UniqueID, Name = "Too Far", Mass = freighter.MassPerUnit });

        Assert.That(LaunchComplexProcessor.HoldReason(_earth, freighter.MassPerUnit), Is.EqualTo(LaunchComplexProcessor.OutOfReach));
        new LaunchComplexProcessor().ProcessEntity(_earth, 0);
        Assert.That(ShipsNamed("Too Far"), Is.Empty);
        Assert.That(Yard.Hulls, Has.Count.EqualTo(1));
    }

    // ---- the Prefab Spaceport ----

    [Test]
    public void PrefabSpaceport_StaysCargoOnly_AndCannotLaunchHulls()
    {
        var stock = _info.ComponentDesigns["default-design-planetary-spaceport-crate"];
        Assert.That(stock.TryGetAttribute<CargoTransferAtb>(out _), Is.True, "it moves cargo");
        Assert.That(stock.TryGetAttribute<LaunchComplexAtb>(out _), Is.False, "it does not launch ships");
        var big = Design("planetary-spaceport-crate", ("Cargo Transfer Rate", 100), ("Transfer Range", 12000));
        Assert.That(big.TryGetAttribute<LaunchComplexAtb>(out _), Is.False, "whatever its size");
        Assert.That(_info.Data.ComponentTemplates["planetary-spaceport-crate"].Properties.Any(p => p.AttributeType?.Contains("LaunchComplexAtb") == true), Is.False);

        // Earth without its site-built Spaceport's pads, and a prefab installed: still no pad.
        if (!_earth.TryGetDataBlob<ComponentInstancesDB>(out var earthComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        foreach (var port in earthComponentInstancesDB.ComponentsByDesign["default-design-spaceport"].ToList())
            _earth.RemoveComponent(port);
        Assert.That(_earth.HasDataBlob<LaunchComplexDB>(), Is.False);
        _earth.AddComponent(stock);
        Assert.That(_earth.HasDataBlob<LaunchComplexDB>(), Is.False, "a Prefab Spaceport gives no launch pad");

        var freighter = _info.ShipDesigns["default-ship-design-freighter"];
        Yard.Hulls.Clear();
        Yard.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = freighter.UniqueID, Name = "Grounded", Mass = freighter.MassPerUnit });
        Assert.That(LaunchComplexProcessor.HoldReason(_earth, freighter.MassPerUnit), Is.EqualTo(LaunchComplexProcessor.NoFreePad));
        new LaunchComplexProcessor().ProcessManager(_sol, 0);
        Assert.That(ShipsNamed("Grounded"), Is.Empty);
        Assert.That(Yard.Hulls, Has.Count.EqualTo(1));
        var view = new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<IndustryView>()!;
        Assert.That(view.Pads, Is.Empty);
    }

    // ---- the standalone Launch Complex is gone ----

    [Test]
    public void StandaloneLaunchComplex_IsGone_OnlyTheSiteSpaceportLaunchesShips()
    {
        Assert.That(_info.Data.ComponentTemplates.Keys.Concat(_info.Data.LockedComponentTemplates.Keys), Does.Not.Contain("launch-complex"));
        Assert.That(_info.ComponentDesigns.Keys, Does.Not.Contain("default-design-launch-complex"));
        var launchers = _info.Data.ComponentTemplates.Values.Concat(_info.Data.LockedComponentTemplates.Values)
            .Where(t => t.Properties.Any(p => p.AttributeType?.Contains("LaunchComplexAtb") == true))
            .Select(t => t.UniqueID);
        Assert.That(launchers, Is.EquivalentTo(new[] { "spaceport" }));

        // Every scenario colony that installs a Spaceport names designs that exist; none names the old Launch Complex.
        if (!_earth.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var installed = componentInstancesDB.ComponentsByDesign.Keys;
        Assert.That(installed, Does.Not.Contain("default-design-launch-complex"));
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void Scenario_LoadsCleanly_AndEarthLaunchesFromItsSpaceport(string scenarioId)
    {
        ModsState.RefreshModsList("Data");
        var paths = new List<string> { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path };
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenarioId);
        Assert.That(store.ComponentTemplates.Keys, Does.Not.Contain("launch-complex"));
        Assert.That(store.ComponentDesigns.Keys, Does.Not.Contain("default-design-launch-complex"));
        foreach (var colony in store.Colonies.Values)
        {
            var named = (colony.StartingItems ?? new List<string>())
                .Concat(colony.ComponentDesigns ?? new List<string>())
                .Concat((colony.Installations ?? new List<ColonyBlueprint.StartingItemBlueprint>()).Select(i => i.Id ?? ""));
            Assert.That(named, Has.None.Contains("launch-complex"), colony.Name);
        }

        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(
            ModManifestPaths: paths,
            FactionName: "United Earth Corp",
            FactionAbbreviation: "UEC",
            SpeciesId: catalog.Species.First().Id,
            ColonyId: catalog.Colonies.First().Id,
            SystemId: systems.First().Id,
            BodyId: systems.First().StartingBodies.First().Id,
            EnabledSystems: systems.Select(s => s.Id).ToList(),
            MaxSystems: 10,
            MasterSeed: 12345678,
            StartingFunds: 100_000_000,
            EleStart: true,
            SMPassword: "",
            PlayerPassword: "");
        var created = GameLifecycle.CreateGameCore(store, request);
        Assert.That(created, Is.Not.Null);
        var (game, faction) = (created!.Value.game, created.Value.faction);

        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
        var earth = colonies.Single(c => c.FactionOwnerID == faction.Id
            && (c.TryGetDataBlob<ComponentInstancesDB>(out var cComponentInstancesDB) ? cComponentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).ComponentsByDesign.ContainsKey("default-design-spaceport"));
        Assert.That(earth.TryGetDataBlob<LaunchComplexDB>(out var launch), Is.True, "Earth's Spaceport gives it launch pads");
        Assert.That(launch!.Pads, Has.Count.EqualTo(4));
        Assert.That(launch.Pads.Values.Select(p => p.MaxTonnage), Is.All.GreaterThanOrEqualTo(100_000));

        // Every colony with a site-built Spaceport (the NPC blocs too) can launch ships; none has a Launch Complex.
        foreach (var colony in colonies)
        {
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var designs = colonyComponentInstancesDB.ComponentsByDesign.Keys.ToList();
            Assert.That(designs, Does.Not.Contain("default-design-launch-complex"));
            if (designs.Contains("default-design-spaceport"))
                Assert.That(colony.HasDataBlob<LaunchComplexDB>(), Is.True, (colony.TryGetDataBlob<NameDB>(out var colonyNameDB) ? colonyNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName);
        }
    }
}
