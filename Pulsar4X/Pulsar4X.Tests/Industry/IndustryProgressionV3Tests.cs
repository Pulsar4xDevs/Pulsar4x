using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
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
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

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
        "pressure-vessel", "precision-assembly", "magnet-coil", "advanced-control-unit", "superalloy", "carbon-fibre",
    };

    /// <summary>Raw goods a ship component may still cost: what its working core is made of (cells, fuel, moderator, magnets).</summary>
    static readonly string[] CoreMaterials =
    {
        "lithium", "graphite", "rare-earth-elements", "nickel", "silicon", "tungsten", "fissile-fuels", "carbon-fibre",
        // Two-tier warp (24 Dec 2026): the Fusion Reactor's built-in fuel, and the Superluminal drive's lattice wall and alloy frame.
        "fusion-fuel", "casimir-lattice", "zero-g-alloy",
    };

    Game _game = null!;
    Entity _player = null!;

    /// <summary>Set by a test that changes the game: the next test then gets a new one. The others share it.</summary>
    bool _changed = true;

    [SetUp]
    public void SetUp()
    {
        if (!_changed)
            return;
        _changed = false;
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
        && c.Blob<ColonyInfoDB>().PlanetEntity.Blob<NameDB>().DefaultName == body);

    static FactionInfoDB Info(Entity colony) => colony.Manager!.Game.Factions[colony.FactionOwnerID].Blob<FactionInfoDB>();
    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;
    ProcessedMaterial Recipe(string id) => new(_game.StartingGameData.ProcessedMaterials[id]);
    long MassOf(string id) => _game.StartingGameData.ProcessedMaterials.TryGetValue(id, out var m) ? m.MassPerUnit : _game.StartingGameData.Minerals[id].MassPerUnit;

    /// <summary>Unlocks a template and makes its stock design for the player.</summary>
    ComponentDesign Design(string designId)
    {
        var info = _player.Blob<FactionInfoDB>();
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
            // The war armours (27 Dec 2026) include a carbon-fibre one: carbon fibre is a part that is also a core material.
            Assert.That(Parts.Except(CoreMaterials), Does.Not.Contain(armour.ResourceID), "armour stays raw, or a core material");
    }

    [Test]
    public void AShipComponentDesign_NeverCostsMoreThanItsMass_InParts()
    {
        var info = _player.Blob<FactionInfoDB>();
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
        var industry = earth.Blob<IndustryAbilityDB>();
        var storage = earth.Blob<CargoStorageDB>();
        foreach (var part in Parts.Except(new[] { "carbon-fibre" })) // researched later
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
        _changed = true;
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        var industry = earth.Blob<IndustryAbilityDB>();
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        var design = info.ComponentDesigns["default-design-Cockpit"];
        var lineId = IndustryTools.FastestLineId(industry, design.IndustryTypeID)!;
        var storage = earth.Blob<CargoStorageDB>();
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
        _changed = true;
        var info = _player.Blob<FactionInfoDB>();
        Assert.That(info.Data.ComponentTemplates.ContainsKey("precision-works"), Is.False, "not at the start");
        Assert.That(_game.StartingGameData.Techs["tech-precision-manufacturing"].Unlocks[1], Does.Contain("precision-works"));
        AssertSpecialist("default-design-precision-works", Sectors.Precision, "pressure-vessel");
    }

    /// <summary>A specialist building: site-only, mostly local bulk and the rest parts, its line tagged with the sector its recipe has.</summary>
    void AssertSpecialist(string designId, string sector, string recipeId)
    {
        _changed = true;
        var design = Design(designId);
        var costs = design.ResourceCosts;
        double total = costs.Values.Sum();
        Assert.That((costs["structural-steel"] + costs["space-crete"]) / total, Is.InRange(0.58, 0.86), designId);
        Assert.That(costs.Keys.Except(new[] { "space-crete" }), Is.SubsetOf(Parts), designId);
        Assert.That(design.ComponentMountType.HasFlag(ComponentMountType.ShipCargo), Is.False, "site-built only");
        var earth = PlayerOn("Earth");
        earth.AddComponent(design);
        var line = earth.Blob<IndustryAbilityDB>().ProductionLines.Values.Single(l => l.Sector == sector);
        Assert.That(Sectors.PointFactor(line, Recipe(recipeId)), Is.EqualTo(Sectors.SpecialistPoints));
        Assert.That(Sectors.EnergyFactor(line, Recipe(recipeId)), Is.EqualTo(Sectors.SpecialistEnergy));
        Assert.That(line.IndustryTypeRates.ContainsKey(Recipe(recipeId).IndustryTypeID));
    }

    [Test]
    public void ScrapFromAShipComponent_IsMetals_NotFinishedParts()
    {
        var info = _player.Blob<FactionInfoDB>();
        foreach (var id in new[] { "default-design-Cockpit", "default-design-raptor", "default-design-passive-sensor-s50" })
        {
            var mix = ScrapRecycling.CompositionOf(info, info.ComponentDesigns[id]);
            Assert.That(mix.Keys.Intersect(Parts), Is.Empty, id);
            Assert.That(mix.Values.Sum(), Is.EqualTo(1).Within(1e-9), id);
            Assert.That(mix.ContainsKey("stainless-steel"), id);
        }
        var melted = ScrapRecycling.MeltParts(info, new Dictionary<string, double> { ["control-unit"] = 105, ["iron"] = 10 });
        Assert.That(melted.Values.Sum(), Is.EqualTo(115).Within(1e-9), "melting keeps the mass");
        Assert.That(melted["silicon"], Is.EqualTo(40 * 30 / 105.0).Within(1e-9), "the silicon of its electronics");
        Assert.That(melted["iron"], Is.EqualTo(10).Within(1e-9));
        Assert.That(melted.Keys, Does.Not.Contain("power-harness").And.Not.Contain("electronics"));
    }

    // ---- chunk 2: fertiliser, population scrap and the bio, construction and munitions specialists ----

    /// <summary>A quiet mars to farm on: nothing but the stocks a test sets.</summary>
    Entity FarmTown(long water, long fertiliser)
    {
        var mars = PlayerOn("Mars");
        Info(mars).Data.Unlock("fertiliser");
        Set(mars, "water", water);
        Set(mars, "food", 0);
        Set(mars, "fertiliser", fertiliser);
        return mars;
    }

    static void Set(Entity colony, string id, long units)
    {
        var storage = colony.Blob<CargoStorageDB>();
        var good = Good(colony, id);
        storage.RemoveCargoByUnit(good, storage.GetUnitsStored(good, false));
        if (units > 0)
            Assert.That(storage.AddCargoByUnit(good, units), Is.EqualTo(units), $"room for {id}");
    }

    static long Stock(Entity colony, string id) => colony.Blob<CargoStorageDB>().GetUnitsStored(Good(colony, id), false);

    [Test]
    public void Fertiliser_GrowsAQuarterMoreFood_AndIsUsedUp_ButNoFarmNeedsIt()
    {
        _changed = true;
        var mars = FarmTown(50_000, 0);
        long plain = ColonyNeeds.FarmDays(mars, 1);
        Assert.That(plain, Is.GreaterThan(0), "farms run without fertiliser");

        FarmTown(50_000, 1_000);
        long fed = ColonyNeeds.FarmDays(mars, 1);
        Assert.That(fed, Is.EqualTo(plain * (1 + Fertiliser.Boost)).Within(2));
        Assert.That(1_000 - Stock(mars, "fertiliser"), Is.EqualTo(Math.Ceiling(fed * Fertiliser.PerKgFood)).Within(1));

        // Half the fertiliser a full day needs gives half the extra.
        FarmTown(50_000, (long)(fed * Fertiliser.PerKgFood / 2));
        Assert.That(ColonyNeeds.FarmDays(mars, 1), Is.EqualTo(plain * (1 + Fertiliser.Boost / 2)).Within(plain * 0.02 + 2));
    }

    [Test]
    public void Biosolids_StopAtTheirCap_AndNeedTheTech()
    {
        _changed = true;
        var mars = PlayerOn("Mars");
        Assert.That(Info(mars).Data.CargoGoods.GetAny("fertiliser"), Is.Null, "Agronomy is not known at the start");
        Assert.That(Fertiliser.AddBiosolids(mars, 1_000_000), Is.Zero);
        FarmTown(1_000, 0);
        Assert.That(Fertiliser.AddBiosolids(mars, 100_000), Is.EqualTo(200));
        long cap = Fertiliser.Cap(mars);
        Assert.That(cap, Is.GreaterThanOrEqualTo(Fertiliser.CapFloorKg));
        Fertiliser.AddBiosolids(mars, 1_000_000_000);
        Assert.That(Stock(mars, "fertiliser"), Is.LessThanOrEqualTo(cap));
        Assert.That(Fertiliser.BiosolidsShare, Is.LessThan(0.05), "within the sludge the best plant loses, so mass is conserved");
    }

    [TestCase("fertiliser")]
    [TestCase("fertiliser-leaching")]
    [TestCase("explosives")]
    public void ANewRecipe_NeverMakesMassFromNothing(string id)
    {
        var recipe = Recipe(id);
        double input = recipe.ResourceCosts.Sum(kv => kv.Value * (double)MassOf(kv.Key));
        double output = recipe.OutputAmount * (double)recipe.MassPerUnit
            + (recipe.ByProducts?.Sum(kv => kv.Value * (double)MassOf(kv.Key)) ?? 0) + Sectors.ProcessScrapKg(recipe, MassOf);
        Assert.That(output, Is.GreaterThan(0).And.LessThanOrEqualTo(input));
    }

    [Test]
    public void GoodsPeopleReplace_ComeBackAsScrap_OfWhatTheyWereMadeOf()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        Set(earth, "scrap", 0);
        long kg = PopulationScrap.Discard(earth, "consumer-goods", 1_000);
        Assert.That(kg, Is.EqualTo(800).Within(1));
        Assert.That(Stock(earth, "scrap") * Good(earth, "scrap").MassPerUnit, Is.EqualTo(kg));
        Assert.That(PopulationScrap.Discard(earth, "consumer-goods", 0), Is.Zero);
    }

    [TestCase("default-design-bio-lab", Sectors.Bio, "medical-supplies")]
    [TestCase("default-design-bio-lab", Sectors.Bio, "fertiliser-leaching")]
    [TestCase("default-design-hydroponics", Sectors.Bio, "food")]
    [TestCase("default-design-construction-yard", Sectors.Construction, "space-crete")]
    [TestCase("default-design-munitions-plant", Sectors.Munitions, "explosives")]
    public void ABioYardOrMunitionsBuilding_IsASiteBuiltSpecialist(string designId, string sector, string recipeId)
        => AssertSpecialist(designId, sector, recipeId);

    [Test]
    public void HydroponicsGrowsHalfAgainAsMuch_AsAFarmOfTheSameSize()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        double before = ColonyNeeds.FarmPoints(earth);
        earth.AddComponent(Design("default-design-hydroponics"));
        Assert.That(ColonyNeeds.FarmPoints(earth) - before, Is.EqualTo(5000 * 0.4 * Sectors.SpecialistPoints).Within(1e-6));
    }

    [Test]
    public void InstallationsAndMissileParts_BelongToTheirYards()
    {
        _changed = true;
        var info = _player.Blob<FactionInfoDB>();
        Assert.That(Sectors.SectorOf(Design("default-design-precision-works")), Is.EqualTo(Sectors.Construction));
        Assert.That(Sectors.SectorOf(info.ComponentDesigns["default-design-Cockpit"]), Is.Null);
        Assert.That(Sectors.SectorOf(Design("default-design-missile-srb")), Is.EqualTo(Sectors.Munitions));
        Assert.That(Sectors.SectorOf(Recipe("consumer-goods")), Is.Null);
    }

    // ---- chunk 3: orbit ----

    [TestCase("zero-g-alloy")]
    [TestCase("zero-g-crystal")]
    public void AZeroGGood_ConservesMass_AndOnlyAZeroGModuleMakesIt(string id)
    {
        _changed = true;
        ANewRecipe_NeverMakesMassFromNothing(id);
        var earth = PlayerOn("Earth");
        var industry = earth.Blob<IndustryAbilityDB>();
        Assert.That(IndustryTools.FastestLineId(industry, Recipe(id).IndustryTypeID, Recipe(id).ZeroG), Is.Null, "no line on the ground");
        earth.AddComponent(Design("default-design-zero-g-module"));
        var line = industry.ProductionLines[IndustryTools.FastestLineId(industry, Recipe(id).IndustryTypeID, Recipe(id).ZeroG)!];
        Assert.That(line.Orbital);
        Assert.That(line.IndustryTypeRates[Recipe(id).IndustryTypeID], Is.EqualTo(100));
    }

    [Test]
    public void AnOrbitalFacility_NeedsASpaceport_AndNoLocalBulk()
    {
        _changed = true;
        var bare = Colonies().First(c => !c.HasDataBlob<LaunchComplexDB>());
        var earth = PlayerOn("Earth");
        foreach (var id in new[] { "default-design-zero-g-module", "default-design-orbital-drydock" })
        {
            var design = Design(id);
            Assert.That(GeoSurveyLevels.InstallRefusal(design, earth), Is.Null, id);
            Assert.That(GeoSurveyLevels.InstallRefusal(design, bare), Is.EqualTo(OrbitalAtb.NeedsSpaceport), id);
            Assert.That(design.ResourceCosts.Keys, Is.SubsetOf(Parts.Append("zero-g-alloy")), "it is lifted, so it is all parts");
        }
    }

    [Test]
    public void AGroundSlipStopsAt220Tonnes_AndADrydockGoesPastIt()
    {
        _changed = true;
        var info = _player.Blob<FactionInfoDB>();
        info.Data.Unlock("orbital-drydock");
        for (int i = 0; i < 60; i++)
            info.Data.IncrementTechLevel("tech-shipyard-slip-max-size");
        double Slip(string template)
        {
            var designer = new ComponentDesigner(info.Data.ComponentTemplates[template], info.Data, _player.Blob<FactionTechDB>());
            var slip = designer.ComponentDesignProperties["Slip Size"];
            slip.SetMax();
            return slip.MaxValue;
        }
        Assert.That(Slip("shipyard"), Is.EqualTo(220_000));
        Assert.That(Slip("orbital-drydock"), Is.GreaterThan(1_000_000));
    }

    [Test]
    public void AHullInADrydock_LeavesWithNoFreePad_AndBurnsItsLaunchFuel()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        earth.AddComponent(Design("default-design-orbital-drydock"));
        var industry = earth.Blob<IndustryAbilityDB>();
        var dock = industry.ProductionLines.Values.Single(l => l.Orbital);
        Assert.That(dock.MaxVolume, Is.EqualTo(340_000));
        var launch = earth.Blob<LaunchComplexDB>();
        foreach (var pad in launch.Pads.Values)
            pad.MaxTonnage = 1; // nothing fits a pad any more
        var ship = info.ShipDesigns["default-ship-design-freighter"];
        dock.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = ship.UniqueID, Name = "Heavy", Mass = ship.MassPerUnit });
        Assert.That(LaunchComplexProcessor.HoldReason(earth, ship.MassPerUnit), Is.EqualTo(LaunchComplexProcessor.OverTonnage), "a ground slip could not launch it");
        Assert.That(LaunchComplexProcessor.HoldReason(earth, ship.MassPerUnit, orbital: true), Is.Empty);

        double Fuel() => launch.Pads.Values.Select(p => p.LaunchFuel).Distinct().Sum(id => earth.Blob<CargoStorageDB>().GetMassStored(Good(earth, id), false));
        double before = Fuel();
        new LaunchComplexProcessor().ProcessEntity(earth, 86400);
        Assert.That(dock.Hulls, Is.Empty);
        Assert.That(Fuel(), Is.LessThan(before));
        Assert.That(earth.Manager!.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipInfoDB>().Any(s => s.Blob<NameDB>().DefaultName == "Heavy" || s.GetName(_player.Id) == "Heavy"));
    }

    [Test]
    public void ZeroGArmour_IsStrongerThanTitanium_ForItsMass()
    {
        var mats = _game.StartingGameData.ParticleMaterials;
        var armour = _game.StartingGameData.Armor["zero-g-armor"];
        Assert.That(armour.ResourceID, Is.EqualTo("zero-g-alloy"));
        var alloy = mats["zero-g-alloy"];
        var titanium = mats["titanium"];
        Assert.That(alloy.YieldStrength / alloy.Density, Is.GreaterThan(titanium.YieldStrength / titanium.Density));
        Assert.That(1 / Recipe("zero-g-alloy").VolumePerUnit, Is.EqualTo(alloy.Density).Within(1), "the good's density is its material's");
    }

    // ---- chunk 4: research, administrators, instruments and nuclear propellant ----

    [Test]
    public void EveryV3BuildingAndGood_BeyondTheShipParts_IsBehindATech()
    {
        var unlocks = _game.StartingGameData.Techs.Values.Where(t => t.Unlocks != null).SelectMany(t => t.Unlocks.Values.SelectMany(v => v)).ToHashSet();
        var data = _player.Blob<FactionInfoDB>().Data;
        foreach (var id in new[]
        {
            "precision-works", "hydroponics", "bio-lab", "construction-yard", "munitions-plant", "zero-g-module", "orbital-drydock",
            "fertiliser", "fertiliser-leaching", "explosives", "zero-g-alloy", "zero-g-crystal", "zero-g-armor", "lab-instruments",
        })
        {
            Assert.That(unlocks, Does.Contain(id));
            Assert.That(data.CargoGoods.GetAny(id), Is.Null, id);
            Assert.That(data.ComponentTemplates.ContainsKey(id) || data.Armor.ContainsKey(id), Is.False, id);
        }
    }

    [Test]
    public void NuclearPropellant_SplitsWater_AndKeepsTheOxygen()
    {
        var ntp = Recipe("ntp");
        Assert.That(ntp.ResourceCosts.Keys, Is.EquivalentTo(new[] { "water", "fissionables" }));
        Assert.That(ntp.Sector, Is.EqualTo(Sectors.Chemical));
        long outKg = ntp.OutputAmount + ntp.ByProducts!["oxygen"];
        Assert.That(outKg, Is.LessThanOrEqualTo(ntp.ResourceCosts.Values.Sum()));
        Assert.That(ntp.ByProducts["oxygen"] / 99.0, Is.EqualTo(8).Within(0.05), "water is eight parts oxygen to one of hydrogen");
    }

    [Test]
    public void LabInstruments_AreOptional_AndGiveAFifthMoreResearch()
    {
        _changed = true;
        ANewRecipe_NeverMakesMassFromNothing("lab-instruments");
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        var lab = earth.Manager!.GetAllEntitiesWithDataBlob<ResearcherDB>()
            .First(l => l.Blob<ResearcherDB>().LocationId == earth.Id);
        var researcher = lab.Blob<ResearcherDB>();
        Assert.That(LabInstruments.UseDay(lab, researcher, info), Is.EqualTo(1), "not known yet");
        info.Data.Unlock("lab-instruments");
        Assert.That(LabInstruments.UseDay(lab, researcher, info), Is.EqualTo(1), "none in stock: the lab runs as before");
        Set(earth, "lab-instruments", 15);
        Assert.That(LabInstruments.UseDay(lab, researcher, info), Is.EqualTo(1 + LabInstruments.Boost));
        Assert.That(Stock(earth, "lab-instruments"), Is.EqualTo(5));
        Assert.That(LabInstruments.UseDay(lab, researcher, info), Is.EqualTo(1), "less than a day's worth is not used");
        Assert.That(Stock(earth, "lab-instruments"), Is.EqualTo(5));
    }

    void SetAutomation(int tier)
    {
        var data = _player.Blob<FactionInfoDB>().Data;
        data.Unlock(ColonyAutomation.TechId);
        while (data.Techs[ColonyAutomation.TechId].Level < tier)
            data.IncrementTechLevel(ColonyAutomation.TechId);
    }

    [Test]
    public void Tier1_TheAdministratorStandsInForAnEmptyIndustrySeat()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        IndustrySeat.Unseat(earth, earth.StarSysDateTime);
        var chair = earth.Blob<AdminSpaceDB>().CommanderSeats.First(s => s.SeatType >= AdminLevel.Colony);
        var person = CommanderFactory.Create(earth.Manager!, _player.Id, new CommanderDB { Name = "Test Administrator", Type = CommanderTypes.Civilian });
        chair.CommanderID = person.Id;
        Assert.That(ColonyAutomation.RunsIndustry(earth), Is.False, "tier 0: the seat is empty");
        SetAutomation(1);
        Assert.That(ColonyAutomation.RunsIndustry(earth), Is.True);
        Assert.That(IndustryTools.HeadName(earth), Is.EqualTo("Test Administrator"));
        chair.CommanderID = -1;
        Assert.That(ColonyAutomation.RunsIndustry(earth), Is.False, "someone has to be there");
    }

    [Test]
    public void Tiers2And3_SendAJobToItsSpecialist_ThenToWhereItFinishesFirst()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        earth.AddComponent(Design("default-design-precision-works"));
        var industry = earth.Blob<IndustryAbilityDB>();
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        var (worksId, works) = industry.ProductionLines.Single(kv => kv.Value.Sector == Sectors.Precision);
        // One plain factory of the same nominal rate beside it.
        foreach (var other in industry.ProductionLines.Where(kv => kv.Key != worksId && kv.Value.IndustryTypeRates.ContainsKey("manufacturing")).Skip(1).ToList())
            industry.ProductionLines.Remove(other.Key);
        var (plainId, plain) = industry.ProductionLines.Single(kv => kv.Key != worksId && kv.Value.IndustryTypeRates.ContainsKey("manufacturing"));
        plain.IndustryTypeRates["manufacturing"] = works.IndustryTypeRates["manufacturing"];

        IndustryJob Job(string id, ushort n) { var j = new IndustryJob(info, id); j.InitialiseJob(n, false); return j; }
        var vessel = Job("pressure-vessel", 10);
        Assert.That(ColonyAutomation.BestLineId(industry, vessel), Is.Null, "tier 0 keeps the plain rule");
        SetAutomation(2);
        Assert.That(ColonyAutomation.BestLineId(industry, vessel), Is.EqualTo(worksId));
        Assert.That(ColonyAutomation.BestLineId(industry, Job("consumer-goods", 10)), Is.EqualTo(plainId), "off its sector the works is half as fast");
        works.Jobs.Add(Job("pressure-vessel", 1000));
        Assert.That(ColonyAutomation.BestLineId(industry, vessel), Is.EqualTo(worksId), "tier 2 does not look at the queue");
        SetAutomation(3);
        Assert.That(ColonyAutomation.BestLineId(industry, vessel), Is.EqualTo(plainId), "tier 3 does");
    }
}
