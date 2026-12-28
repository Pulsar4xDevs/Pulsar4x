using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// The one-page new-game wizard: which required mods are not installed, which mods a
/// scenario requires, how picking one ticks those mods, and that an explicit scenario id is
/// what gets loaded.
/// </summary>
[TestFixture]
public class ScenarioWizardTests
{
    private const string BaseMod = "Pulsar4x";
    private const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    private const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    private const string TestingScenario = "Pulsar4x.Scenario.Testing";
    private const string HyperbolicMoon = "moon-earth-hyperbola";

    /// <summary>An optional, off-by-default mod namespace. No such mod ships any more
    /// (the old testing mod is now the Testing scenario), so tests that need an installed
    /// optional mod add <see cref="OptionalModFixture"/> to the installed list.</summary>
    private const string TestingMod = "Pulsar4x-TestFixture";

    private static ModOption OptionalModFixture()
        => new ModOption(TestingMod, TestingMod, "0.1", "", "fixture/modInfo.json", false);

    private static ModsState.ModMetaData Mod(string name)
        => ModsState.AvailableMods.Single(m => m.Mod.ModName == name);

    private static List<string> TickedPaths(params string[] names)
        => names.Select(n => Mod(n).Path).ToList();

    private static Dictionary<string, ScenarioOption> DiscoverScenarios()
    {
        ModsState.RefreshModsList("Data");
        var roots = GameLifecycle.ScenarioRoots(ModsState.AvailableMods.Select(m => m.Path));
        var found = new ModLoader().DiscoverScenarios(roots);
        var options = new Dictionary<string, ScenarioOption>();
        foreach (var scenario in found.Values)
        {
            options[scenario.Namespace] = new ScenarioOption(
                scenario.Namespace,
                scenario.ScenarioName,
                scenario.Description,
                scenario.DefaultEnabled,
                scenario.RequiredMods ?? new List<string>(),
                Path.Combine(scenario.ScenarioDirectory, "scenarioInfo.json"));
        }
        return options;
    }

    private static List<ModOption> InstalledMods()
    {
        var mods = ModsState.AvailableMods.Select(m => new ModOption(
            m.Mod.ModName,
            m.Mod.Namespace,
            m.Mod.Version,
            m.ManifestHash,
            m.Path,
            m.Mod.DefaultEnabled)).ToList();
        mods.Add(OptionalModFixture());
        return mods;
    }

    [Test]
    public void MissingMods_ListsRequiredModsThatAreOffOrNotInstalled()
    {
        var needsOptional = new ScenarioOption(
            "needs-optional", "Needs Optional", "", false,
            new[] { BaseMod, TestingMod }, "");

        var onlyBase = new Dictionary<string, bool>
        {
            [BaseMod] = true,
            [TestingMod] = false,
        };
        Assert.That(ScenarioCompatibility.MissingMods(needsOptional, onlyBase),
            Is.EqualTo(new[] { TestingMod }));

        var both = new Dictionary<string, bool>
        {
            [BaseMod] = true,
            [TestingMod] = true,
        };
        Assert.That(ScenarioCompatibility.MissingMods(needsOptional, both), Is.Empty);

        var notInstalled = new Dictionary<string, bool>
        {
            [BaseMod] = true,
        };
        Assert.That(ScenarioCompatibility.MissingMods(needsOptional, notInstalled),
            Is.EqualTo(new[] { TestingMod }));
    }

    [Test]
    public void ApplySelection_RequiredThenNotRequired_RestoresTheOptionalModToItsDefault()
    {
        ModsState.RefreshModsList("Data");
        var mods = InstalledMods();
        var enabled = new Dictionary<string, bool>();
        foreach (var mod in mods)
            enabled[mod.Namespace] = mod.EnabledByDefault;

        var testing = mods.Single(m => m.Namespace == TestingMod);
        Assert.That(testing.EnabledByDefault, Is.False);

        var needsTesting = new ScenarioOption(
            "needs-testing", "Needs Testing", "", false,
            new[] { BaseMod, TestingMod }, "");
        var baseOnly = new ScenarioOption(
            "base-only", "Base Only", "", false,
            new[] { BaseMod }, "");

        ScenarioCompatibility.ApplySelection(baseOnly, needsTesting, enabled, mods);
        Assert.That(enabled[BaseMod], Is.True);
        Assert.That(enabled[TestingMod], Is.True);

        ScenarioCompatibility.ApplySelection(needsTesting, baseOnly, enabled, mods);
        Assert.That(enabled[TestingMod], Is.EqualTo(testing.EnabledByDefault));
        Assert.That(enabled[BaseMod], Is.True);
    }

    [Test]
    public void NotInstalledMods_EmptyWhenTheRequiredModIsInstalledButOff()
    {
        ModsState.RefreshModsList("Data");
        var mods = InstalledMods();
        var testing = mods.Single(m => m.Namespace == TestingMod);
        Assert.That(testing.EnabledByDefault, Is.False);

        var needsTesting = new ScenarioOption(
            "needs-testing", "Needs Testing", "", false,
            new[] { BaseMod, TestingMod }, "");
        Assert.That(ScenarioCompatibility.NotInstalledMods(needsTesting, mods), Is.Empty);

        var withoutTesting = mods.Where(m => m.Namespace != TestingMod).ToList();
        Assert.That(ScenarioCompatibility.NotInstalledMods(needsTesting, withoutTesting),
            Is.EqualTo(new[] { TestingMod }));
    }

    [Test]
    public void IsRequired_ShippedScenariosRequireOnlyTheBaseMod()
    {
        var scenarios = DiscoverScenarios();
        var early = scenarios[EarlyTech];
        var sol = scenarios[WarpTechStart];

        Assert.That(early.RequiredMods, Is.EqualTo(new[] { BaseMod }));
        Assert.That(sol.RequiredMods, Is.EqualTo(new[] { BaseMod }));
        Assert.That(ScenarioCompatibility.IsRequired(early, BaseMod), Is.True);
        Assert.That(ScenarioCompatibility.IsRequired(sol, BaseMod), Is.True);
        Assert.That(ScenarioCompatibility.IsRequired(early, TestingMod), Is.False);
        Assert.That(ScenarioCompatibility.IsRequired(sol, TestingMod), Is.False);
        Assert.That(ScenarioCompatibility.IsRequired(null, BaseMod), Is.False);
        Assert.That(ScenarioCompatibility.IsRequired(null, TestingMod), Is.False);

        var extra = new ScenarioOption(
            "extra", "Extra", "", false, new[] { BaseMod, TestingMod }, "");
        Assert.That(ScenarioCompatibility.IsRequired(extra, TestingMod), Is.True);
        Assert.That(ScenarioCompatibility.IsRequired(extra, BaseMod), Is.True);
    }

    [Test]
    public void ApplySelection_SelectingAScenarioThatNeedsAnOptionalMod_NotInstalledAndMissingAreEmpty()
    {
        var sol = DiscoverScenarios()[WarpTechStart];
        var mods = InstalledMods();
        var enabled = new Dictionary<string, bool>();
        foreach (var mod in mods)
            enabled[mod.Namespace] = mod.EnabledByDefault;

        var needsTesting = new ScenarioOption(
            "needs-testing", "Needs Testing", "", false,
            new[] { BaseMod, TestingMod }, "");
        Assert.That(enabled[TestingMod], Is.False);

        ScenarioCompatibility.ApplySelection(sol, needsTesting, enabled, mods);
        Assert.That(enabled[TestingMod], Is.True);
        Assert.That(ScenarioCompatibility.NotInstalledMods(needsTesting, mods), Is.Empty);
        Assert.That(ScenarioCompatibility.MissingMods(needsTesting, enabled), Is.Empty);
    }

    [Test]
    public void RefreshModsList_EnableStateIsKeyedByNamespace()
    {
        ModsState.RefreshModsList("Data");

        Assert.That(ModsState.IsModEnabled.ContainsKey(BaseMod), Is.True);
        Assert.That(ModsState.IsModEnabled.ContainsKey("Pulsar4x.EarlyTechStart"), Is.False);
        Assert.That(ModsState.IsModEnabled.ContainsKey("Early Tech Start"), Is.False);
        Assert.That(ModsState.IsModEnabled[BaseMod], Is.True);
        Assert.That(ModsState.IsModEnabled.ContainsKey("Pulsar4x-Testing"), Is.False,
            "the old testing mod is folded into the Testing scenario");

        foreach (var mod in ModsState.AvailableMods)
        {
            Assert.That(ModsState.IsModEnabled.ContainsKey(mod.Mod.Namespace), Is.True, mod.Mod.Namespace);
            Assert.That(ModsState.IsModEnabled[mod.Mod.Namespace], Is.EqualTo(mod.Mod.DefaultEnabled), mod.Mod.Namespace);
            if (mod.Mod.ModName != mod.Mod.Namespace)
                Assert.That(ModsState.IsModEnabled.ContainsKey(mod.Mod.ModName), Is.False, mod.Mod.ModName);
        }
    }

    [Test]
    public void ExplicitWarpTechStart_HasSevenColonyBlueprintsAndTheSolStartIds()
    {
        ModsState.RefreshModsList("Data");
        var available = ModsState.AvailableMods.Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(TickedPaths(BaseMod), available, WarpTechStart);

        Assert.That(store.Colonies, Has.Count.EqualTo(7));
        Assert.That(store.Colonies.Keys, Is.EquivalentTo(new[]
        {
            "colony-earth", "colony-luna-concord", "colony-mars-outpost", "colony-ceres-depot",
            "colony-earth-amc", "colony-earth-spc", "colony-earth-ecn"
        }));
        Assert.That(store.SystemBodies, Does.ContainKey("planet-earth"));
        Assert.That(store.SystemBodies, Has.Count.EqualTo(534), "Sol and Arrakis");
        Assert.That(store.SystemBodies, Does.Not.ContainKey(HyperbolicMoon));
        Assert.That(store.Systems["system-sol"].Bodies, Does.Not.Contain(HyperbolicMoon));

        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(
            ModManifestPaths: TickedPaths(BaseMod),
            FactionName: "United Earth Corp",
            FactionAbbreviation: "UEC",
            SpeciesId: catalog.DefaultStart!.SpeciesId,
            ColonyId: catalog.DefaultStart.ColonyId!,
            SystemId: catalog.DefaultStart.SystemId!,
            BodyId: catalog.DefaultStart.BodyId!,
            EnabledSystems: systems.Select(s => s.Id).ToList(),
            MaxSystems: 10,
            MasterSeed: 12345678,
            StartingFunds: 100_000_000,
            EleStart: true,
            SMPassword: "",
            PlayerPassword: "",
            ScenarioId: WarpTechStart);
        Assert.That(request.SpeciesId, Is.EqualTo("species-human"));
        Assert.That(request.ColonyId, Is.EqualTo("colony-earth"));
        Assert.That(request.SystemId, Is.EqualTo("system-sol"));
        Assert.That(request.BodyId, Is.EqualTo("planet-earth"));

        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);

        var playerColonies = result!.Value.game.Systems
            .SelectMany(system => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == result.Value.faction.Id)
            .ToList();
        Assert.That(playerColonies, Has.Count.EqualTo(2));
        var names = playerColonies.Select(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(result.Value.faction.Id)).ToList();
        Assert.That(names.Any(n => n.Contains("Earth")), Is.True);
        Assert.That(names.Any(n => n.Contains("Mars")), Is.True);
    }

    [Test]
    public void ExplicitEarlyTech_HasOneEarthHqAndTwoShipDesigns()
    {
        ModsState.RefreshModsList("Data");
        var available = ModsState.AvailableMods.Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(TickedPaths(BaseMod), available, EarlyTech);
        Assert.That(store.Systems.ContainsKey("system-sol"), Is.True);

        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(
            ModManifestPaths: TickedPaths(BaseMod),
            FactionName: "United Earth Corp",
            FactionAbbreviation: "UEC",
            SpeciesId: catalog.DefaultStart!.SpeciesId,
            ColonyId: catalog.DefaultStart.ColonyId!,
            SystemId: catalog.DefaultStart.SystemId!,
            BodyId: catalog.DefaultStart.BodyId!,
            EnabledSystems: systems.Select(s => s.Id).ToList(),
            MaxSystems: 10,
            MasterSeed: 12345678,
            StartingFunds: 100_000_000,
            EleStart: true,
            SMPassword: "",
            PlayerPassword: "",
            ScenarioId: EarlyTech);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);

        var colonies = result!.Value.game.Systems
            .SelectMany(system => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .ToList();
        // Luna Concord is back in Early Tech since 22 Dec 2026 (c5c0a5d9c).
        Assert.That(colonies, Has.Count.EqualTo(5), "the early company, three early Earth blocs and Luna Concord");
        colonies = colonies.Where(c => c.FactionOwnerID == result.Value.faction.Id).ToList();
        Assert.That(colonies, Has.Count.EqualTo(1));
        Assert.That(colonies[0].FactionOwnerID, Is.EqualTo(result.Value.faction.Id));
        if (!colonies[0].TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(nameDB.GetName(result.Value.faction.Id),
            Is.EqualTo("Earth HQ"));

        if (!result.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.ShipDesigns.Keys,
            Is.EquivalentTo(new[] { "early-ship-design-starship", "early-ship-design-newton-tug" }));
        Assert.That(result.Value.game.Systems.Select(s => s.ID), Does.Contain("system-sol"));
    }

    [Test]
    public void TestingScenario_IsOffByDefaultAndBuildsOnWarpTechStart()
    {
        var testing = DiscoverScenarios()[TestingScenario];
        Assert.That(testing.DefaultEnabled, Is.False);
        Assert.That(testing.RequiredMods, Is.EqualTo(new[] { BaseMod }));

        var manifest = new ModLoader().DiscoverScenarios(
            GameLifecycle.ScenarioRoots(ModsState.AvailableMods.Select(m => m.Path)))[TestingScenario];
        Assert.That(manifest.RequiredScenarios, Is.EqualTo(new[] { WarpTechStart }));
    }

    [Test]
    public void HyperbolicTestMoon_LoadsOnlyWithTheTestingScenario()
    {
        ModsState.RefreshModsList("Data");
        var available = ModsState.AvailableMods.Select(m => m.Path).ToList();

        var warp = GameLifecycle.LoadModStore(TickedPaths(BaseMod), available, WarpTechStart);
        Assert.That(warp.SystemBodies, Does.Not.ContainKey(HyperbolicMoon));
        Assert.That(warp.Systems["system-sol"].Bodies, Does.Not.Contain(HyperbolicMoon));

        var testing = GameLifecycle.LoadModStore(TickedPaths(BaseMod), available, TestingScenario);
        Assert.That(testing.ScenarioNamespace, Is.EqualTo(TestingScenario));
        Assert.That(testing.SystemBodies, Does.ContainKey(HyperbolicMoon));
        Assert.That(testing.SystemBodies[HyperbolicMoon].Name, Is.EqualTo("Hyperbolic Test Moon"));
        Assert.That(testing.Systems["system-sol"].Bodies, Does.Contain(HyperbolicMoon));
        Assert.That(testing.Colonies, Does.ContainKey("colony-earth"));
        Assert.That(testing.Themes["default-theme"].FirstNames, Does.Contain("FakeFirstName1"));
        Assert.That(warp.Themes["default-theme"].FirstNames, Does.Not.Contain("FakeFirstName1"));

        // The moon is a real body in a new Testing game.
        var catalog = GameLifecycle.BuildCatalog(testing);
        var request = new NewGameRequest(
            ModManifestPaths: TickedPaths(BaseMod),
            FactionName: "United Earth Corp",
            FactionAbbreviation: "UEC",
            SpeciesId: catalog.DefaultStart!.SpeciesId,
            ColonyId: catalog.DefaultStart.ColonyId!,
            SystemId: catalog.DefaultStart.SystemId!,
            BodyId: catalog.DefaultStart.BodyId!,
            EnabledSystems: catalog.Systems.Where(s => s.StartingBodies.Count > 0).Select(s => s.Id).ToList(),
            MaxSystems: 10,
            MasterSeed: 12345678,
            StartingFunds: 100_000_000,
            EleStart: true,
            SMPassword: "",
            PlayerPassword: "",
            ScenarioId: TestingScenario);
        var result = GameLifecycle.CreateGameCore(testing, request);
        Assert.That(result, Is.Not.Null);
        var sol = result!.Value.game.Systems.Single(s => s.ID == "system-sol");
        var names = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>()
            .Select(b => (b.TryGetDataBlob<NameDB>(out var bNameDB) ? bNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName).ToList();
        Assert.That(names, Does.Contain("Hyperbolic Test Moon"));
    }
}
