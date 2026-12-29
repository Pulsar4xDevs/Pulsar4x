using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Extensions;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Industry;
using Pulsar4X.Playthrough;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>Tiered civilian goods (docs/plans/tiered-civilian-goods.md).</summary>
[TestFixture]
[NonParallelizable]
public class CivilianTiersTests
{
    static readonly string[] Techs = { "tech-diversified-farming", "tech-food-processing", "tech-consumer-design", "tech-luxury-craft", "tech-diagnostic-medicine", "tech-regenerative-therapy" };
    static readonly string[] Needs = { ColonyNeeds.FoodId, ColonyNeeds.ConsumerGoodsId, ColonyNeeds.LuxuryId, ColonyNeeds.MedicalId };

    Game _game = null!;
    FactionInfoDB _info = null!;
    Entity _earth = null!;
    CargoStorageDB _storage = null!;

    [SetUp]
    public void Start()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        _game = created.Game;
        _game.Settings.EnforceSingleThread = true;
        _info = created.Faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));
        _earth = new NameResolver(_game, created.Faction).Colony(JToken.FromObject("Earth"));
        _storage = _earth.TryGetDataBlob<CargoStorageDB>(out var storage) ? storage : throw new KeyNotFoundException(nameof(CargoStorageDB));
    }

    void ResearchAll()
    {
        var data = _info.Data;
        data.IncrementTechLevel("tech-industry-basics");
        data.IncrementTechLevel("tech-life-sciences");
        data.IncrementTechLevel("tech-agronomy");
        data.IncrementTechLevel("tech-orbital-industry");
        data.IncrementTechLevel("tech-zero-g-crystals");
        foreach (var id in Techs)
        {
            Assert.That(data.Techs.ContainsKey(id), Is.True, id + " is open");
            while (data.Techs[id].Level < data.Techs[id].MaxLevel)
                data.IncrementTechLevel(id);
        }
        foreach (var good in data.CargoGoods.GetMaterialsList())
            if (good.CivilianTier != null)
                ResearchProcessor.RegisterConstructableDesign(_info, good);
    }

    ICargoable Good(string id) => _info.Data.CargoGoods.GetAny(id)!;
    long Stock(string id) => _storage.GetUnitsStored(Good(id), false);
    void SetStock(string id, long units)
    {
        long have = Stock(id);
        if (have > units) _storage.RemoveCargoByUnit(Good(id), have - units);
        else if (units > have) _storage.AddCargoByUnit(Good(id), units - have);
    }
    void Mix(string id, params (string Tag, double Share)[] mix) => Blends.Set(_storage, Good(id), mix.ToDictionary(m => m.Tag, m => m.Share));
    ProductionLineView LineView(string lineId) => new GameProjector(_game).ProjectEntity(_earth, _info.OwningEntity!.Id).GetView<IndustryView>()!.ProductionLines.First(l => l.Id == lineId);
    ColonyNeedsDB Db => _earth.TryGetDataBlob<ColonyNeedsDB>(out var db) ? db : throw new KeyNotFoundException(nameof(ColonyNeedsDB));
    void RunDays(int days)
    {
        var from = Db.LastDay?.AddDays(1) ?? _earth.StarSysDateTime;
        for (int i = 0; i < days; i++)
            ColonyNeeds.RunDay(_earth, from.AddDays(i));
    }

    [Test]
    public void TheTiers_StartLocked_AndResearchOpensThem()
    {
        foreach (var need in Needs)
        {
            var tiers = CivilianTiers.Of(_earth, need);
            Assert.That(tiers.Select(t => t.CivilianTier!.Tier).Distinct(), Is.SupersetOf(new[] { 2, 3 }), need);
            foreach (var t in tiers)
                Assert.That(_info.Data.CargoGoods.Contains(t.UniqueID), Is.False, t.UniqueID);
        }
        ResearchAll();
        foreach (var need in Needs)
            foreach (var t in CivilianTiers.Of(_earth, need))
            {
                Assert.That(_info.Data.CargoGoods.Contains(t.UniqueID), Is.True, t.UniqueID);
                foreach (var input in t.ResourceCosts.Keys)
                    Assert.That(_info.Data.CargoGoods.Contains(input), Is.True, $"{t.UniqueID} needs {input}");
                Assert.That(t.ResourceCosts.Values.Sum(), Is.GreaterThanOrEqualTo(t.OutputAmount), t.UniqueID + " makes no mass");
            }
    }

    double Embodied(string id, Func<ProcessedMaterial, double> own)
    {
        if (!_game.StartingGameData.ProcessedMaterials.TryGetValue(id, out var m) || m.OutputAmount == 0)
            return 0;
        return (own(m) + m.ResourceCosts.Sum(kv => kv.Value * Embodied(kv.Key, own))) / m.OutputAmount;
    }

    [Test]
    public void EveryKiloOfTieredFood_ComesFromFarmFood()
    {
        foreach (var food in CivilianTiers.Of(_earth, ColonyNeeds.FoodId))
        {
            double farm = Embodied(food.UniqueID, m => m.UniqueID == ColonyNeeds.FoodId ? m.OutputAmount : 0);
            Assert.That(farm, Is.EqualTo(1).Within(1e-9), food.UniqueID);
        }
    }

    [Test]
    public void EachTier_CostsMorePerKilo_ThanTheOneBelow()
    {
        ResearchAll();
        var energy = EmbodiedEnergy.For(_info.Data);
        foreach (var need in Needs)
        {
            string below = need;
            foreach (var tier in CivilianTiers.Of(_earth, need).Where(t => t.CivilianTier!.Tier > 1).Reverse())
            {
                Assert.That(Embodied(tier.UniqueID, m => m.IndustryPointCosts), Is.GreaterThan(Embodied(below, m => m.IndustryPointCosts)), tier.UniqueID);
                Assert.That(energy.PerUnit(tier.UniqueID), Is.GreaterThan(energy.PerUnit(below)), tier.UniqueID);
                below = tier.UniqueID;
            }
        }
    }

    ComponentDesign Install(string templateId)
    {
        NpcCatalogDesigns.GrantCatalogDesignsFor(_game, _info, new[] { templateId });
        var design = _info.ComponentDesigns.Values.First(d => d.TemplateID == templateId);
        _earth.AddComponent(design);
        return design;
    }

    [Test]
    public void EachFarm_GrowsFoodOfItsKind_AndTheCapCountsItAll()
    {
        ResearchAll();
        Assert.That(FarmKinds.Yield(_earth, FarmKinds.Field), Is.EqualTo(1.25));
        Assert.That(FarmKinds.Yield(_earth, FarmKinds.Fish), Is.EqualTo(1.5));
        Assert.That(FarmKinds.Yield(_earth, FarmKinds.Lab), Is.EqualTo(1));
        var luna = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.Blob<Pulsar4X.Names.NameDB>().DefaultName == "Luna Concord");
        Assert.That(FarmKinds.Yield(luna, FarmKinds.Field), Is.EqualTo(1));
        Assert.That(FarmKinds.Yield(luna, FarmKinds.Fish), Is.EqualTo(0.5));

        Assert.That(_earth.Blob<IndustryAbilityDB>().ProductionLines.Values.Where(l => l.IndustryTypeRates.ContainsKey("agriculture")).Select(FarmKinds.Of), Is.All.EqualTo(FarmKinds.Field));
        Install("hydroponics");
        Install("fish-farm");
        Install("lab-farm");
        SetStock(ColonyNeeds.FoodId, 0);
        SetStock(ColonyNeeds.WaterId, 1_000_000);
        long grown = ColonyNeeds.FarmDays(_earth, 1);
        Assert.That(Stock(ColonyNeeds.FoodId), Is.EqualTo(grown));
        var mix = Blends.Of(_storage, Good(ColonyNeeds.FoodId));
        foreach (var kind in FoodBlend.Kinds)
            Assert.That(mix.ContainsKey(FoodBlend.Tag(kind, "Earth HQ")), Is.True, kind);
        Assert.That(mix["Fish from Earth HQ"] / mix["Lab Protein from Earth HQ"], Is.EqualTo(1.5).Within(0.01));

        SetStock(ColonyNeeds.FoodId, 0);
        SetStock("prepared-meals", ColonyNeeds.FoodCap(_earth));
        Assert.That(ColonyNeeds.FarmDays(_earth, 1), Is.Zero, "the cap counts every tier of food");
    }

    [Test]
    public void AHydroponicsHall_CostsMorePowerThanAFarm_AndAnNpcStillBuildsOne()
    {
        var faction = _game.Factions.Values.First(f => f.Blob<Pulsar4X.Names.NameDB>().DefaultName == "Americas Compact");
        var info = faction.Blob<FactionInfoDB>();
        var colony = info.Colonies.Single(c => c.IsValid);
        var blueprint = _game.StartingGameData.ComponentDesigns["default-design-hydroponics"];
        info.Data.Unlock(blueprint.TemplateId);
        var hall = info.ComponentDesigns.TryGetValue(blueprint.UniqueID, out var have) ? have : ComponentDesignFromJson.Create(faction, info.Data, blueprint);
        double kW = hall.GetAttribute<PowerConsumerAtb>().Draw_kW;
        Assert.That(kW * 24 / 3000, Is.EqualTo(1.5).Within(1e-9), "1.5 kWh a kg");

        var storage = colony.Blob<CargoStorageDB>();
        var food = info.Data.CargoGoods.GetAny(ColonyNeeds.FoodId)!;
        storage.RemoveCargoByUnit(food, storage.GetUnitsStored(food, false));
        foreach (var (id, units) in hall.ResourceCosts)
            storage.AddCargoByUnit(info.Data.CargoGoods.GetAny(id)!, units * 2);
        FactionAi.Tick(_game, _game.TimePulse.GameGlobalDateTime);
        var site = colony.Blob<LocalConstructionDB>();
        site.BuildQueue.Clear();
        storage.RemoveCargoByUnit(food, storage.GetUnitsStored(food, false));
        var ctx = FactionAi.RunPass(_game, faction, _game.TimePulse.GameGlobalDateTime)!;
        site.BuildQueue.Clear();
        ctx.Db.Builds.Clear();
        ctx.SurviveActive = false;
        ctx.CommandsLeft = 50;
        ctx.Situation.RunwayWithoutLabs = FactionSituation.NoRunwayLimit;
        ctx.Situation.Colonies.Single(c => c.Colony == colony).FoodDays = 0;
        Assert.That(FactionAiTools.BuildRefusal(hall, colony), Is.Null);
        new EconomyPlanner().Plan(ctx);
        Assert.That(site.BuildQueue.Select(j => j.Design.TemplateID), Does.Contain("hydroponics"), string.Join("; ", ctx.Db.Log.TakeLast(8).Select(d => d.Reason)));
    }

    [Test]
    public void TheFoodBlend_KeepsEveryKind_UnderTheCap()
    {
        var many = new Dictionary<string, double>();
        for (int i = 0; i < 12; i++)
            many[FoodBlend.Tag(FoodBlend.Crops, "Colony " + i)] = 10;
        many[FoodBlend.Tag(FoodBlend.Fish, "A")] = 0.1;
        many[FoodBlend.Tag(FoodBlend.Fish, "B")] = 0.05;
        many[FoodBlend.Tag(FoodBlend.Greens, "C")] = 0.1;
        many[FoodBlend.Tag(FoodBlend.LabProtein, "D")] = 0.1;
        var capped = FoodBlend.Cap(many);
        Assert.That(capped.Count, Is.EqualTo(BlendMath.MaxEntries));
        var kinds = FoodBlend.KindShares(capped);
        Assert.That(kinds.Keys, Is.EquivalentTo(FoodBlend.Kinds));
        Assert.That(kinds[FoodBlend.Fish], Is.EqualTo(FoodBlend.KindShares(many)[FoodBlend.Fish]).Within(1e-12));
        Assert.That(FoodBlend.KindOf(Blends.StapleRations), Is.EqualTo(FoodBlend.Crops));

        var food = Good(ColonyNeeds.FoodId);
        SetStock(ColonyNeeds.FoodId, 100_000);
        Blends.Set(_storage, food, new Dictionary<string, double> { [Blends.StapleRations] = 1 });
        for (int i = 0; i < 10; i++)
            Blends.Add(_storage, food, 500, new Dictionary<string, double> { ["Fish from A"] = 1 });
        Assert.That(Blends.Of(_storage, food)["Fish from A"], Is.EqualTo(5000 / 105_000.0).Within(1e-9), "a trickle builds up");
    }

    [Test]
    public void TheFactory_MakesEveryTier()
    {
        ResearchAll();
        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        Install("food-works");
        var factory = industry.ProductionLines.Values.First(l => l.IndustryTypeRates.ContainsKey("manufacturing"));
        var works = industry.ProductionLines.Values.First(l => l.IndustryTypeRates.ContainsKey("food-processing"));
        var processor = new IndustryProcessor();
        foreach (var good in Needs.SelectMany(n => CivilianTiers.Of(_earth, n)).OrderBy(g => g.CivilianTier!.Tier))
        {
            var line = CivilianTiers.IsFood(good) ? works : factory;
            Assert.That(IndustryTools.LineAccepts(line, good), Is.True, good.UniqueID);
            if (line == works)
                Assert.That(IndustryTools.LineAccepts(factory, good), Is.False, "only a Food Works combines food");
            foreach (var (input, amount) in good.ResourceCosts)
                if (Stock(input) < amount)
                    SetStock(input, amount);
            if (line == works)
                foreach (var input in good.ResourceCosts.Keys)
                    Mix(input, ("Crops from A", 1), ("Fish from A", 1), ("Greens from A", 1));
            long before = Stock(good.UniqueID);
            var job = new IndustryJob(_info, good.UniqueID);
            job.InitialiseJob(1, false);
            line.Jobs.Add(job);
            for (int day = 0; day < 10 && job.NumberCompleted < 1; day++)
            {
                ColonyPowerProcessor.Recalc(_earth);
                processor.ProcessEntity(_earth, 0);
            }
            Assert.That(Stock(good.UniqueID) - before, Is.EqualTo(good.OutputAmount), good.UniqueID);
        }
    }

    [Test]
    public void People_EatTheBestFoodFirst_AndFallBack()
    {
        ResearchAll();
        Db.FarmsPaused = true;
        long day = (long)Math.Ceiling(ColonyNeeds.FoodPerDay(_earth));
        SetStock("banquet-cuisine", day / 4);
        SetStock("prepared-meals", day / 4);
        SetStock(ColonyNeeds.FoodId, day * 3);
        Assert.That(ColonyNeeds.NeedStock(_earth, ColonyNeeds.FoodId), Is.EqualTo(day * 3 + 2 * (day / 4)));
        RunDays(1);
        Assert.That(Stock("banquet-cuisine"), Is.Zero);
        Assert.That(Stock("prepared-meals"), Is.Zero);
        Assert.That(Stock(ColonyNeeds.FoodId), Is.EqualTo(day * 2 + 2 * (day / 4)));
        Assert.That(Db.ShortSince, Is.Null);
    }

    [Test]
    public void CombinedFood_KeepsItsIngredientsVariety_AndVarietyCountsTheWholeDiet()
    {
        ResearchAll();
        Db.FarmsPaused = true;
        long day = (long)Math.Ceiling(ColonyNeeds.FoodPerDay(_earth));
        SetStock(ColonyNeeds.FoodId, 1000);
        Blends.Set(_storage, Good(ColonyNeeds.FoodId), new Dictionary<string, double> { ["Crops from A"] = 0.25, ["Crops from B"] = 0.25, ["Fish from C"] = 0.5 });
        var industry = _earth.Blob<IndustryAbilityDB>();
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        Install("food-works");
        var line = industry.ProductionLines.Values.First(l => IndustryTools.LineAccepts(l, _info.IndustryDesigns["prepared-meals"]));
        var job = new IndustryJob(_info, "prepared-meals");
        job.InitialiseJob(1, false);
        line.Jobs.Add(job);
        for (int i = 0; i < 10 && job.NumberCompleted < 1; i++)
        {
            ColonyPowerProcessor.Recalc(_earth);
            new IndustryProcessor().ProcessEntity(_earth, 0);
        }
        var mix = Blends.Of(_storage, Good("prepared-meals"));
        Assert.That(mix["Fish from C"], Is.EqualTo(0.5).Within(1e-6));
        Assert.That(mix["Crops from A"], Is.EqualTo(0.25).Within(1e-6));

        SetStock(ColonyNeeds.FoodId, 0);
        var kept = new Dictionary<string, double>(mix);
        SetStock("prepared-meals", day * 40);
        Blends.Set(_storage, Good("prepared-meals"), kept);
        RunDays(31);
        var parts = ColonyNeeds.Breakdown(_earth, Db).ToDictionary(p => p.Label, p => p.Delta);
        Assert.That(parts["Food variety"], Is.EqualTo(Math.Round(Pulsar4X.Api.BlendMath.VarietyBonus(kept), 1)));
        Assert.That(parts["Food quality"], Is.EqualTo(2.5));
    }

    [Test]
    public void TheWholeFoodChain_IsPlayable()
    {
        var data = _info.Data;
        data.IncrementTechLevel("tech-life-sciences");
        data.IncrementTechLevel("tech-agronomy");
        var researcher = new ResearcherDB(null!)
        {
            PointsPerDay = new ModifiableValue<int>(100_000),
            CostPerDay = new ModifiableValue<decimal>(0),
        };
        var lab = Entity.Create(_info.OwningEntity!.Id);
        _earth.Manager!.AddEntity(lab, new List<BaseDataBlob> { researcher });
        foreach (var id in new[] { "tech-diversified-farming", "tech-food-processing", "tech-food-processing" })
        {
            researcher.TechQueue.Enqueue(id);
            new ResearchProcessor().DoResearch(lab);
        }
        Assert.That(data.Techs["tech-food-processing"].Level, Is.EqualTo(2));

        var site = _earth.Blob<LocalConstructionDB>();
        site.BuildQueue.Clear();
        var industry = _earth.Blob<IndustryAbilityDB>();
        foreach (var template in FarmKinds.GrantedTemplates.OrderBy(x => x))
        {
            var design = _info.ComponentDesigns.Values.Single(d => d.TemplateID == template);
            foreach (var (id, units) in design.ResourceCosts)
                _storage.AddCargoByUnit(Good(id), units * 2);
            int before = industry.ProductionLines.Count;
            site.BuildQueue.Enqueue(new LocalConstructionJob(design));
            for (int day = 0; day < 400 && industry.ProductionLines.Count == before; day++)
            {
                ColonyPowerProcessor.Recalc(_earth);
                new LocalConstructionProcessor().ProcessEntity(_earth, 86400);
            }
            Assert.That(industry.ProductionLines.Count, Is.EqualTo(before + 1), template + " was built");
        }

        SetStock(ColonyNeeds.FoodId, 0);
        SetStock(ColonyNeeds.WaterId, 2_000_000);
        ColonyNeeds.FarmDays(_earth, 5);
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        var works = industry.ProductionLines.First(l => l.Value.IndustryTypeRates.ContainsKey("food-processing"));
        var translator = new CommandTranslator(_game);
        var grown = new Dictionary<string, double>(Blends.Of(_storage, Good(ColonyNeeds.FoodId)));
        Mix(ColonyNeeds.FoodId, (Blends.StapleRations, 1));
        Assert.That(LineView(works.Key).Constructibles.Single(c => c.DesignId == "prepared-meals").WaitReason, Does.StartWith("Needs 2 kinds of food"));
        Blends.Set(_storage, Good(ColonyNeeds.FoodId), grown);
        foreach (var id in new[] { "prepared-meals", "banquet-cuisine" })
        {
            Assert.That(LineView(works.Key).Constructibles.Single(c => c.DesignId == id).WaitReason, Is.Empty, id);
            var result = translator.Translate(_info.OwningEntity!, _earth, new QueueIndustryJobCommand(_earth.Id, works.Key, id, 2, false, false));
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            for (int day = 0; day < 10 && Stock(id) == 0; day++)
            {
                ColonyPowerProcessor.Recalc(_earth);
                new IndustryProcessor().ProcessEntity(_earth, 0);
            }
            Assert.That(Stock(id), Is.GreaterThan(0), id);
        }
        Assert.That(FoodBlend.KindShares(Blends.Of(_storage, Good("banquet-cuisine"))).Keys, Is.EquivalentTo(new[] { FoodBlend.Crops, FoodBlend.Fish, FoodBlend.LabProtein }));

        RunDays(31);
        var labels = ColonyNeeds.Breakdown(_earth, Db).Select(p => p.Label).ToList();
        Assert.That(labels, Does.Contain("Food quality"));
        Assert.That(labels, Does.Contain("Food variety"));
    }

    [Test]
    public void AFoodJob_WaitsForItsMix_AndSaysWhy()
    {
        ResearchAll();
        var industry = _earth.Blob<IndustryAbilityDB>();
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        Install("food-works");
        var (lineId, works) = industry.ProductionLines.First(l => l.Value.IndustryTypeRates.ContainsKey("food-processing"));
        SetStock(ColonyNeeds.FoodId, 5000);
        Mix(ColonyNeeds.FoodId, (Blends.StapleRations, 0.5), ("Crops from A", 0.45), ("Fish from A", 0.05));
        var job = new IndustryJob(_info, "prepared-meals");
        job.InitialiseJob(2, false);
        works.Jobs.Add(job);
        Assert.That(LineView(lineId).Jobs.Single().WaitReason, Is.EqualTo("Needs 2 kinds of food at 10% each (now Crops 95%, Fish 5%)"), "shown before the next pass");
        ColonyPowerProcessor.Recalc(_earth);
        new IndustryProcessor().ProcessEntity(_earth, 0);
        Assert.That(job.NumberCompleted, Is.Zero);
        Assert.That(Stock(ColonyNeeds.FoodId), Is.EqualTo(5000), "a waiting job takes no food");
        Assert.That(works.Jobs, Does.Contain(job));

        Mix(ColonyNeeds.FoodId, (Blends.StapleRations, 0.9), ("Fish from A", 0.1));
        for (int i = 0; i < 5 && job.NumberCompleted < 2; i++)
        {
            ColonyPowerProcessor.Recalc(_earth);
            new IndustryProcessor().ProcessEntity(_earth, 0);
        }
        Assert.That(job.NumberCompleted, Is.EqualTo(2), "it carries on once the mix is right");

        var banquet = _info.IndustryDesigns["banquet-cuisine"];
        Assert.That(CivilianTiers.MixBlock(_earth, banquet), Does.StartWith("Needs 3 kinds of food"));
        Mix(ColonyNeeds.FoodId, ("Greens from A", 1));
        Mix("prepared-meals", ("Crops from A", 0.5), ("Fish from A", 0.5));
        Assert.That(CivilianTiers.MixBlock(_earth, banquet), Is.Empty);
    }

    [Test]
    public void ADullDiet_CostsMoreInALargeColony_AndLessWithVariety()
    {
        Assert.That(CivilianTiers.MonotonyPenalty(8_000, 1), Is.Zero);
        Assert.That(CivilianTiers.MonotonyPenalty(100_000, 1), Is.EqualTo(-2.5).Within(1e-9));
        Assert.That(CivilianTiers.MonotonyPenalty(1_000_000, 1), Is.EqualTo(-5).Within(1e-9));
        Assert.That(CivilianTiers.MonotonyPenalty(1_000_000, 2), Is.EqualTo(-2.5).Within(1e-9));
        Assert.That(CivilianTiers.MonotonyPenalty(1_000_000, 3), Is.Zero);
        var bloc = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.Blob<Pulsar4X.Names.NameDB>().DefaultName == "Euro Consortium");
        var db = bloc.Blob<ColonyNeedsDB>();
        db.Diet = new Dictionary<string, double> { ["Staple Rations"] = 1 };
        Assert.That(ColonyNeeds.Breakdown(bloc, db).Single(p => p.Label == "Dull diet").Delta, Is.EqualTo(-5));
    }

    [Test]
    public void TierTwo_AddsTwoAndAHalfPoints_ToTheBreakdown()
    {
        ResearchAll();
        long month = (long)Math.Ceiling(ColonyNeeds.FoodPerDay(_earth)) * 40;
        SetStock("prepared-meals", month);
        foreach (var (need, tier) in new[] { (ColonyNeeds.ConsumerGoodsId, "quality-goods"), (ColonyNeeds.LuxuryId, "fine-luxuries"), (ColonyNeeds.MedicalId, "advanced-medical-supplies") })
        {
            SetStock(need, 0);
            SetStock(tier, (long)Math.Ceiling(ColonyNeeds.GoodsPerDay(_earth, need) * 30) + 10);
        }
        RunDays(31);
        var parts = ColonyNeeds.Breakdown(_earth, Db).ToDictionary(p => p.Label, p => p.Delta);
        foreach (var label in new[] { "Food quality", "Consumer goods quality", "Luxury goods quality", "Medical supplies quality" })
            Assert.That(parts[label], Is.EqualTo(2.5), label);
        Assert.That(Db.ConsumerMet, Is.True, "a tier meets the need");
    }

    [Test]
    public void HalfTierThree_GivesHalfItsPoints_AndPlainGoodsGiveNone()
    {
        ResearchAll();
        long want = (long)Math.Ceiling(ColonyNeeds.People(_earth) / 1000.0 * ColonyNeeds.WantPer1000(ColonyNeeds.ConsumerGoodsId));
        SetStock("premium-goods", want / 2);
        SetStock(ColonyNeeds.ConsumerGoodsId, want * 2);
        RunDays(31);
        Assert.That(Stock("premium-goods"), Is.Zero);
        Assert.That(Stock(ColonyNeeds.ConsumerGoodsId), Is.EqualTo(want + want / 2));
        Assert.That(Db.ConsumerTierBonus, Is.EqualTo(4.375 * (want / 2) / want).Within(1e-9));
        var labels = ColonyNeeds.Breakdown(_earth, Db).Select(p => p.Label).ToList();
        Assert.That(labels, Does.Contain("Consumer goods quality"));
        Assert.That(labels, Does.Not.Contain("Food quality"));
        Assert.That(labels, Does.Not.Contain("Medical supplies quality"));
    }
}
