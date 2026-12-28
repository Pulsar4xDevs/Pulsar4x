using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog item 22 (plans/scenario-creator.md, Designs): a scenario's designs draft names its
/// templates and designs by id, and every id that is not loaded is reported by name, all at once,
/// before anything is written. The engine's start check also names a component design whose
/// TemplateId is not a loaded template, which used to go unnoticed.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class ScenarioDesignValidationTests
{
    private static ScenarioDesignCatalog Catalog() => new ()
    {
        Templates = new Dictionary<string, List<string>>
        {
            ["crew-quarters"] = new () { "Berths" },
            ["passive-sensor"] = new () { "Antenna Size" },
        },
        ComponentDesignIds = new HashSet<string> { "default-design-crew-quarters-1", "default-design-sensor" },
        ShipDesignIds = new HashSet<string> { "default-ship-design-courier" },
        ShipDesignComponents = new Dictionary<string, List<string>>
        {
            ["default-ship-design-courier"] = new () { "default-design-sensor" },
        },
        ArmorIds = new HashSet<string> { "plastic-armor" },
        Colonies = new Dictionary<string, StartingOwnerDraft>
        {
            ["colony-earth"] = new () { Kind = StartingOwnerKind.Colony, Id = "colony-earth" },
        },
        Factions = new Dictionary<string, StartingOwnerDraft>
        {
            ["faction-strata-survey"] = new () { Kind = StartingOwnerKind.Faction, Id = "faction-strata-survey" },
        },
    };

    private static ComponentDesignDraft Bunk(string templateId = "crew-quarters") => new ()
    {
        Id = "user-crew-quarters-7",
        Name = "Crew Bunk 7",
        TemplateId = templateId,
        Properties = new () { new () { Key = "Berths", Value = 7 } },
    };

    private static ShipDesignDraft Ship(params string[] componentIds) => new ()
    {
        Id = "user-ship-bunkhouse",
        Name = "Bunkhouse",
        ArmorId = "plastic-armor",
        ArmorThickness = 1,
        Components = componentIds.Select(id => new DesignAmountDraft { Id = id, Amount = 1 }).ToList(),
    };

    [Test]
    public void ValidDraft_HasNoProblems()
    {
        var designs = new ScenarioDesignsDraft
        {
            ComponentDesigns = { Bunk() },
            ShipDesigns = { Ship("user-crew-quarters-7", "default-design-sensor") },
            Owners =
            {
                new StartingOwnerDraft
                {
                    Kind = StartingOwnerKind.Colony,
                    Id = "colony-earth",
                    ComponentDesigns = { "user-crew-quarters-7", "default-design-sensor" },
                    ShipDesigns = { "user-ship-bunkhouse", "default-ship-design-courier" },
                    Ships = { new StartingShipDraft { FleetName = "Bunk Fleet", DesignId = "user-ship-bunkhouse", Name = "Bunkhouse I" } },
                },
            },
        };

        Assert.That(ScenarioDesignRules.Validate(designs, Catalog()), Is.Empty);
    }

    [Test]
    public void MistypedTemplateId_IsNamed()
    {
        var designs = new ScenarioDesignsDraft { ComponentDesigns = { Bunk("crew-quarters 7") } };

        var problems = ScenarioDesignRules.Validate(designs, Catalog());

        Assert.That(problems, Is.EqualTo(new[]
        {
            "Component design 'user-crew-quarters-7': the template 'crew-quarters 7' is not a loaded component template.",
        }));
    }

    [Test]
    public void PropertyTheTemplateDoesNotHave_IsNamed()
    {
        var bunk = Bunk();
        bunk.Properties.Add(new DesignPropertyDraft { Key = "Bunks", Value = 3 });

        var problems = ScenarioDesignRules.Validate(new ScenarioDesignsDraft { ComponentDesigns = { bunk } }, Catalog());

        Assert.That(problems, Is.EqualTo(new[]
        {
            "Component design 'user-crew-quarters-7': the template 'crew-quarters' has no property 'Bunks'.",
        }));
    }

    [Test]
    public void ShipComponentThatIsNotLoaded_IsNamed()
    {
        var designs = new ScenarioDesignsDraft { ShipDesigns = { Ship("default-design-crew-quarters-7") } };

        var problems = ScenarioDesignRules.Validate(designs, Catalog());

        Assert.That(problems, Is.EqualTo(new[]
        {
            "Ship design 'user-ship-bunkhouse': the component design 'default-design-crew-quarters-7' is not in the base or this scenario.",
        }));
    }

    [Test]
    public void ShipArmorThatIsNotLoaded_AndAZeroAmount_AreNamed()
    {
        var ship = Ship("default-design-sensor");
        ship.ArmorId = "paper-armor";
        ship.Components[0].Amount = 0;

        var problems = ScenarioDesignRules.Validate(new ScenarioDesignsDraft { ShipDesigns = { ship } }, Catalog());

        Assert.That(problems, Is.EquivalentTo(new[]
        {
            "Ship design 'user-ship-bunkhouse': the armor 'paper-armor' is not a loaded armor.",
            "Ship design 'user-ship-bunkhouse': the amount of 'default-design-sensor' must be at least 1.",
        }));
    }

    [Test]
    public void FactionAndColonyDesignsThatAreNotLoaded_AreNamed()
    {
        var designs = new ScenarioDesignsDraft
        {
            Owners =
            {
                new StartingOwnerDraft
                {
                    Kind = StartingOwnerKind.Faction,
                    Id = "faction-strata-survey",
                    ComponentDesigns = { "default-design-crew-quarters-7" },
                },
                new StartingOwnerDraft
                {
                    Kind = StartingOwnerKind.Colony,
                    Id = "colony-earth",
                    ShipDesigns = { "default-ship-design-starship" },
                },
                new StartingOwnerDraft { Kind = StartingOwnerKind.Colony, Id = "colony-atlantis" },
            },
        };

        var problems = ScenarioDesignRules.Validate(designs, Catalog());

        Assert.That(problems, Is.EquivalentTo(new[]
        {
            "Faction 'faction-strata-survey': the component design 'default-design-crew-quarters-7' is not in the base or this scenario.",
            "Colony 'colony-earth': the ship design 'default-ship-design-starship' is not in the base or this scenario.",
            "Colony 'colony-atlantis' is not a colony in the base scenario.",
        }));
    }

    [Test]
    public void OwnerShipDesignNeedsItsComponents_AndStartingShipNeedsItsDesign()
    {
        var designs = new ScenarioDesignsDraft
        {
            Owners =
            {
                new StartingOwnerDraft
                {
                    Kind = StartingOwnerKind.Colony,
                    Id = "colony-earth",
                    ShipDesigns = { "default-ship-design-courier" },
                    Ships = { new StartingShipDraft { FleetName = "F", DesignId = "user-ship-bunkhouse", Name = "Bunkhouse I" } },
                },
            },
        };

        var problems = ScenarioDesignRules.Validate(designs, Catalog());

        Assert.That(problems, Is.EquivalentTo(new[]
        {
            "Colony 'colony-earth': the ship design 'default-ship-design-courier' uses the component design 'default-design-sensor', which is not in its component designs.",
            "Colony 'colony-earth': the starting ship 'Bunkhouse I' uses the ship design 'user-ship-bunkhouse', which is not in its ship designs.",
        }));
    }

    [Test]
    public void WriterRefusesABadDraft_ListingEveryProblem()
    {
        var store = GameSetup.LoadModStore(new[] { "Data/basemod/modInfo.json" }, new[] { "Data/basemod/modInfo.json" }, "Pulsar4x.Scenario.WarpTechStart");
        var designs = new ScenarioDesignsDraft
        {
            ComponentDesigns = { Bunk("crew-quarters 7") },
            ShipDesigns = { Ship("default-design-crew-quarters-77") },
        };

        var ex = Assert.Throws<System.InvalidOperationException>(() => ScenarioDesignWriter.Build(designs, store));

        Assert.That(ex!.Message, Does.StartWith("The designs cannot be saved."));
        Assert.That(ex.Message, Does.Contain("the template 'crew-quarters 7' is not a loaded component template."));
        Assert.That(ex.Message, Does.Contain("the component design 'default-design-crew-quarters-77' is not in the base or this scenario."));
    }

    [Test]
    public void EngineStartCheck_NamesAComponentDesignWithAnUnloadedTemplate()
    {
        var store = GameSetup.LoadModStore(new[] { "Data/basemod/modInfo.json" }, new[] { "Data/basemod/modInfo.json" }, "Pulsar4x.Scenario.WarpTechStart");
        Assert.That(ModDataReferences.FindMissing(store), Is.Empty, "the shipped data has no missing reference");

        // A design a start builds, with a mistyped template: before, the start reached the design
        // factory and failed there with a bare exception that named no file or object.
        var bad = new ComponentDesignBlueprint { UniqueID = "user-crew-quarters-7", Name = "Crew Bunk 7", TemplateId = "crew-quarters 7" };
        store.ComponentDesigns[bad.UniqueID] = bad;
        store.Factions["faction-strata-survey"].ComponentDesigns!.Add(bad.UniqueID);

        var errors = ModDataReferences.FindMissing(store);

        Assert.That(errors.Select(e => e.ToString()), Has.Some.Contains(
            "ComponentDesignBlueprint 'user-crew-quarters-7' field 'TemplateId' refers to 'crew-quarters 7'"));
    }
}
