using System;
using System.Collections.Generic;
using System.Linq;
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
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Industry progression v3 (plan §5 "v3: depth and space"): precision parts and ship components on parts, the bio and yard
/// sectors, zero-g industry, and the research, administrator and propellant steps on top.
/// </summary>
[TestFixture]
public class IndustryProgressionV3Tests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    static readonly string[] Parts =
    {
        "structural-steel", "light-structure", "fluid-system", "electric-motor", "power-harness", "control-unit",
        "pressure-vessel", "precision-assembly",
    };

    /// <summary>Raw goods a ship component may still cost: what its working core is made of (cells, fuel, moderator, magnets).</summary>
    static readonly string[] CoreMaterials =
    {
        "lithium", "graphite", "rare-earth-elements", "nickel", "silicon", "tungsten", "fissile-fuels", "carbon-fibre",
    };

    Game _game = null!;
    Entity _player = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity PlayerOn(string body) => Colonies().First(c => c.FactionOwnerID == _player.Id
        && c.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName == body);

    static FactionInfoDB Info(Entity colony) => colony.Manager!.Game.Factions[colony.FactionOwnerID].GetDataBlob<FactionInfoDB>();
    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;
    ProcessedMaterial Recipe(string id) => new(_game.StartingGameData.ProcessedMaterials[id]);
    long MassOf(string id) => _game.StartingGameData.ProcessedMaterials.TryGetValue(id, out var m) ? m.MassPerUnit : _game.StartingGameData.Minerals[id].MassPerUnit;

    /// <summary>Unlocks a template and makes its stock design for the player.</summary>
    ComponentDesign Design(string designId)
    {
        var info = _player.GetDataBlob<FactionInfoDB>();
        if (info.ComponentDesigns.TryGetValue(designId, out var have))
            return have;
        var blueprint = _game.StartingGameData.ComponentDesigns[designId];
        info.Data.Unlock(blueprint.TemplateId);
        return ComponentDesignFromJson.Create(_player, info.Data, blueprint);
    }

    // ---- chunk 1: precision parts and ship components ----

    [TestCase("pressure-vessel")]
    [TestCase("precision-assembly")]
    public void APrecisionPart_ConservesMass_WithItsProcessScrap(string id)
    {
        var recipe = Recipe(id);
        double input = recipe.ResourceCosts.Sum(kv => kv.Value * (double)MassOf(kv.Key));
        long scrap = Sectors.ProcessScrapKg(recipe, MassOf);
        Assert.That(recipe.OutputAmount * (double)MassOf(id) + scrap, Is.LessThanOrEqualTo(input));
        Assert.That(scrap, Is.GreaterThan(0));
        Assert.That(recipe.Sector, Is.EqualTo(Sectors.Precision));
        Assert.That(recipe.IndustryTypeID, Is.EqualTo("manufacturing"), "the generalist Factory makes it too");
    }

    [Test]
    public void ShipComponents_AreBuiltFromParts_AndOnlyTheirWorkingCoreFromRawGoods()
    {
        var checkedIds = new List<string>();
        foreach (var template in _game.StartingGameData.ComponentTemplates.Values.Where(t => t.MountType.HasFlag(ComponentMountType.ShipComponent)))
        {
            checkedIds.Add(template.UniqueID);
            Assert.That(template.ResourceCost.Keys, Is.SubsetOf(Parts.Concat(CoreMaterials)), template.UniqueID);
            Assert.That(template.ResourceCost.Keys.Intersect(Parts), Is.Not.Empty, template.UniqueID);
        }
        Assert.That(checkedIds, Has.Count.GreaterThan(30));
        foreach (var armour in _game.StartingGameData.Armor.Values)
            Assert.That(Parts, Does.Not.Contain(armour.ResourceID), "armour stays raw");
    }

    [Test]
    public void AShipComponentDesign_NeverCostsMoreThanItsMass_InParts()
    {
        var info = _player.GetDataBlob<FactionInfoDB>();
        foreach (var design in info.ComponentDesigns.Values)
        {
            var template = _game.StartingGameData.ComponentTemplates[design.TemplateID];
            if (!template.MountType.HasFlag(ComponentMountType.ShipComponent) || design.TemplateID == "ordnance-cargo-hold")
                continue;
            double kg = design.ResourceCosts.Sum(kv => kv.Value * (double)MassOf(kv.Key));
            Assert.That(kg, Is.EqualTo(design.MassPerUnit).Within(Math.Max(10, design.MassPerUnit * 0.02)), design.UniqueID);
        }
    }

    [Test]
    public void EveryFactionWithShipOrFacilityDesigns_KnowsTheGoodsTheyCost()
    {
        foreach (var faction in _game.Factions.Values)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.ComponentDesigns.Count == 0)
                continue;
            foreach (var design in info.ComponentDesigns.Values)
                foreach (var id in design.ResourceCosts.Keys)
                    Assert.That(info.Data.CargoGoods.Contains(id), $"{faction.GetName(faction.Id)}: {design.UniqueID} costs {id}");
        }
    }

    [Test]
    public void PlayerEarth_CanBuildAFreightersComponents_FromItsOwnLines_AndHoldsPartsToStart()
    {
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        var industry = earth.GetDataBlob<IndustryAbilityDB>();
        var storage = earth.GetDataBlob<CargoStorageDB>();
        foreach (var part in Parts)
        {
            Assert.That(storage.GetUnitsStored(Good(earth, part), false), Is.GreaterThan(0), part);
            Assert.That(IndustryTools.FastestLineId(industry, info.IndustryDesigns[part].IndustryTypeID), Is.Not.Null, part);
        }
        foreach (var (component, _) in info.ShipDesigns["default-ship-design-freighter"].Components)
            Assert.That(IndustryTools.FastestLineId(industry, component.IndustryTypeID), Is.Not.Null, component.UniqueID);
    }

    [Test]
    public void ACockpitJob_TakesParts_AndFinishes()
    {
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        var industry = earth.GetDataBlob<IndustryAbilityDB>();
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        var design = info.ComponentDesigns["default-design-Cockpit"];
        var lineId = IndustryTools.FastestLineId(industry, design.IndustryTypeID)!;
        var storage = earth.GetDataBlob<CargoStorageDB>();
        long before = storage.GetUnitsStored(Good(earth, "control-unit"), false);
        var job = new IndustryJob(info, design.UniqueID) { NumberOrdered = 1 };
        IndustryTools.AddJob(earth, lineId, job);
        for (int day = 0; day < 60 && job.NumberCompleted < 1; day++)
            IndustryTools.ConstructStuff(earth);
        Assert.That(job.NumberCompleted, Is.EqualTo(1));
        Assert.That(before - storage.GetUnitsStored(Good(earth, "control-unit"), false), Is.EqualTo(design.ResourceCosts["control-unit"]));
    }

    [Test]
    public void ThePrecisionWorks_IsASiteBuiltSpecialist_BehindItsTech()
    {
        var info = _player.GetDataBlob<FactionInfoDB>();
        Assert.That(info.Data.ComponentTemplates.ContainsKey("precision-works"), Is.False, "not at the start");
        Assert.That(_game.StartingGameData.Techs["tech-precision-manufacturing"].Unlocks[1], Does.Contain("precision-works"));
        AssertSpecialist("default-design-precision-works", Sectors.Precision, "pressure-vessel");
    }

    /// <summary>A specialist building: site-only, 60 % local bulk and 40 % parts, its line tagged with the sector its recipe has.</summary>
    void AssertSpecialist(string designId, string sector, string recipeId)
    {
        var design = Design(designId);
        var costs = design.ResourceCosts;
        double total = costs.Values.Sum();
        Assert.That((costs["iron"] + costs["space-crete"]) / total, Is.EqualTo(0.6).Within(0.02), designId);
        Assert.That(costs.Keys.Except(new[] { "iron", "space-crete" }), Is.SubsetOf(Parts), designId);
        Assert.That(design.ComponentMountType.HasFlag(ComponentMountType.ShipCargo), Is.False, "site-built only");
        var earth = PlayerOn("Earth");
        earth.AddComponent(design);
        var line = earth.GetDataBlob<IndustryAbilityDB>().ProductionLines.Values.Single(l => l.Sector == sector);
        Assert.That(Sectors.PointFactor(line, Recipe(recipeId)), Is.EqualTo(Sectors.SpecialistPoints));
        Assert.That(Sectors.EnergyFactor(line, Recipe(recipeId)), Is.EqualTo(Sectors.SpecialistEnergy));
        Assert.That(line.IndustryTypeRates.ContainsKey(Recipe(recipeId).IndustryTypeID));
    }

    [Test]
    public void ScrapFromAShipComponent_IsMetals_NotFinishedParts()
    {
        var info = _player.GetDataBlob<FactionInfoDB>();
        foreach (var id in new[] { "default-design-Cockpit", "default-design-raptor", "default-design-passive-sensor-s50" })
        {
            var mix = ScrapRecycling.CompositionOf(info, info.ComponentDesigns[id]);
            Assert.That(mix.Keys.Intersect(Parts), Is.Empty, id);
            Assert.That(mix.Values.Sum(), Is.EqualTo(1).Within(1e-9), id);
            Assert.That(mix.ContainsKey("stainless-steel"), id);
        }
        var melted = ScrapRecycling.MeltParts(info, new Dictionary<string, double> { ["control-unit"] = 105, ["iron"] = 10 });
        Assert.That(melted.Values.Sum(), Is.EqualTo(115).Within(1e-9), "melting keeps the mass");
        Assert.That(melted["silicon"], Is.EqualTo(40).Within(1e-9));
        Assert.That(melted["iron"], Is.EqualTo(10).Within(1e-9));
        Assert.That(melted.Keys, Does.Not.Contain("power-harness"));
    }
}
