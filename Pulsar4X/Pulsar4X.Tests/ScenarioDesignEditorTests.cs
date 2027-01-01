using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog item 22, slice 2 (plans/scenario-creator.md, Designs): the edits the creator's Designs
/// section makes, without ImGui. A component design made from a template, a starter ship built from
/// it, and an owner ticked to know and fly it pass the checks and load in a new game.
/// </summary>
[TestFixture]
public class ScenarioDesignEditorTests
{
    private const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    private static readonly IReadOnlyList<string> ModPaths = new[] { "Data/basemod/modInfo.json" };

    private static ScenarioDesignCatalog Catalog() => new ()
    {
        Templates = new Dictionary<string, List<string>>
        {
            ["crew-quarters"] = new () { "Berths", "Mass" },
            ["passive-sensor"] = new () { "Antenna Size" },
        },
        ComponentDesignIds = new HashSet<string> { "default-design-sensor", "user-crew-quarters-1" },
        ShipDesignIds = new HashSet<string> { "default-ship-design-courier" },
        ShipDesignComponents = new Dictionary<string, List<string>>
        {
            ["default-ship-design-courier"] = new () { "default-design-sensor" },
        },
        BaseShipDesigns = new Dictionary<string, ShipDesignDraft>
        {
            ["default-ship-design-courier"] = new ()
            {
                Id = "default-ship-design-courier",
                Name = "Courier",
                ArmorId = "plastic-armor",
                ArmorThickness = 2,
                ArmorTopBottomThickness = 1,
                Components = { new DesignAmountDraft { Id = "default-design-sensor", Amount = 1 } },
            },
        },
        ArmorIds = new HashSet<string> { "plastic-armor" },
        Colonies = new Dictionary<string, StartingOwnerDraft>
        {
            ["colony-earth"] = new ()
            {
                Kind = StartingOwnerKind.Colony,
                Id = "colony-earth",
                ComponentDesigns = { "default-design-sensor" },
                ShipDesigns = { "default-ship-design-courier" },
            },
        },
        Factions = new Dictionary<string, StartingOwnerDraft>(),
    };

    [Test]
    public void AddComponentDesign_GetsAFreeIdOnItsTemplate()
    {
        var catalog = Catalog();
        var designs = new ScenarioDesignsDraft();

        var first = ScenarioDesignEditor.AddComponentDesign(designs, catalog, "crew-quarters");
        var second = ScenarioDesignEditor.AddComponentDesign(designs, catalog, "crew-quarters");

        Assert.That(first.Id, Is.EqualTo("user-crew-quarters-2"), "-1 is a base id");
        Assert.That(second.Id, Is.EqualTo("user-crew-quarters-3"));
        Assert.That(first.TemplateId, Is.EqualTo("crew-quarters"));
        Assert.That(first.Properties, Is.Empty);
        Assert.That(ScenarioDesignRules.Validate(designs, catalog), Is.Empty);
    }

    [Test]
    public void SetTemplate_DropsPropertiesTheNewTemplateLacks_AndUnsetListsTheRest()
    {
        var catalog = Catalog();
        var design = new ComponentDesignDraft
        {
            Id = "x",
            Name = "X",
            TemplateId = "crew-quarters",
            Properties = { new DesignPropertyDraft { Key = "Berths", Value = 12 } },
        };

        Assert.That(ScenarioDesignEditor.UnsetProperties(design, catalog), Is.EqualTo(new[] { "Mass" }));

        ScenarioDesignEditor.SetTemplate(design, "passive-sensor", catalog);

        Assert.That(design.TemplateId, Is.EqualTo("passive-sensor"));
        Assert.That(design.Properties, Is.Empty);
        Assert.That(ScenarioDesignEditor.UnsetProperties(design, catalog), Is.EqualTo(new[] { "Antenna Size" }));
    }

    [Test]
    public void CopyBaseShipDesign_TweakKeepsTheId_CopyGetsANewOne_AndTheCatalogIsUntouched()
    {
        var catalog = Catalog();
        var designs = new ScenarioDesignsDraft();

        var tweak = ScenarioDesignEditor.CopyBaseShipDesign(designs, catalog, "default-ship-design-courier", keepId: true);
        var copy = ScenarioDesignEditor.CopyBaseShipDesign(designs, catalog, "default-ship-design-courier", keepId: false);
        tweak.Components[0].Amount = 4;

        Assert.That(tweak.Id, Is.EqualTo("default-ship-design-courier"));
        Assert.That((tweak.ArmorThickness, tweak.ArmorTopBottomThickness), Is.EqualTo((2, 1)));
        Assert.That(copy.Id, Is.EqualTo("default-ship-design-courier-1"));
        Assert.That(copy.Components.Single().Amount, Is.EqualTo(1));
        Assert.That(catalog.BaseShipDesigns["default-ship-design-courier"].Components.Single().Amount, Is.EqualTo(1));
        Assert.That(ScenarioDesignRules.Validate(designs, catalog), Is.Empty);
    }

    [Test]
    public void AddComponent_RaisesTheAmountOfOneAlreadyOnTheShip()
    {
        var ship = new ShipDesignDraft();

        ScenarioDesignEditor.AddComponent(ship, "default-design-sensor");
        ScenarioDesignEditor.AddComponent(ship, "default-design-sensor");

        Assert.That(ship.Components.Single().Amount, Is.EqualTo(2));
    }

    [Test]
    public void CustomiseOwner_CopiesTheBaseLists_Once()
    {
        var catalog = Catalog();
        var designs = new ScenarioDesignsDraft();

        var owner = ScenarioDesignEditor.CustomiseOwner(designs, catalog, StartingOwnerKind.Colony, "colony-earth");
        owner.ComponentDesigns.Add("user-crew-quarters-1");

        Assert.That(ScenarioDesignEditor.CustomiseOwner(designs, catalog, StartingOwnerKind.Colony, "colony-earth"), Is.SameAs(owner));
        Assert.That(designs.Owners, Has.Count.EqualTo(1));
        Assert.That(owner.ShipDesigns, Is.EqualTo(new[] { "default-ship-design-courier" }));
        Assert.That(catalog.Colonies["colony-earth"].ComponentDesigns, Is.EqualTo(new[] { "default-design-sensor" }), "the base lists are not changed");
        Assert.That(ScenarioDesignEditor.FindOwner(designs, StartingOwnerKind.Faction, "colony-earth"), Is.Null);
    }

    [Test]
    public void TickingAShipDesign_TicksItsComponents_SoTheOwnerPassesTheChecks()
    {
        var catalog = Catalog();
        var designs = new ScenarioDesignsDraft();
        var bunk = ScenarioDesignEditor.AddComponentDesign(designs, catalog, "crew-quarters");
        var ship = ScenarioDesignEditor.AddShipDesign(designs, catalog);
        ScenarioDesignEditor.AddComponent(ship, bunk.Id);
        var owner = ScenarioDesignEditor.CustomiseOwner(designs, catalog, StartingOwnerKind.Colony, "colony-earth");

        ScenarioDesignEditor.SetShipDesignKnown(owner, designs, catalog, ship.Id, true);
        owner.Ships.Add(new StartingShipDraft { FleetName = "Home", DesignId = ship.Id, Name = "Bunk I" });

        Assert.That(owner.ComponentDesigns, Does.Contain(bunk.Id));
        Assert.That(ScenarioDesignRules.Validate(designs, catalog), Is.Empty);

        ScenarioDesignEditor.SetShipDesignKnown(owner, designs, catalog, ship.Id, false);
        Assert.That(owner.ShipDesigns, Does.Not.Contain(ship.Id));
        Assert.That(owner.ComponentDesigns, Does.Contain(bunk.Id), "unticking a ship leaves its components");
        Assert.That(ScenarioDesignRules.Validate(designs, catalog), Has.Some.Contains("which is not in its ship designs"));
    }

    [Test]
    public void ADesignAndStarterShipMadeWithTheEditor_LoadInANewGame()
    {
        string root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "user-scenarios-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new UserScenarioStore(root, () => ModPaths);
            var (draft, _) = store.NewDraft(ModPaths, WarpTechStart);
            draft.Name = "Editor Bunk";
            var catalog = store.DesignCatalog(ModPaths, WarpTechStart);
            var designs = draft.Designs;

            var bunk = ScenarioDesignEditor.AddComponentDesign(designs, catalog, "crew-quarters");
            bunk.Properties.Add(new DesignPropertyDraft { Key = "Berths", Value = 12 });
            // A copy of the Starship with the new quarters in place of its own.
            var ship = ScenarioDesignEditor.CopyBaseShipDesign(designs, catalog, "default-ship-design-starship", keepId: false);
            ship.Components.RemoveAll(c => c.Id == "default-design-crew-quarters-7");
            ScenarioDesignEditor.AddComponent(ship, bunk.Id);
            var earth = ScenarioDesignEditor.CustomiseOwner(designs, catalog, StartingOwnerKind.Colony, "colony-earth");
            ScenarioDesignEditor.SetShipDesignKnown(earth, designs, catalog, ship.Id, true);
            earth.Ships.Add(new StartingShipDraft { FleetName = "Freight Fleet", DesignId = ship.Id, Name = "Editor Bunk I" });

            Assert.That(ScenarioDesignRules.Validate(designs, catalog), Is.Empty);
            string manifestPath = store.Save(draft);

            var modStore = GameSetup.LoadModStore(ModPaths, ModPaths, null, manifestPath);
            var request = NewGameRequests.FromDefaultStart(GameLifecycle.BuildCatalog(modStore), ModPaths, "Bunk Corp", "BC", 12345678, manifestPath);
            var result = GameLifecycle.CreateGameCore(modStore, request);
            Assert.That(result, Is.Not.Null);
            var (game, faction, _, _) = result!.Value;

            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(factionInfoDB.InternalComponentDesigns.ContainsKey(bunk.Id), Is.True);
            var built = game.Systems
                .SelectMany(system => system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                .Single(s => s.FactionOwnerID == faction.Id && (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(faction.Id) == "Editor Bunk I");
            if (!built.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            var design = shipInfoDB.Design;
            Assert.That(design.UniqueID, Is.EqualTo(ship.Id));
            Assert.That(design.Components.Any(c => c.design.UniqueID == bunk.Id), Is.True);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
