using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog item 22 (plans/scenario-creator.md, Designs): the scenario creator saves a new component
/// design, a starter ship design using it, and the colony and faction lists that name them, into
/// one consistent set of data files, and a new game on that scenario has the design and the ship.
/// </summary>
[TestFixture]
public class ScenarioDesignWriterTests
{
    private const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    private const string BaseModPath = "Data/basemod/modInfo.json";
    private const string BunkId = "user-crew-quarters-12";
    private const string ShipId = "user-ship-bunkhouse";

    private static readonly IReadOnlyList<string> ModPaths = new[] { BaseModPath };

    private string _root = "";
    private UserScenarioStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "user-scenarios-" + Guid.NewGuid().ToString("N"));
        _store = new UserScenarioStore(_root, () => ModPaths);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    /// <summary>A Warp Tech draft with a 12-berth crew quarters, a starter ship with it in place of
    /// the Starship's 7-berth quarters, Earth knowing both and flying one, and Strata Survey knowing
    /// the quarters. Also used by <see cref="ScenarioScoreTests"/>.</summary>
    internal static ScenarioDraft DraftWithBunkhouse(UserScenarioStore store, string name)
    {
        var (draft, _) = store.NewDraft(ModPaths, WarpTechStart);
        draft.Name = name;
        var catalog = store.DesignCatalog(ModPaths, WarpTechStart);

        draft.Designs.ComponentDesigns.Add(new ComponentDesignDraft
        {
            Id = BunkId,
            Name = "Crew Quarters 12",
            TemplateId = "crew-quarters",
            Properties = { new DesignPropertyDraft { Key = "Berths", Value = 12 } },
        });
        draft.Designs.ShipDesigns.Add(new ShipDesignDraft
        {
            Id = ShipId,
            Name = "Bunkhouse",
            ArmorId = "plastic-armor",
            ArmorThickness = 1,
            Components =
            {
                new DesignAmountDraft { Id = "default-design-passive-sensor-s50", Amount = 1 },
                new DesignAmountDraft { Id = "default-design-bridge-well", Amount = 1 },
                new DesignAmountDraft { Id = BunkId, Amount = 1 },
                new DesignAmountDraft { Id = "default-design-fuel-tank-1500", Amount = 1 },
                new DesignAmountDraft { Id = "default-design-cargo-hold-1t", Amount = 1 },
                new DesignAmountDraft { Id = "default-design-raptor", Amount = 3 },
                new DesignAmountDraft { Id = "default-design-reactor-2t", Amount = 1 },
            },
        });

        var earth = catalog.Colonies["colony-earth"];
        earth.ComponentDesigns.Add(BunkId);
        earth.ShipDesigns.Add(ShipId);
        earth.Ships.Add(new StartingShipDraft { FleetName = "Freight Fleet", DesignId = ShipId, Name = "Bunkhouse I" });
        draft.Designs.Owners.Add(earth);

        var strata = catalog.Factions["faction-strata-survey"];
        strata.ComponentDesigns.Add(BunkId);
        draft.Designs.Owners.Add(strata);

        return draft;
    }

    private static JArray ReadInstructions(string path) => JArray.Parse(File.ReadAllText(path));

    [Test]
    public void BadTemplateId_IsRefused_AndNothingIsWritten()
    {
        var draft = DraftWithBunkhouse(_store, "Typo");
        draft.Designs.ComponentDesigns[0].TemplateId = "crew-quarters 7";

        var ex = Assert.Throws<InvalidOperationException>(() => _store.Save(draft));

        Assert.That(ex!.Message, Does.Contain($"Component design '{BunkId}': the template 'crew-quarters 7' is not a loaded component template."));
        Assert.That(Directory.Exists(Path.Combine(_root, "typo")), Is.False);
        Assert.That(draft.FolderName, Is.Empty);
    }

    [Test]
    public void Save_WritesEveryDesignFileConsistently_AndLoadReadsTheDraftBack()
    {
        var draft = DraftWithBunkhouse(_store, "Bunk Start");

        string manifestPath = _store.Save(draft);
        string folder = Path.GetDirectoryName(manifestPath)!;

        var manifest = JsonConvert.DeserializeObject<ScenarioManifest>(File.ReadAllText(manifestPath))!;
        Assert.That(manifest.DataFiles, Is.EqualTo(new[] { "species.json", "componentDesigns.json", "shipDesigns.json", "colonies.json", "factions.json" }));

        var component = (JObject)ReadInstructions(Path.Combine(folder, "componentDesigns.json")).Single();
        Assert.That((string?)component["Type"], Is.EqualTo("ComponentDesign"));
        Assert.That((string?)component["Payload"]!["UniqueId"], Is.EqualTo(BunkId));
        Assert.That((string?)component["Payload"]!["TemplateId"], Is.EqualTo("crew-quarters"));
        var berths = component["Payload"]!["Properties"]![0]!;
        Assert.That((string?)berths["Key"], Is.EqualTo("Berths"));
        Assert.That(berths["Value"]!.Type, Is.EqualTo(JTokenType.Integer), "a whole number is written as the integer the shipped designs use");

        var ship = (JObject)ReadInstructions(Path.Combine(folder, "shipDesigns.json")).Single();
        Assert.That((string?)ship["Payload"]!["UniqueID"], Is.EqualTo(ShipId));
        Assert.That(ship["Payload"]!["Components"]!.Select(c => (string?)c["Id"]), Does.Contain(BunkId));
        Assert.That(ship["Payload"]!["Armor"]!["TopBottomThickness"], Is.Null, "as thick as the sides: not written");

        // The colony is a whole copy of the base entry, so the loader keeps its funds and flags.
        var colony = ReadInstructions(Path.Combine(folder, "colonies.json")).Single()["Payload"]!;
        Assert.That((string?)colony["UniqueID"], Is.EqualTo("colony-earth"));
        Assert.That((double?)colony["LongitudeDeg"], Is.EqualTo(1.4));
        Assert.That((long?)colony["StartingCrewPool"], Is.EqualTo(10));
        Assert.That(colony["ComponentDesigns"]!.Select(t => (string?)t), Does.Contain(BunkId).And.Contain("default-design-crew-quarters-7"));
        Assert.That(colony["ShipDesigns"]!.Select(t => (string?)t), Does.Contain(ShipId).And.Contain("default-ship-design-starship"));
        var freight = colony["Fleets"]!.Single(f => (string?)f["Name"] == "Freight Fleet");
        Assert.That(freight["Ships"]!.Select(s => (string?)s["Name"]), Is.EqualTo(new[] { "Planet Express Ship", "Bunkhouse I" }));

        var faction = ReadInstructions(Path.Combine(folder, "factions.json")).Single()["Payload"]!;
        Assert.That((string?)faction["UniqueID"], Is.EqualTo("faction-strata-survey"));
        Assert.That((int?)faction["StartingFunds"], Is.EqualTo(100));
        Assert.That(faction["ComponentDesigns"]!.Select(t => (string?)t), Does.Contain(BunkId));

        var loaded = _store.Load(draft.FolderName);
        Assert.That(loaded.Designs.ComponentDesigns.Single().TemplateId, Is.EqualTo("crew-quarters"));
        Assert.That(loaded.Designs.ShipDesigns.Single().Components.Select(c => c.Id), Does.Contain(BunkId));
        Assert.That(loaded.Designs.Owners.Select(o => (o.Kind, o.Id)), Is.EqualTo(new[]
        {
            (StartingOwnerKind.Colony, "colony-earth"),
            (StartingOwnerKind.Faction, "faction-strata-survey"),
        }));
        Assert.That(loaded.Designs.Owners[0].Ships.Single().Name, Is.EqualTo("Bunkhouse I"));
    }

    [Test]
    public void ReSaveWithoutDesigns_RemovesTheDesignFiles()
    {
        var draft = DraftWithBunkhouse(_store, "Cleared");
        string manifestPath = _store.Save(draft);
        string folder = Path.GetDirectoryName(manifestPath)!;

        draft.Designs = new ScenarioDesignsDraft();
        _store.Save(draft);

        var manifest = JsonConvert.DeserializeObject<ScenarioManifest>(File.ReadAllText(manifestPath))!;
        Assert.That(manifest.DataFiles, Is.EqualTo(new[] { "species.json" }));
        Assert.That(Directory.GetFiles(folder).Select(Path.GetFileName),
            Is.EquivalentTo(new[] { "scenarioInfo.json", "species.json", "creator.json" }));
        Assert.That(_store.Load(draft.FolderName).Designs.IsEmpty, Is.True);
    }

    [Test]
    public void NewComponentDesignAndStarterShip_LoadInANewGame()
    {
        var draft = DraftWithBunkhouse(_store, "Bunk Game");
        string manifestPath = _store.Save(draft);

        var modStore = GameSetup.LoadModStore(ModPaths, ModPaths, null, manifestPath);
        Assert.That(modStore.ComponentDesigns[BunkId].TemplateId, Is.EqualTo("crew-quarters"));
        Assert.That(modStore.ShipDesigns[ShipId].Armor.TopBottomThickness, Is.Null, "left out of the file: as thick as the sides");
        var catalog = GameLifecycle.BuildCatalog(modStore);
        var request = NewGameRequests.FromDefaultStart(catalog, ModPaths, "Bunk Corp", "BC", 12345678, manifestPath);

        var result = GameLifecycle.CreateGameCore(modStore, request);
        Assert.That(result, Is.Not.Null);
        var (game, faction, _, _) = result!.Value;

        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.InternalComponentDesigns.ContainsKey(BunkId), Is.True, "the player faction knows the new crew quarters");
        Assert.That(info.ShipDesigns.ContainsKey(ShipId), Is.True, "the player faction knows the starter ship design");

        var ship = game.Systems
            .SelectMany(system => system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.FactionOwnerID == faction.Id && (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(faction.Id) == "Bunkhouse I");
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        var design = shipInfoDB.Design;
        Assert.That(design.UniqueID, Is.EqualTo(ShipId));
        Assert.That(design.Components.Any(c => c.design.UniqueID == BunkId), Is.True, "the ship carries the new crew quarters");

        var strata = game.Factions.Values.Single(f => f.TryGetDataBlob<FactionInfoDB>(out var i) && i.InternalComponentDesigns.ContainsKey(BunkId) && f.Id != faction.Id);
        if (!strata.TryGetDataBlob<NameDB>(out var strataNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(strataNameDB.DefaultName, Is.EqualTo("Strata Survey"));
    }
}
