using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Carbon fibre is locked at a normal start and opened by Composite Materials, which Industrial Base opens.
/// </summary>
[TestFixture]
public class CompositeMaterialsTechTests
{
    const string Tech = "tech-composite-materials";
    const string CarbonFibre = "carbon-fibre";

    static Game Start(string scenario, out Entity player)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(created, Is.Not.Null);
        player = created!.Value.faction;
        return created.Value.game;
    }

    static void AssertLocked(FactionDataStore data, string who)
    {
        Assert.That(data.LockedCargoGoods.Contains(CarbonFibre), Is.True, who + ": carbon fibre is locked");
        Assert.That(data.CargoGoods.Contains(CarbonFibre), Is.False, who + ": carbon fibre is not a cargo good yet");
    }

    static void AssertUnlocked(FactionDataStore data, string who)
    {
        Assert.That(data.CargoGoods.Contains(CarbonFibre), Is.True, who + ": carbon fibre is a cargo good");
        Assert.That(data.LockedCargoGoods.Contains(CarbonFibre), Is.False, who + ": carbon fibre is no longer locked");
    }

    [Test]
    public void NoScenario_StartsWithCompositeMaterialsOrCarbonFibre()
    {
        foreach (var file in Directory.GetFiles("Data/scenarios", "colonies.json", SearchOption.AllDirectories))
        {
            foreach (var colony in JArray.Parse(File.ReadAllText(file)))
            {
                var payload = colony["Payload"] ?? colony;
                var id = file + " " + (string?)payload["UniqueID"];
                foreach (var list in new[] { "StartingItems", "StartingResearchable" })
                {
                    var items = (payload[list] ?? new JArray()).Select(t => (string?)t).ToList();
                    Assert.That(items, Does.Not.Contain(Tech).And.Not.Contain(CarbonFibre), id + " " + list);
                }
            }
        }
    }

    [Test]
    public void EarlyTechPlayer_CarbonFibreWaitsForCompositeMaterials_AfterIndustrialBase()
    {
        Start("Pulsar4x.Scenario.EarlyTech", out var player);
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;

        AssertLocked(data, "start");
        Assert.That(data.Techs.ContainsKey(Tech), Is.False, "Composite Materials waits for Industrial Base");

        data.IncrementTechLevel("tech-industry-basics");
        Assert.That(data.IsResearchable(Tech), Is.True);
        Assert.That(data.Techs[Tech].Level, Is.EqualTo(0));
        Assert.That(data.Techs[Tech].ResearchCost, Is.EqualTo(1000));
        AssertLocked(data, "after Industrial Base");

        data.IncrementTechLevel(Tech);
        AssertUnlocked(data, "after Composite Materials");
        Assert.That(data.IsResearchable(Tech), Is.False, "one level");
    }

    [Test]
    public void WarpTechPlayerAndEarthBlocs_StartWithCarbonFibreLocked_AndTheTechOpensIt()
    {
        var game = Start("Pulsar4x.Scenario.WarpTechStart", out var player);
        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
        var blocs = new[] { "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" }
            .Select(name => colonies.Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name).GetFactionOwner);

        foreach (var faction in blocs.Prepend(player))
        {
            if (!faction.TryGetDataBlob<NameDB>(out var factionNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            var who = factionNameDB.DefaultName;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionFactionInfoDB.Data;
            Assert.That(data.Techs["tech-industry-basics"].Level, Is.EqualTo(1), who + ": Industrial Base is a starting item");
            Assert.That(data.IsResearchable(Tech), Is.True, who);
            Assert.That(data.Techs[Tech].Level, Is.EqualTo(0), who);
            AssertLocked(data, who);

            data.IncrementTechLevel(Tech);
            AssertUnlocked(data, who);
        }
    }

    [Test]
    public void ResearchedInALab_CarbonFibreIsSomethingTheLinesCanMake()
    {
        Start("Pulsar4x.Scenario.WarpTechStart", out var player);
        var info = player.Blob<FactionInfoDB>();
        Assert.That(info.IndustryDesigns.ContainsKey(CarbonFibre), Is.False);
        info.Data.Techs[Tech].ResearchCost = 1;

        var researcher = new ResearcherDB(null!)
        {
            PointsPerDay = new ModifiableValue<int>(1_000),
            CostPerDay = new ModifiableValue<decimal>(0),
        };
        researcher.TechQueue.Enqueue(Tech);
        var lab = Entity.Create(player.Id);
        info.Colonies.First(c => c.IsValid).Manager!.AddEntity(lab, new List<BaseDataBlob> { researcher });
        new ResearchProcessor().DoResearch(lab);

        AssertUnlocked(info.Data, "after the lab");
        Assert.That(info.IndustryDesigns[CarbonFibre], Is.SameAs(info.Data.CargoGoods.GetMaterial(CarbonFibre)));
    }

    [Test]
    public void ACarbonFibreTank_NeedsCompositeMaterials_ForItsShellMaterial()
    {
        Start("Pulsar4x.Scenario.EarlyTech", out var player);
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = playerFactionInfoDB.Data;
        data.Unlock("fuel-tank");

        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "tank-carbon-fibre",
            Name = "tank-carbon-fibre",
            TemplateId = "fuel-tank",
            Properties = new()
            {
                new ComponentDesignBlueprint.Property { Key = "Shell Material", Value = new JValue(CarbonFibre) },
                new ComponentDesignBlueprint.Property { Key = "Tank Volume", Value = new JValue(1000) },
            },
        };
        ComponentDesign tank;
        ComponentDesigner.StartResearched = true;
        try { tank = ComponentDesignFromJson.Create(player, data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }

        // The design costs carbon fibre, which the faction cannot stock or make until the tech is researched.
        Assert.That(tank.ResourceCosts.Keys, Is.EquivalentTo(new[] { CarbonFibre }));
        AssertLocked(data, "before research");

        data.IncrementTechLevel("tech-industry-basics");
        AssertLocked(data, "after Industrial Base");
        data.IncrementTechLevel(Tech);
        AssertUnlocked(data, "after Composite Materials");
    }
}
