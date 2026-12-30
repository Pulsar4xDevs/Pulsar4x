using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Orbits;
using Pulsar4X.Components;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// The Early Tech Start scenario, driven through the same host calls as the New Game wizard:
/// scan the mods folder, load the base mod plus the scenario, take the catalog defaults, create the game.
/// </summary>
[TestFixture]
public class EarlyTechStartTests
{
    private const string BaseMod = "Pulsar4x";
    private const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    private const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    private const string EarlyColony = "colony-early-earth";

    private static ModsState.ModMetaData Mod(string name)
        => ModsState.AvailableMods.Single(m => m.Mod.ModName == name);

    private static List<string> TickedPaths(params string[] names) => names.Select(n => Mod(n).Path).ToList();

    private static (Game game, Entity faction) StartGameLikeTheMenu(string? scenarioId = null)
    {
        ModsState.RefreshModsList("Data");
        var paths = TickedPaths(BaseMod);

        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenarioId);
        var catalog = GameLifecycle.BuildCatalog(store);

        // The wizard's defaults: first species, first colony, every startable system, first body.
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

        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        return (result!.Value.game, result.Value.faction);
    }

    [Test]
    public void NoShippedMod_HasTheRemovedEarlyTechStartNamespace()
    {
        ModsState.RefreshModsList("Data");

        Assert.That(ModsState.AvailableMods.Select(m => m.Mod.Namespace),
            Does.Not.Contain("Pulsar4x.EarlyTechStart"));
        Assert.That(ModsState.AvailableMods.Select(m => m.Mod.ModName),
            Does.Not.Contain("Early Tech Start"));
    }

    [Test]
    public void BaseMod_IncludesTheFourEarlyTechs()
    {
        var loader = new ModLoader();
        var store = new ModDataStore();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);

        foreach (var id in new[]
        {
            "tech-early-nuclear-power",
            "tech-early-directed-energy", "tech-early-warp-drive",
            "tech-nuclear-theory", "tech-nuclear-engines",
            "tech-gravitic-theory", "tech-spacetime-metric-theory"
        })
            Assert.That(store.Techs, Does.ContainKey(id), id);
        // The old gate nodes are gone: a scenario lists the techs it opens itself.
        Assert.That(store.Techs, Does.Not.ContainKey("tech-early-technology"));
        Assert.That(store.Techs, Does.Not.ContainKey("tech-modern-technology"));
    }

    [Test]
    public void DependentModAlone_PullsInTheRequiredModFirst()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p4x-mod-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var manifest = Path.Combine(dir, "modInfo.json");
            File.WriteAllText(manifest,
                "{\"ModName\":\"Dependent\",\"Namespace\":\"dependent\",\"Dependencies\":[\"Pulsar4x\"],\"DataFiles\":[]}");

            ModsState.RefreshModsList("Data");
            var available = ModsState.AvailableMods.Select(m => m.Path).Concat(new[] { manifest }).ToList();
            var store = GameLifecycle.LoadModStore(new[] { manifest }, available);

            Assert.That(store.ModManifests.Select(m => m.Namespace),
                Is.EqualTo(new[] { "Pulsar4x", "dependent" }));
            Assert.That(store.ComponentTemplates, Does.ContainKey("dedicated-mine"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void LoadOrderFollowsDependenciesNotTheOrderPathsAreGiven()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p4x-mod-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var manifest = Path.Combine(dir, "modInfo.json");
            File.WriteAllText(manifest,
                "{\"ModName\":\"Dependent\",\"Namespace\":\"dependent\",\"Dependencies\":[\"Pulsar4x\"],\"DataFiles\":[]}");

            ModsState.RefreshModsList("Data");
            var basePath = Mod(BaseMod).Path;
            var available = ModsState.AvailableMods.Select(m => m.Path).Concat(new[] { manifest }).ToList();
            var store = GameLifecycle.LoadModStore(new[] { manifest, basePath }, available);

            Assert.That(store.ModManifests.Select(m => m.Namespace).ToList(),
                Is.EqualTo(new[] { "Pulsar4x", "dependent" }));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void LoadingAModDirectlyWithoutItsDependency_Throws()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p4x-mod-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var manifest = Path.Combine(dir, "modInfo.json");
            File.WriteAllText(manifest,
                "{\"ModName\":\"Dependent\",\"Namespace\":\"dependent\",\"Dependencies\":[\"Pulsar4x\"],\"DataFiles\":[]}");

            var loader = new ModLoader();
            var store = new ModDataStore();

            var ex = Assert.Throws<System.InvalidOperationException>(
                () => loader.LoadModManifest(manifest, store));

            Assert.That(ex!.Message, Does.Contain("Pulsar4x"));
            Assert.That(store.Colonies, Is.Empty);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void MissingDependency_ReportsWhichModIsMissing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p4x-mod-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var manifest = Path.Combine(dir, "modInfo.json");
            File.WriteAllText(manifest,
                "{\"ModName\":\"Orphan\",\"Namespace\":\"orphan\",\"Dependencies\":[\"nowhere\"],\"DataFiles\":[]}");

            var ex = Assert.Throws<FileNotFoundException>(
                () => GameLifecycle.LoadModStore(new[] { manifest }, new[] { manifest }));

            Assert.That(ex!.Message, Does.Contain("orphan").And.Contain("nowhere"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void RemoveOfAnIdThatIsNotLoaded_DoesNotAddAStubBlueprint()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p4x-mod-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "data.json"),
                "[{\"Type\":\"Colony\",\"Operation\":\"Remove\",\"Payload\":{\"UniqueID\":\"colony-ghost\"}}]");
            var manifest = Path.Combine(dir, "modInfo.json");
            File.WriteAllText(manifest,
                "{\"ModName\":\"Remover\",\"Namespace\":\"remover\",\"DataFiles\":[\"data.json\"]}");

            var store = GameLifecycle.LoadModStore(new[] { manifest }, new[] { manifest });

            Assert.That(store.Colonies, Does.Not.ContainKey("colony-ghost"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void StartingConfigurationList_OffersOnlyTheEarlyEarthStart()
    {
        ModsState.RefreshModsList("Data");

        var store = GameLifecycle.LoadModStore(
            TickedPaths(BaseMod), ModsState.AvailableMods.Select(m => m.Path), EarlyTech);
        var catalog = GameLifecycle.BuildCatalog(store);

        Assert.That(catalog.Colonies.Select(c => c.Id), Is.EqualTo(new[] { EarlyColony }));
        Assert.That(store.Factions, Is.Empty);
    }

    [Test]
    public void EarlyTech_ReusesTheWarpTechStartComponentDesignsAndTemplates()
    {
        ModsState.RefreshModsList("Data");
        var store = GameLifecycle.LoadModStore(
            TickedPaths(BaseMod), ModsState.AvailableMods.Select(m => m.Path), EarlyTech);

        var colony = store.Colonies[EarlyColony];
        foreach (var id in colony.ComponentDesigns!)
            Assert.That(store.ComponentDesigns, Does.ContainKey(id), id);
        foreach (var installation in colony.Installations!)
            Assert.That(store.ComponentDesigns, Does.ContainKey(installation.Id), installation.Id);
    }

    [Test]
    public void NewGameWithEarlyMod_HasTheCompanyAndThreeEarlyBlocsOnEarth_AndLunaConcordOnLuna()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);

        var colonies = game.Systems
            .SelectMany(system => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .ToList();

        // Multi-faction phase 0: the early company plus the three early bloc variants on Earth, no modern leftovers.
        // Luna Concord returned to Early Tech in c5c0a5d9c, on Luna.
        Assert.That(colonies, Has.Count.EqualTo(5));
        Assert.That(colonies.Select(c => ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName),
            Is.EquivalentTo(new[] { "Earth", "Earth", "Earth", "Earth", "Luna" }));
        Assert.That((colonies.Single(c => ((c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var planetEntityNameDB) ? planetEntityNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna").TryGetDataBlob<NameDB>(out var nameDB2) ? nameDB2 : throw new KeyNotFoundException(nameof(NameDB))).DefaultName, Is.EqualTo("Luna Concord"));
        var colony = colonies.Single(c => c.FactionOwnerID == faction.Id);
        if (!colony.TryGetDataBlob<NameDB>(out var colonyNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(colonyNameDB.GetName(faction.Id), Does.Contain("Earth"));

        var blocNames = game.Factions.Values.Where(f => f.Id != faction.Id
                && colonies.Any(c => c.FactionOwnerID == f.Id
                    && ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB2) ? colonyInfoDB2 : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB3) ? nameDB3 : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth"))
            .Select(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName);
        Assert.That(blocNames, Is.EquivalentTo(new[] { "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" }));
    }

    [Test]
    public void NewGameWithEarlyMod_BuildsTheFacilitiesAndStocksTheWarehouse()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);
        var colony = game.Systems
            .SelectMany(system => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.FactionOwnerID == faction.Id);

        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var installations = componentInstancesDB.ComponentsByDesign.Keys.ToList();
        foreach (var id in new[] { "default-design-start-iron-mine", "default-design-refinery-site", "default-design-factory-site",
                     "default-design-shipyard", "default-design-research-lab", "default-design-city-hall" })
            Assert.That(installations, Does.Contain(id), id);
        Assert.That(installations, Does.Not.Contain("default-design-auto-mine"));
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var byDesign = colonyComponentInstancesDB.ComponentsByDesign;
        Assert.That(byDesign["default-design-factory-site"], Has.Count.EqualTo(2), "two installed factories in a fresh Earth start");
        Assert.That(byDesign["default-design-refinery-site"], Has.Count.EqualTo(1), "one installed refinery in a fresh Earth start");
        Assert.That(byDesign["default-design-city-hall"], Has.Count.EqualTo(1), "one City Hall, with the logistics office in it");
        if (!colony.TryGetDataBlob<Pulsar4X.Logistics.LogiBaseDB>(out var logistics)) throw new KeyNotFoundException(nameof(Pulsar4X.Logistics.LogiBaseDB));
        Assert.That(logistics.Capacity, Is.EqualTo(20));
        Assert.That(byDesign["default-design-local-construction-site-2"], Has.Count.EqualTo(5), "five site construction offices, level 2");
        Assert.That(byDesign["default-design-research-lab"], Has.Count.EqualTo(1), "one installed research lab in a fresh Earth start");
        Assert.That(installations, Does.Not.Contain("default-design-colony-admin-prefab"));
        Assert.That(installations, Does.Not.Contain("default-design-local-construction"));

        Assert.That(installations, Does.Not.Contain("default-design-factory"));
        Assert.That(installations, Does.Not.Contain("default-design-refinery"));

        // Early Tech shares the Warp Tech yard: an 85 t slip (Jon's call, 2026-11-15).
        if (!colony.TryGetDataBlob<Pulsar4X.Industry.IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Industry.IndustryAbilityDB));
        var yard = industryAbilityDB.ProductionLines.Values
            .Single(line => line.IndustryTypeRates.ContainsKey("ship-assembly"));
        Assert.That(yard.MaxVolume, Is.EqualTo(85000));

        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!faction.TryGetDataBlob<FactionTechDB>(out var tech)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var ship = game.Systems.SelectMany(system => system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.FactionOwnerID == faction.Id);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        // Early Tech tutorial 1219: Starship I starts with no cargo hold; the tutorial has the player design one in. The crates
        // below are measured against that 1000 m³ Cargo Hold on its own.
        Assert.That(cargo.TypeStores.ContainsKey("general-storage"), Is.False);
        var hold = new CargoStorageDB("general-storage", 1000);

        foreach (var id in new[] { "factory", "refinery", "factory-site", "admin-complex-prefab", "planetary-spaceport-crate" })
        {
            var designer = new ComponentDesigner(info.Data.ComponentTemplates[id], info.Data, tech);
            if (designer.ComponentDesignProperties.TryGetValue("Size", out var size))
            {
                size.SetMin();
                size.SetMax();
                Assert.That(size.Value, Is.InRange(size.MinValue, size.MaxValue), id);
            }
            if (id == "factory-site") continue; // Site-built facilities are not freight.

            // Each design fits individually in an EMPTY bay, not all designs together.
            var stock = info.ComponentDesigns[id == "admin-complex-prefab" ? "default-design-colony-admin-prefab" : "default-design-" + id];
            foreach (var design in new[] { designer.CreateDesign(faction), stock })
            {
                Assert.That(design.VolumePerUnit, Is.GreaterThan(0).And.LessThanOrEqualTo(1000), id);
                Assert.That(hold.GetFreeUnitSpace(design), Is.GreaterThanOrEqualTo(1), id);
                if (id == "admin-complex-prefab")
                    Assert.That(design.GetAttribute<Pulsar4X.Logistics.LogiBaseAtb>().LogisicCapacity, Is.EqualTo(2));
                if (id == "planetary-spaceport-crate")
                {
                    var transfer = design.GetAttribute<CargoTransferAtb>();
                    Assert.That(transfer.TransferRate_kgs, Is.EqualTo(10));
                    Assert.That(transfer.TransferRange_ms, Is.EqualTo(7000), "ground-launched (spaceport rework 1219)");
                }
            }
        }

        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var designs = factionInfoDB.ComponentDesigns.Keys;
        Assert.That(designs, Does.Not.Contain("default-design-alcubierre-2k"));
    }

    [Category("Slow")]
    [Test]
    public void NewGameWithEarlyMod_RunsAMonthOfGameTimeAndSurvivesASaveAndLoad()
    {
        var (game, _) = StartGameLikeTheMenu(EarlyTech);
        game.Settings.EnforceSingleThread = true;

        for (int day = 0; day < 30; day++)
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + System.TimeSpan.FromDays(1));

        var json = Game.Save(game);
        var loaded = Game.Load(json);

        var colonies = loaded.Systems
            .SelectMany(system => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .ToList();
        Assert.That(colonies, Has.Count.EqualTo(5), "the company plus three early blocs, and Luna Concord");
    }

    [Test]
    public void NewGameWithEarlyMod_StartsWithEarlyTechnology()
    {
        var (_, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;

        // Basic industry and rockets are known.
        foreach (var known in new[] { "dedicated-mine", "refinery", "factory", "shipyard", "conventional-engine", "solarArray", "ship-command" })
            Assert.That(data.ComponentTemplates.ContainsKey(known), Is.True, known);

        // Advanced systems are not, but can be researched toward.
        foreach (var locked in new[] { "alcubierre-warp-drive", "reactor", "laser-weapon", "automine", "scntr-engine", "gravitational-surveyor", "ion-engine", "plasma-engine" })
        {
            Assert.That(data.ComponentTemplates.ContainsKey(locked), Is.False, locked);
            Assert.That(data.LockedComponentTemplates.ContainsKey(locked), Is.True, locked);
        }

        Assert.That(data.Techs.ContainsKey("tech-early-technology"), Is.False, "no gate node");
        foreach (var id in new[]
                 {
                     "tech-conventional-engine", "tech-electrical-engineering", "tech-industry-basics",
                     "tech-life-sciences", "tech-electromagnetic-sensors", "tech-nuclear-theory", "tech-gravitic-theory"
                 })
        {
            Assert.That(data.IsResearchable(id), Is.True, id);
            Assert.That(data.Techs[id].Level, Is.EqualTo(0), id);
        }
        Assert.That(data.Techs.ContainsKey("tech-mining-production"), Is.False, "Mining Production waits for Industrial Base");
        Assert.That(data.Techs.ContainsKey("tech-geo-surveyor"), Is.False, "Geological Surveyor waits for Electromagnetic Sensors");
        Assert.That(data.Techs.ContainsKey("tech-early-nuclear-power"), Is.False, "Nuclear Power waits for Nuclear Theory");
        Assert.That(data.Techs.ContainsKey("tech-early-warp-drive"), Is.False);
        Assert.That(data.Techs.ContainsKey("tech-early-directed-energy"), Is.False);
    }

    [Test]
    public void NewGameWithEarlyMod_LocksConstructionBayUntilTheTechIsResearched()
    {
        var (_, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = info.Data;

        Assert.That(data.ComponentTemplates.ContainsKey("ship-construction"), Is.False);
        Assert.That(data.LockedComponentTemplates.ContainsKey("ship-construction"), Is.True);
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-ship-construction"), Is.False);
        Assert.That(data.Techs.ContainsKey("tech-construction-bay"), Is.False, "Construction Bay waits for Industrial Base and Construction Automation");

        data.IncrementTechLevel("tech-industry-basics");
        Assert.That(data.IsResearchable("tech-construction-automation"), Is.True);
        Assert.That(data.Techs.ContainsKey("tech-construction-bay"), Is.False,
            "Construction Bay waits for Construction Automation level 1");

        data.IncrementTechLevel("tech-construction-automation");
        Assert.That(data.IsResearchable("tech-construction-bay"), Is.True);
        Assert.That(data.Techs["tech-construction-bay"].Level, Is.EqualTo(0));

        data.IncrementTechLevel("tech-construction-bay");
        Assert.That(data.ComponentTemplates.ContainsKey("ship-construction"), Is.True);
        Assert.That(data.LockedComponentTemplates.ContainsKey("ship-construction"), Is.False);
        Assert.That(data.Techs["tech-construction-bay"].Level, Is.EqualTo(1));
    }

    [Test]
    public void NewGameWithWarpMod_StartsWithTheConstructionBayUnlocked()
    {
        var (_, faction) = StartGameLikeTheMenu(WarpTechStart);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = info.Data;

        Assert.That(data.ComponentTemplates.ContainsKey("ship-construction"), Is.True);
        Assert.That(data.LockedComponentTemplates.ContainsKey("ship-construction"), Is.False);
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-ship-construction"), Is.True);
        Assert.That(data.Techs["tech-construction-bay"].Level, Is.EqualTo(1));
        Assert.That(data.IsResearchable("tech-construction-bay"), Is.False);
    }

    // --- Newtonian-only start: no warp, no jump -------------------------------------------

    [Test]
    public void NewGameWithEarlyMod_KnowsNoWarpOrJumpTech()
    {
        var (_, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;

        // Not known and not even researchable: the whole line sits behind tech-early-warp-drive.
        foreach (var id in data.Techs.Keys)
        {
            Assert.That(id, Does.Not.Contain("warp"), id);
            Assert.That(id, Does.Not.Contain("alcubierre"), id);
            Assert.That(id, Does.Not.Contain("jump"), id);
            Assert.That(id, Does.Not.Contain("gravitational"), id);
        }
        foreach (var id in new[] { "tech-early-warp-drive", "tech-gravitational-surveyor" })
            Assert.That(data.Techs.ContainsKey(id), Is.False, id);

        foreach (var id in new[] { "alcubierre-warp-drive", "gravitational-surveyor" })
        {
            Assert.That(data.ComponentTemplates.ContainsKey(id), Is.False, id);
            Assert.That(data.LockedComponentTemplates.ContainsKey(id), Is.True, id);
        }
    }

    [Test]
    public void NewGameWithEarlyMod_HasNoWarpOrJumpComponentsOrKnownJumpPoints()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        foreach (var design in info.ComponentDesigns.Values)
        {
            Assert.That(design.HasAttribute<WarpDriveAtb>(), Is.False, design.UniqueID);
            Assert.That(design.HasAttribute<GravSurveyAtb>(), Is.False, design.UniqueID);
        }
        Assert.That(info.KnownJumpPoints, Is.Empty);

        var engines = info.ComponentDesigns.Values.Where(d => d.HasAttribute<NewtonionThrustAtb>()).ToList();
        Assert.That(engines, Is.Not.Empty, "there must be reaction engines to fly with");

        // Nothing that was built or launched can warp or survey.
        var all = game.Systems.SelectMany(system => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Concat(system.GetAllEntitiesWithDataBlob<ShipInfoDB>())).ToList();
        foreach (var entity in all)
        {
            Assert.That(entity.HasDataBlob<WarpAbilityDB>(), Is.False, entity.GetName(faction.Id));
            Assert.That(entity.HasDataBlob<JPSurveyAbilityDB>(), Is.False, entity.GetName(faction.Id));
        }
    }

    [Test]
    public void NewGameWithEarlyMod_StartingShipsFlyOnReactionDrivesOnly()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        Assert.That(info.ShipDesigns.Keys, Is.EquivalentTo(new[] { "early-ship-design-starship", "early-ship-design-newton-tug" }));
        // Luna Concord's Lunar Prospector (c5c0a5d9c) is the other ship in the start; the player has one.
        var ships = game.Systems.SelectMany(system => system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Where(s => s.FactionOwnerID == faction.Id).ToList();
        Assert.That(ships, Has.Count.EqualTo(1));

        var ship = ships[0];
        Assert.That(ship.HasDataBlob<WarpAbilityDB>(), Is.False);
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(newtonThrustAbilityDB.ThrustInNewtons, Is.GreaterThan(0));
        Assert.That(MovePlanner.CanMove(ship, out string reason), Is.True, reason);
    }

    [Test]
    public void EarlyTechShip_CannotJump_AndAWarpTechStartShipCan()
    {
        var (early, earlyFaction) = StartGameLikeTheMenu(EarlyTech);
        AssertJumpMatchesJumpDrive(early, earlyFaction);
        var earlyShips = ProjectedShips(early, earlyFaction.Id);
        Assert.That(earlyShips, Is.Not.Empty);
        Assert.That(earlyShips.All(s => !s.CanJump), Is.True);

        var (stock, stockFaction) = StartGameLikeTheMenu(WarpTechStart);
        AssertJumpMatchesJumpDrive(stock, stockFaction);
        Assert.That(ProjectedShips(stock, stockFaction.Id).Any(s => s.CanJump), Is.True);
    }

    static void AssertJumpMatchesJumpDrive(Game game, Entity faction)
    {
        var hierarchy = new GameProjector(game).ProjectFleetHierarchy(faction.Id);
        var byId = game.Systems.SelectMany(system => system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Where(ship => ship.FactionOwnerID == faction.Id)
            .ToDictionary(ship => ship.Id);
        foreach (var snap in EveryShip(hierarchy.Fleets).Concat(hierarchy.UnattachedShips))
        {
            Assert.That(byId.ContainsKey(snap.Id), Is.True, snap.Name);
            // Item 19: jumping needs the jump drive, not warp.
            Assert.That(snap.CanJump, Is.EqualTo(byId[snap.Id].HasDataBlob<JumpDriveAbilityDB>()), snap.Name);
        }
        foreach (var fleet in hierarchy.Fleets)
            AssertFleetJump(fleet);
    }

    static void AssertFleetJump(FleetSnapshot fleet)
    {
        Assert.That(fleet.CanJump, Is.EqualTo(AnyChildCanJump(fleet)), fleet.Name);
        foreach (var sub in fleet.SubFleets)
            AssertFleetJump(sub);
    }

    static bool AnyChildCanJump(FleetSnapshot fleet)
        => fleet.Ships.Any(ship => ship.CanJump) || fleet.SubFleets.Any(AnyChildCanJump);

    static List<ShipSnapshot> ProjectedShips(Game game, int factionId)
    {
        var hierarchy = new GameProjector(game).ProjectFleetHierarchy(factionId);
        return EveryShip(hierarchy.Fleets).Concat(hierarchy.UnattachedShips).ToList();
    }

    static IEnumerable<ShipSnapshot> EveryShip(IEnumerable<FleetSnapshot> fleets)
    {
        foreach (var fleet in fleets)
        {
            foreach (var ship in fleet.Ships)
                yield return ship;
            foreach (var ship in EveryShip(fleet.SubFleets))
                yield return ship;
        }
    }

    [Test]
    public void StartingShip_IsStarshipLike_AndHasTheDeltaVForEarthToMars()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);
        var ship = game.Systems.SelectMany(system => system.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(s => s.FactionOwnerID == faction.Id);
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));

        Assert.That(ship.GetName(faction.Id), Is.EqualTo("Starship I"));
        // ~410 t of methalox (500 m³ at 819.5 kg/m³) through one Raptor-class engine (ve = 3.6 km/s, Isp ~ 370 s).
        Assert.That(thrust.TotalFuel_kg, Is.InRange(0.375e6, 0.45e6));
        Assert.That(thrust.ExhaustVelocity, Is.InRange(3500, 3700));
        Assert.That(thrust.ThrustInNewtons, Is.GreaterThan(2e6));

        // An Earth parking orbit to Mars transfer is about 5.6 km/s. Demand a clear margin.
        const double earthToMarsDv = 5600;
        Assert.That(thrust.DeltaV, Is.GreaterThan(earthToMarsDv * 1.5));
    }

    [Test]
    public void StartingShipDesign_KeepsItsScenarioLayout()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = info.ShipDesigns["early-ship-design-starship"];
        var blueprint = game.StartingGameData.ShipDesigns["early-ship-design-starship"];

        Assert.That(design.IsUnarmoured, Is.True);
        Assert.That(design.CrewBerths, Is.GreaterThanOrEqualTo(design.CrewReq));
        var layout = design.Layout!;
        Assert.That(layout.Find("s0:default-design-passive-sensor-s50")!.Spine, Is.EqualTo(Pulsar4X.Ships.Layout.SpineMount.Ventral));
        Assert.That(blueprint.LayoutPins, Is.Not.Empty);
        foreach (var pin in blueprint.LayoutPins!)
        {
            var slot = layout.Find(pin.SlotId)!;
            Assert.That((slot.Pinned, slot.Held), Is.EqualTo((!pin.Held, pin.Held)), pin.SlotId);
            Assert.That(slot.RectM.Centre.X, Is.EqualTo(pin.CentreX).Within(1e-6), pin.SlotId);
            Assert.That(slot.RectM.Centre.Y, Is.EqualTo(pin.CentreY).Within(1e-6), pin.SlotId);
            Assert.That(slot.ZM, Is.EqualTo(pin.ZM!.Value).Within(1e-6), pin.SlotId);
        }
        var check = design.ValidateLayout(ShipDesignLayout.DataFor(info));
        Assert.That(check.Errors, Is.Empty, string.Join("; ", check.Errors.Select(e => e.Message)));

        // A pin for a slot the design does not have is a load error, not silently dropped.
        var broken = new Pulsar4X.Blueprints.ShipDesignBlueprint
        {
            UniqueID = "broken-pin", Name = "Broken", Armor = blueprint.Armor, Components = blueprint.Components,
            LayoutPins = new List<ShipLayoutPin> { new("s0:no-such-part", 0, 0, 0) },
        };
        Assert.Throws<ModLoadException>(() => ShipDesignFromJson.Create(faction, info.Data, broken));
    }

    [Test]
    public void NewtonianOnlyShip_IsOfferedNoWarpMove_AndCanHohmannWithinTheWell()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);
        var ship = game.Systems.SelectMany(system => system.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(s => s.FactionOwnerID == faction.Id);
        var now = ship.StarSysDateTime;
        var system = game.Systems.Single(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>().Contains(ship));
        var earth = ship.GetSOIParentEntity();
        if (!earth!.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var luna = orbitDB.Children
            .First(c => c.GetName(faction.Id) == "Luna");
        var mars = system.GetAllEntitiesWithDataBlob<OrbitDB>()
            .First(c => c.GetName(faction.Id) == "Mars");

        // Interplanetary Newtonian is the patched conic. There is still no warp drive.
        var toMars = MovePlanner.Evaluate(ship, mars, now);
        Assert.That(toMars.Single(o => o.Mode == MoveMode.Warp).Feasible, Is.False);
        var marsTransfer = toMars.Single(o => o.Mode == MoveMode.NewtonianTransfer);
        Assert.That(marsTransfer.Feasible, Is.True, marsTransfer.Reason);
        Assert.That(marsTransfer.SoiTransfer, Is.True, marsTransfer.Reason);
        Assert.That(marsTransfer.Interplanetary, Is.True);
        Assert.That(marsTransfer.Reason, Does.Contain("Transfer to Mars"));
        Assert.That(MovePlanner.TryBuildMoveActions(ship, mars, out var marsActions, out string marsWhy, now), Is.True, marsWhy);
        Assert.That(marsActions.OfType<WarpMoveAction>(), Is.Empty);
        Assert.That(marsActions.OfType<SoiTransferAction>().Count(), Is.EqualTo(1));

        // Luna is in Earth's well but has its own SOI. Whatever the planner decides, it must not warp.
        var toLuna = MovePlanner.Evaluate(ship, luna, now);
        Assert.That(toLuna.Single(o => o.Mode == MoveMode.Warp).Feasible, Is.False);
        MovePlanner.TryBuildMoveActions(ship, luna, out var lunaActions, out _, now);
        Assert.That(lunaActions.OfType<WarpMoveAction>(), Is.Empty);

        // Rendezvous with another ship in a higher circular orbit: a Hohmann transfer, no warp.
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns["early-ship-design-starship"];
        if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = massVolumeDB.RadiusInM * 6;
        var buddy = ShipFactory.CreateShip(design, faction, new Pulsar4X.Orbital.Vector3(r, 0, 0), earth, "Buddy");
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var methalox = factionInfoDB2.Data.CargoGoods.GetAny("methalox");
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double shipFuel = cargoStorageDB.GetMassStored(methalox!, false);
        Assert.That(shipFuel, Is.GreaterThan(0), "the starting ship is fuelled");
        if (!buddy.TryGetDataBlob<CargoStorageDB>(out var buddyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        CargoTransferProcessor.AddRemoveCargoMass(buddyCargoStorageDB, methalox!, shipFuel);
        var toBuddy = MovePlanner.Evaluate(ship, buddy, now);
        var transfer = toBuddy.Single(o => o.Mode == MoveMode.NewtonianTransfer);
        Assert.That(transfer.Feasible, Is.True, transfer.Reason);
        Assert.That(toBuddy.Single(o => o.Mode == MoveMode.Warp).Feasible, Is.False);
        Assert.That(MovePlanner.TryBuildMoveActions(ship, buddy, out var buddyActions, out string why, now), Is.True, why);
        Assert.That(buddyActions.OfType<WarpMoveAction>(), Is.Empty);
        Assert.That(buddyActions, Is.Not.Empty);

        // Coming down from the higher orbit to Earth's parking altitude is a Hohmann too.
        var toEarth = MovePlanner.Evaluate(buddy, earth, now).Single(o => o.Mode == MoveMode.NewtonianTransfer);
        Assert.That(toEarth.Feasible, Is.True, toEarth.Reason);
        Assert.That(toEarth.DeltaV, Is.GreaterThan(0));
        Assert.That(MovePlanner.TryBuildMoveActions(buddy, earth, out var earthActions, out why, now), Is.True, why);
        Assert.That(earthActions, Is.Not.Empty);
        Assert.That(earthActions.OfType<WarpMoveAction>(), Is.Empty);
    }

    [Test]
    public void ResearchingNuclearPower_UnlocksTheNextTechsAndTemplates()
    {
        var (_, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;

        data.IncrementTechLevel("tech-nuclear-theory"); // Nuclear Power sits behind Nuclear Theory
        data.IncrementTechLevel("tech-early-nuclear-power");

        Assert.That(data.ComponentTemplates.ContainsKey("steam-turbine-reactor"), Is.True);
        // The generic 50 kW/kg reactor is retired from new games.
        Assert.That(data.ComponentTemplates.ContainsKey("reactor"), Is.False);
        Assert.That(data.IsResearchable("tech-early-directed-energy"), Is.True);
        // Warp sits behind Spacetime Metric Theory (itself behind Gravitic Theory), not behind any nuclear tech.
        Assert.That(data.IsResearchable("tech-early-warp-drive"), Is.False);
        data.IncrementTechLevel("tech-power-conversion");
        data.IncrementTechLevel("tech-power-conversion");
        Assert.That(data.IsResearchable("tech-early-warp-drive"), Is.False);
        Assert.That(data.IsResearchable("tech-gravitic-theory"), Is.True, "open at the start");
        Assert.That(data.IsResearchable("tech-spacetime-metric-theory"), Is.False);
        data.IncrementTechLevel("tech-gravitic-theory");
        Assert.That(data.IsResearchable("tech-gravitational-surveyor"), Is.True);
        Assert.That(data.IsResearchable("tech-spacetime-metric-theory"), Is.True);
        Assert.That(data.IsResearchable("tech-early-warp-drive"), Is.False);
        data.IncrementTechLevel("tech-spacetime-metric-theory");
        Assert.That(data.IsResearchable("tech-early-warp-drive"), Is.True);

        data.IncrementTechLevel("tech-early-warp-drive");
        Assert.That(data.ComponentTemplates.ContainsKey("alcubierre-warp-drive"), Is.True);
    }

    [Test]
    public void NuclearThermalEngine_IsDesignableOnlyAfterFirstNuclearPowerResearch()
    {
        var (_, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = info.Data;
        Assert.That(data.ComponentTemplates.ContainsKey("scntr-engine"), Is.False);
        Assert.That(data.LockedComponentTemplates.ContainsKey("scntr-engine"), Is.True);
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-NTR1.8"), Is.False,
            "the stock NERVA must not bypass the nuclear gate");
        Assert.That(info.ComponentDesigns.Values.Any(d => d.TemplateID == "scntr-engine"), Is.False);
        Assert.That(data.CargoGoods.GetAny("ntp"), Is.Null);
        Assert.That(data.ComponentTemplates.ContainsKey("conventional-engine"), Is.True);

        data.IncrementTechLevel("tech-nuclear-theory"); // Nuclear Power sits behind Nuclear Theory
        data.IncrementTechLevel("tech-early-nuclear-power");

        Assert.That(data.ComponentTemplates.ContainsKey("scntr-engine"), Is.True);
        Assert.That(data.CargoGoods.GetAny("ntp"), Is.Not.Null,
            "the template's default nuclear propellant must be available too");
        Assert.DoesNotThrow(() => new ComponentDesigner(data.ComponentTemplates["scntr-engine"], data,
            faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB) ? factionTechDB : throw new KeyNotFoundException(nameof(FactionTechDB))));
        Assert.That(data.ComponentTemplates.ContainsKey("conventional-engine"), Is.True);
    }

    [TestCase("steam-turbine-reactor")]
    [TestCase("rtg")]
    public void ResearchingNuclearPower_MakesItsTemplatesDesignableWithTheirFuel(string templateId)
    {
        var (_, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        Assert.That(data.CargoGoods.GetAny("fissile-fuels"), Is.Null,
            "nuclear fuel is not available before nuclear research");

        data.IncrementTechLevel("tech-nuclear-theory"); // Nuclear Power sits behind Nuclear Theory
        data.IncrementTechLevel("tech-early-nuclear-power");

        Assert.DoesNotThrow(() => new ComponentDesigner(data.ComponentTemplates[templateId], data,
            faction.TryGetDataBlob<FactionTechDB>(out var factionFactionTechDB) ? factionFactionTechDB : throw new KeyNotFoundException(nameof(FactionTechDB))), "selecting the newly unlocked template must not crash");
        Assert.That(data.CargoGoods.GetAny("fissile-fuels"), Is.Not.Null,
            "nuclear research must also make its processed fuel available");
        Assert.That(data.LockedCargoGoods.Contains("fissile-fuels"), Is.False);
    }

    [Test]
    public void WarpTechStart_HasNuclearEnginesAndMoreThanOneColony()
    {
        var (game, faction) = StartGameLikeTheMenu(WarpTechStart);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.Data.ComponentTemplates.ContainsKey("scntr-engine"), Is.True);
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-NTR1.8"), Is.True);

        var colonies = game.Systems
            .SelectMany(system => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .ToList();
        Assert.That(colonies.Count, Is.GreaterThan(1));
    }

    [Test]
    public void WarpTechSol_MarsHasSpareRoom_AndTheSmallCompanyEarthIsNotOvercrowded()
    {
        var (game, faction) = StartGameLikeTheMenu(WarpTechStart);
        var sol = game.Systems.Single(system => system.ID == "system-sol");
        var colonies = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => c.FactionOwnerID == faction.Id).ToList();
        var earth = colonies.Single(c => c.GetName(faction.Id).Contains("Earth"));
        var mars = colonies.Single(c => c.GetName(faction.Id).Contains("Mars"));

        if (!mars.TryGetDataBlob<ColonyInfoDB>(out var marsColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        long marsPop = marsColonyInfoDB.Population.Values.Sum();
        Assert.That(marsPop, Is.EqualTo(1000), "Mars starts below its colony-cost-adjusted support");
        if (!mars.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var species = colonyInfoDB.Population.Keys.First();
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(species, out var speciesEntity), Is.True);
        long marsSupport = MigrationPlanner.Capacity(mars, speciesEntity);
        // Raw infrastructure is 20*200=4000, but Mars colony cost halves human support to 2000.
        Assert.That(marsSupport, Is.EqualTo(2000), "colony-cost-adjusted Mars capacity");
        Assert.That(marsSupport - marsPop, Is.EqualTo(1000), "Mars posts meaningful demand room");

        // Multi-faction phase 0: the company is 8,000 people on 5 infrastructure sites (20,000
        // support), so Earth HQ is no longer overcrowded and posts no "people leaving" row. Mars's
        // spare room is still pinned above.
        if (!earth.TryGetDataBlob<ColonyInfoDB>(out var earthColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        long earthPop = earthColonyInfoDB.Population.Values.Sum();
        Assert.That(earthPop, Is.EqualTo(8000));
        Assert.That(MigrationPlanner.Capacity(earth, speciesEntity), Is.GreaterThan(earthPop), "Earth HQ has room");

        new RunMarketPlan().Plan(earth, new Goal(GoalType.RunMarket), earth.StarSysDateTime);

        if (!earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB2)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var speciesId = colonyInfoDB2.Population.Keys.First().ToString();
        Assert.That(MarketBook.TryGet(earth, speciesId, out var leaving) && leaving.SellQuantity > 0, Is.False,
            "Earth HQ offers nobody leaving");
    }

    // --- Prefab infrastructure: zero pressure and Luna at start, 0 m/s² after one research ---

    [Test]
    public void EarlyTech_PrefabInfrastructure_AllowsZeroPressure_WithLunaGravityFloor()
    {
        var (_, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var tech)) throw new KeyNotFoundException(nameof(FactionTechDB));

        data.IncrementTechLevel("tech-life-sciences");
        Assert.That(data.Techs["tech-infra-gravity-min-extension"].Level, Is.EqualTo(0));
        Assert.That(data.Techs.ContainsKey("tech-infra-pressure-min-extension"), Is.False);

        var designer = new ComponentDesigner(data.ComponentTemplates["infrastructure"], data, tech, "zero-pressure");
        var minGravity = designer.ComponentDesignProperties["Min Gravity"];
        var maxGravity = designer.ComponentDesignProperties["Max Gravity"];
        var minPressure = designer.ComponentDesignProperties["Min Pressure"];
        var maxPressure = designer.ComponentDesignProperties["Max Pressure"];
        minGravity.SetMin();
        maxGravity.SetMin();
        minPressure.SetMin();

        Assert.That(minGravity.MinValue, Is.EqualTo(1.5).Within(1e-6), "level-0 gravity floor is 1.5 m/s², below Luna");
        Assert.That(maxGravity.MinValue, Is.EqualTo(1.5).Within(1e-6), "the paired upper bound shares the floor");
        Assert.That(minPressure.MinValue, Is.EqualTo(0.0).Within(1e-6), "prefab pressure track opens at 0 atm from the start");

        minPressure.SetValueFromInput(0.0);
        maxPressure.SetValueFromInput(0.2);

        Assert.That(minPressure.Value, Is.EqualTo(0.0).Within(1e-6));
        Assert.That(maxPressure.Value, Is.EqualTo(0.2).Within(1e-6));
        Assert.That(minGravity.Value, Is.EqualTo(8.829).Within(1e-6));
        Assert.That(maxGravity.Value, Is.EqualTo(10.791).Within(1e-6));

        var design = designer.CreateDesign(faction);
        Assert.That(design.GetAttribute<PressureToleranceAtb>().SupportsBodyPressure(0.0), Is.True);
        Assert.That(design.GetAttribute<GravityToleranceAtb>().SupportsBodyGravity(9.81), Is.True);
    }

    [Test]
    public void EarlyTech_PrefabInfrastructure_ColonisesLuna_WithNoLowGravityResearch()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = info.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techDb)) throw new KeyNotFoundException(nameof(FactionTechDB));

        data.IncrementTechLevel("tech-life-sciences");
        Assert.That(data.Techs["tech-infra-gravity-min-extension"].Level, Is.EqualTo(0));

        var designer = new ComponentDesigner(data.ComponentTemplates["infrastructure"], data, techDb, "luna-prefab-l0");
        var minGravity = designer.ComponentDesignProperties["Min Gravity"];
        var maxGravity = designer.ComponentDesignProperties["Max Gravity"];
        minGravity.SetValueFromInput(1.4);
        Assert.That(minGravity.Value, Is.EqualTo(1.5).Within(1e-6), "a value under the level-0 floor is held at 1.5");
        maxGravity.SetValueFromInput(1.8);
        designer.ComponentDesignProperties["Min Pressure"].SetValueFromInput(0.0);
        designer.ComponentDesignProperties["Max Pressure"].SetValueFromInput(0.2);

        var design = designer.CreateDesign(faction);
        var sol = game.Systems.Single(system => system.ID == "system-sol");
        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna");
        if (!luna.TryGetDataBlob<MassVolumeDB>(out var lunaMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double lunaGravity = lunaMassVolumeDB.SurfaceGravity;
        var gravity = design.GetAttribute<GravityToleranceAtb>();
        Assert.That(gravity.SupportsBodyGravity(lunaGravity), Is.True, "Luna (1.625 m/s²) is in reach at level 0");
        Assert.That(gravity.SupportsBodyGravity(0.3), Is.False, "microgravity still needs Low-Gravity Habitat Engineering");

        var colony = ColonyFactory.CreateColony(faction, info.Species.First(), luna, 0);
        colony.AddComponent(design);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB.GetPopulationSupportValue(luna), Is.GreaterThanOrEqualTo(200));
    }

    [Test]
    public void EarlyTech_OneLowGravityResearch_OpensPrefabInfrastructureToZeroGravity()
    {
        var (game, faction) = StartGameLikeTheMenu(EarlyTech);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = info.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techDb)) throw new KeyNotFoundException(nameof(FactionTechDB));

        data.IncrementTechLevel("tech-life-sciences");
        var gravityTech = data.Techs["tech-infra-gravity-min-extension"];
        Assert.That(gravityTech.MaxLevel, Is.EqualTo(1));
        Assert.That(gravityTech.Level, Is.EqualTo(0));
        Assert.That(gravityTech.TechCostFormula(), Is.EqualTo(1000));
        Assert.That(data.IsResearchable("tech-infra-gravity-min-extension"), Is.True);
        Assert.That(data.Techs.ContainsKey("tech-infra-pressure-min-extension"), Is.False);

        data.IncrementTechLevel("tech-infra-gravity-min-extension");
        Assert.That(gravityTech.Level, Is.EqualTo(1));
        Assert.That(data.IsResearchable("tech-infra-gravity-min-extension"), Is.False,
            "a single research is the cap; level 1 already reaches 0 m/s²");

        var designer = new ComponentDesigner(data.ComponentTemplates["infrastructure"], data, techDb, "luna-prefab");
        var minGravity = designer.ComponentDesignProperties["Min Gravity"];
        minGravity.SetMin();
        Assert.That(minGravity.MinValue, Is.EqualTo(0.0).Within(1e-6),
            "Max(0, 1.5 * (1 - 1)) is exact 0 after one level");

        minGravity.SetValueFromInput(1.4);
        designer.ComponentDesignProperties["Max Gravity"].SetValueFromInput(1.8);
        designer.ComponentDesignProperties["Min Pressure"].SetValueFromInput(0.0);
        designer.ComponentDesignProperties["Max Pressure"].SetValueFromInput(0.2);

        var design = designer.CreateDesign(faction);
        var sol = game.Systems.Single(system => system.ID == "system-sol");
        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna");
        if (!luna.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double lunaGravity = massVolumeDB.SurfaceGravity;
        Assert.That(lunaGravity, Is.EqualTo(1.625).Within(0.01));
        Assert.That(design.GetAttribute<GravityToleranceAtb>().SupportsBodyGravity(lunaGravity), Is.True);
        Assert.That(design.GetAttribute<PressureToleranceAtb>().SupportsBodyPressure(0), Is.True);

        var species = info.Species.First();
        var colony = ColonyFactory.CreateColony(faction, species, luna, 0);
        colony.AddComponent(design);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(
            componentInstancesDB.GetPopulationSupportValue(luna),
            Is.GreaterThanOrEqualTo(200));
    }
}
