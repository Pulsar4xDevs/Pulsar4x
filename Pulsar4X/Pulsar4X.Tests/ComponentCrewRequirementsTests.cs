using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Crew sanity pass (2026-12-12, docs/plans/damage-crew-requirements-notes.md): ship parts need a handful of crew,
/// not one per kg or tens per turret, and every Expanse warship has the crew bunks for the crew its parts need.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ComponentCrewRequirementsTests
{
    static readonly string[] ShipTemplateFiles =
        { "ordnance", "pointdefence", "electronics", "energy", "engines", "kinetics", "weapons", "storage" };

    static readonly string[] ExpanseSides = { "United Nations Navy", "Martian Congressional Republic Navy", "Outer Planets Alliance" };

    Game _game = null!;
    Entity _faction = null!;
    int _designs;

    FactionDataStore Data => (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _faction = FactionFactory.CreateBasicFaction(_game, "Crew", "CRW", 0);
        _faction.FactionOwnerID = _faction.Id;
    }

    // ---- the templates ----

    [Test]
    public void NoShipPartTemplate_NeedsCrewLinearInMass()
    {
        foreach (var file in ShipTemplateFiles)
        foreach (var token in JArray.Parse(File.ReadAllText($"Data/basemod/TemplateFiles/{file}.json")))
        {
            var payload = token["Payload"] ?? token;
            var mounts = (string?)payload["MountType"] ?? "";
            if (!mounts.Contains("ShipComponent"))
                continue;
            var crew = ((string?)payload["Formulas"]?["CrewReq"] ?? "0").Replace(" ", "");
            var id = (string?)payload["UniqueID"];
            Assert.That(crew, Is.Not.EqualTo("[Mass]").And.Not.EqualTo("PropertyValue('Mass')"), $"{file}/{id}: one crew per kg");
            if (crew.Contains("[Mass]"))
                Assert.That(crew, Does.Contain("Pow("), $"{file}/{id}: crew from mass must grow sub-linearly");
        }
    }

    [TestCase("ciws-turret", "Mass", 1000.0, 25000.0, 6)]
    [TestCase("point-defence-mount", "Mass", 1000.0, 25000.0, 6)]
    [TestCase("reactor", "Mass", 1000.0, 25000.0, 15)]
    [TestCase("alcubierre-warp-drive", "Mass", 500.0, 100000.0, 35)]
    [TestCase("missile-launcher", "Max Calibre", 250.0, 1500.0, 6)]
    [TestCase("ordnance-cargo-hold", "Rack Size", 2500.0, 1000000.0, 10)]
    public void ShipPart_NeedsAFewCrew_LessPerKgAsItGrows(string templateId, string property, double small, double big, int bigCrewMax)
    {
        var a = Design(templateId, (property, small));
        var b = Design(templateId, (property, big));
        TestContext.Out.WriteLine($"{templateId}: {a.MassPerUnit} kg {a.CrewReq} crew, {b.MassPerUnit} kg {b.CrewReq} crew");
        Assert.That(a.CrewReq, Is.InRange(1, 2), "the small part");
        Assert.That(b.CrewReq, Is.InRange(a.CrewReq, bigCrewMax), "the big part");
        Assert.That(b.CrewReq / (double)b.MassPerUnit, Is.LessThan(a.CrewReq / (double)a.MassPerUnit), "less crew per kg");
    }

    // ---- the Expanse warships ----

    [Test]
    public void EveryExpanseWarship_HasBunksForItsCrew_AndASensibleCrew()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var sides = created.Game.Factions.Values
            .Where(f => f.HasDataBlob<FactionInfoDB>() && f.HasDataBlob<NameDB>() && ExpanseSides.Contains((f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName))
            .ToList();
        Assert.That(sides, Has.Count.EqualTo(3));

        foreach (var side in sides)
        {
            if (!side.TryGetDataBlob<NameDB>(out var sideNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            var name = sideNameDB.DefaultName;
            if (!side.TryGetDataBlob<FactionInfoDB>(out var sideFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var warships = sideFactionInfoDB.ShipDesigns.Values.Where(d => d.UniqueID.StartsWith("flashpoint-ship-")).ToList();
            Assert.That(warships, Has.Count.EqualTo(9), name);
            foreach (var design in warships)
            {
                int berths = ShipCrew.Berths(design.Components);
                TestContext.Out.WriteLine($"{name}: {design.Name} {design.MassPerUnit / 1000.0:F0} t, crew {design.CrewReq}, bunks {berths}");
                Assert.That(design.NeedsCaptain, Is.True, design.Name);
                Assert.That(berths, Is.GreaterThanOrEqualTo(design.CrewReq), $"{name}: {design.Name} crew bunks");
                Assert.That(ShipCrew.DesignCrewWarnings(design.Components), Is.Empty, $"{name}: {design.Name}");
                int crewMax = design.Name.Contains("Battleship") || design.Name.Contains("Dreadnought") ? 500
                    : design.Name.Contains("Cruiser") || design.Name.Contains("Heavy Gunship") ? 150
                    : 40;
                Assert.That(design.CrewReq, Is.InRange(5, crewMax), $"{name}: {design.Name} total crew");
                foreach (var (part, _) in design.Components)
                    Assert.That(part.CrewReq, Is.InRange(0, 8), $"{design.Name}: {part.Name}");
            }

            // The ships at sea start fully crewed.
            foreach (var ship in created.System.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == side.Id))
                Assert.That(ShipCrew.IsUnderCrewed(ship), Is.False, $"{name}: {(ship.TryGetDataBlob<NameDB>(out var shipNameDB) ? shipNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName} is under-crewed");
        }
    }

    // ---- helpers ----

    ComponentDesign Design(string templateId, params (string key, double value)[] properties)
    {
        Data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-crewreq-" + (++_designs),
            Name = templateId,
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property { Key = p.key, Value = new JValue(p.value) }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }
}
