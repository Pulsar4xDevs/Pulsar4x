using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Industry-water slice 3: blended goods. Scrap, food and luxury goods are one cargo each, with a per-store blend map:
/// mass-weighted on add, a proportional slice on a move, capped at 8 entries plus Other. Scrap melts at 25 % in a Refinery
/// and 60 % in a Recycler; food variety lifts satisfaction with diminishing returns; luxury origins carry rarity and distance.
/// </summary>
[TestFixture]
public class BlendedGoodsTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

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
    Entity Named(string name) => Colonies().Single(c => c.GetDataBlob<NameDB>().DefaultName == name);
    Entity PlayerEarth() => Colonies().Single(c => c.FactionOwnerID == _player.Id
        && c.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName == "Earth");

    static FactionInfoDB Info(Entity colony) => colony.Manager!.Game.Factions[colony.FactionOwnerID].GetDataBlob<FactionInfoDB>();
    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;

    static void Empty(CargoStorageDB storage, ICargoable good)
    {
        storage.RemoveCargoByUnit(good, storage.GetUnitsStored(good, false));
        storage.BlendMaps.Remove(good.UniqueID);
    }

    // ---------------- the shared blend maths ----------------

    [Test]
    public void Mix_IsMassWeighted_AndAnEmptyPileTakesTheIncomingShares()
    {
        var mix = BlendMath.Mix(new Dictionary<string, double> { ["iron"] = 1 }, 300, new Dictionary<string, double> { ["copper"] = 1 }, 100);
        Assert.That(mix["iron"], Is.EqualTo(0.75).Within(1e-9));
        Assert.That(mix["copper"], Is.EqualTo(0.25).Within(1e-9));

        var fresh = BlendMath.Mix(null, 0, new Dictionary<string, double> { ["iron"] = 2, ["copper"] = 2 }, 50);
        Assert.That(fresh["iron"], Is.EqualTo(0.5).Within(1e-9), "normalised");
    }

    [Test]
    public void Cap_KeepsTheTopEight_AndFoldsTheRestIntoOther()
    {
        var many = Enumerable.Range(0, 12).ToDictionary(i => "m" + i, i => 12.0 - i);
        var capped = BlendMath.Cap(many);
        Assert.That(capped.Count, Is.EqualTo(BlendMath.MaxEntries + 1));
        Assert.That(capped.ContainsKey(BlendMath.Other), Is.True);
        Assert.That(capped.ContainsKey("m0") && capped.ContainsKey("m7"), Is.True);
        Assert.That(capped.ContainsKey("m8"), Is.False);
        Assert.That(capped.Values.Sum(), Is.EqualTo(1).Within(1e-9));
        Assert.That(capped[BlendMath.Other], Is.EqualTo((4.0 + 3 + 2 + 1) / many.Values.Sum()).Within(1e-9));
    }

    // ---------------- stores and moves ----------------

    [Test]
    public void AMove_CarriesAProportionalSlice_TheSourceKeepsItsShares()
    {
        var earth = PlayerEarth();
        var other = Colonies().First(c => c != earth && c.FactionOwnerID == _player.Id && c.HasDataBlob<CargoStorageDB>());
        var from = earth.GetDataBlob<CargoStorageDB>();
        var to = other.GetDataBlob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        Empty(from, scrap);
        Empty(to, scrap);

        Blends.Add(from, scrap, 1000, new Dictionary<string, double> { ["iron"] = 0.8, ["copper"] = 0.2 });
        Blends.Add(to, scrap, 500, new Dictionary<string, double> { ["aluminium"] = 1 });
        Assert.That(Blends.Move(from, to, scrap, 500), Is.EqualTo(500));

        Assert.That(Blends.Of(from, scrap)["iron"], Is.EqualTo(0.8).Within(1e-9), "a slice: the source's shares are unchanged");
        Assert.That(from.GetUnitsStored(scrap, false), Is.EqualTo(500));
        var arrived = Blends.Of(to, scrap);
        Assert.That(arrived["aluminium"], Is.EqualTo(0.5).Within(1e-9));
        Assert.That(arrived["iron"], Is.EqualTo(0.4).Within(1e-9));
        Assert.That(arrived["copper"], Is.EqualTo(0.1).Within(1e-9));
    }

    [Test]
    public void APlainAdd_KeepsThePilesShares_AndAnEmptyPileReadsAsTheDefault()
    {
        var earth = PlayerEarth();
        var storage = earth.GetDataBlob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        Empty(storage, scrap);
        Assert.That(Blends.Of(storage, scrap), Is.EquivalentTo(Blends.Default(scrap)));
        Assert.That(Blends.Default(scrap).Keys, Does.Contain("iron"));

        Blends.Add(storage, scrap, 100, new Dictionary<string, double> { ["copper"] = 1 });
        storage.AddCargoByUnit(scrap, 100);
        Assert.That(Blends.Of(storage, scrap)["copper"], Is.EqualTo(1).Within(1e-9));
        Assert.That(Blends.Of(storage, Good(earth, "iron")), Is.Empty, "a plain good has no blend");
    }

    // ---------------- scrap recipes ----------------

    [Test]
    public void TheRefineryMeltsScrapAt25Percent_TheRecyclerAt60()
    {
        var earth = PlayerEarth();
        var info = Info(earth);
        var storage = earth.GetDataBlob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        Empty(storage, scrap);
        Blends.Add(storage, scrap, 4000, new Dictionary<string, double> { ["iron"] = 0.5, ["copper"] = 0.25, [BlendMath.Other] = 0.25 });

        var smelt = (ProcessedMaterial)info.IndustryDesigns["scrap-smelting"];
        var recycle = (ProcessedMaterial)info.IndustryDesigns["scrap-recycling"];
        Assert.That(smelt.ScrapRecoveryYield, Is.EqualTo(0.25));
        Assert.That(recycle.ScrapRecoveryYield, Is.EqualTo(0.6));
        Assert.That(smelt.IndustryTypeID, Is.EqualTo("refining"));
        Assert.That(recycle.IndustryTypeID, Is.EqualTo("recycling"));

        long input = ScrapRecycling.InputKg(recycle);
        Assert.That(input, Is.GreaterThan(0));
        var low = ScrapRecycling.Returns(storage, scrap, smelt);
        var high = ScrapRecycling.Returns(storage, scrap, recycle);
        Assert.That(low["iron"], Is.EqualTo((long)Math.Floor(ScrapRecycling.InputKg(smelt) * 0.5 * 0.25 + 1e-9)));
        Assert.That(high["iron"], Is.EqualTo((long)Math.Floor(input * 0.5 * 0.6 + 1e-9)));
        Assert.That(high["copper"], Is.EqualTo((long)Math.Floor(input * 0.25 * 0.6 + 1e-9)));
        Assert.That(high.ContainsKey(BlendMath.Other), Is.False, "Other is slag");

        var iron = Good(earth, "iron");
        long ironBefore = storage.GetUnitsStored(iron, false);
        ScrapRecycling.AddReturns(earth, storage, recycle);
        Assert.That(storage.GetUnitsStored(iron, false) - ironBefore, Is.EqualTo(high["iron"] / iron.MassPerUnit));
    }

    [Test]
    public void TheRecycler_IsAStartingDesign_WithRecyclingPoints()
    {
        var info = Info(PlayerEarth());
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-recycler"), Is.True);
        Assert.That(info.Data.CargoGoods.GetAny(ScrapRecycling.ScrapId), Is.Not.Null);
    }

    // ---------------- food ----------------

    [Test]
    public void FoodVariety_HasDiminishingReturns_UpToTen()
    {
        double Bonus(int types) => BlendMath.VarietyBonus(Enumerable.Range(0, types).ToDictionary(i => "f" + i, _ => 1.0));
        Assert.That(Bonus(1), Is.EqualTo(0).Within(1e-9));
        double two = Bonus(2), three = Bonus(3), four = Bonus(4), eight = Bonus(8);
        Assert.That(two, Is.GreaterThan(0));
        Assert.That(three - two, Is.LessThan(two - Bonus(1)), "each new origin adds less");
        Assert.That(four - three, Is.LessThan(three - two));
        Assert.That(eight, Is.LessThan(BlendMath.MaxVarietyBonus));
        Assert.That(BlendMath.VarietyBonus(new Dictionary<string, double> { ["a"] = 0.99, ["b"] = 0.01 }), Is.LessThan(0.5), "a trace is not variety");
    }

    [Test]
    public void FarmsTagTheirFood_AndAVariedPantryLiftsAnOffWorldColony()
    {
        var earth = PlayerEarth();
        Assert.That(Blends.FoodOrigin(earth), Does.EndWith(" Harvest"));

        var luna = Named("Luna Concord");
        var storage = luna.GetDataBlob<CargoStorageDB>();
        var food = Good(luna, ColonyNeeds.FoodId);
        var needs = luna.GetDataBlob<ColonyNeedsDB>();
        Empty(storage, food);
        storage.AddCargoByUnit(food, 1000);
        Assert.That(ColonyNeeds.Breakdown(luna, needs).Any(p => p.Label == "Food variety"), Is.False, "plain rations");

        Blends.Set(storage, food, new Dictionary<string, double> { ["Earth Harvest"] = 0.4, ["Mars Hydroponics"] = 0.3, ["Staple Rations"] = 0.3 });
        var line = ColonyNeeds.Breakdown(luna, needs).Single(p => p.Label == "Food variety");
        Assert.That(line.Delta, Is.InRange(0.5, BlendMath.MaxVarietyBonus));
        Assert.That(BlendMath.FoodGrade(Blends.Of(storage, food), new HashSet<string> { "Staple Rations" }), Is.EqualTo("Fresh"));
    }

    // ---------------- grading and value ----------------

    [Test]
    public void ScrapGrades_FollowTheirConstituents_AndMeltValueScalesWithYield()
    {
        Assert.That(BlendMath.ScrapGrade(new Dictionary<string, double> { ["iron"] = 0.9, ["copper"] = 0.1 }), Is.EqualTo("Bulk"));
        string exotic = BlendMath.ExoticConstituents.First();
        Assert.That(BlendMath.ScrapGrade(new Dictionary<string, double> { [exotic] = 0.3, ["iron"] = 0.7 }), Is.EqualTo("Exotic"));

        var mix = new Dictionary<string, double> { ["iron"] = 0.5, ["copper"] = 0.5 };
        Func<string, double?> price = id => id == "iron" ? 2 : 10;
        Assert.That(BlendMath.MeltValue(mix, price, 0.6), Is.EqualTo((0.5 * 2 + 0.5 * 10) * 0.6).Within(1e-9));
        Assert.That(BlendMath.MeltValue(mix, price, 0.25), Is.LessThan(BlendMath.MeltValue(mix, price, 0.6)));
    }

    [Test]
    public void LuxuryValue_RisesWithRarityAndDistance_AndSpiceOriginsAreWorthMore()
    {
        double home = BlendMath.LuxuryValue(100, local: true, destinationShare: 1, distanceAu: 0);
        double far = BlendMath.LuxuryValue(100, local: false, destinationShare: 0, distanceAu: 5);
        Assert.That(home, Is.EqualTo(100).Within(1e-9));
        Assert.That(far, Is.EqualTo(100 * 2 * 1.75).Within(1e-9));
        Assert.That(BlendMath.LuxuryValue(100, false, 0.5, 1), Is.LessThan(BlendMath.LuxuryValue(100, false, 0, 1)), "common at the destination is worth less");
        Assert.That(BlendMath.DistanceFactor(1000), Is.EqualTo(BlendMath.MaxDistanceFactor));
        Assert.That(BlendMath.OriginBonus("Arrakis Spice Delicacies"), Is.EqualTo(BlendMath.SpiceOriginBonus));
        Assert.That(BlendMath.LuxuryGrade(far / 100), Is.EqualTo("Rare"));
        Assert.That(BlendMath.LuxuryGrade(1), Is.EqualTo("Common"));
    }

    [Test]
    public void MadeLuxuries_CarryTheirBodysOrigin()
    {
        var earth = PlayerEarth();
        var storage = earth.GetDataBlob<CargoStorageDB>();
        var luxury = (ProcessedMaterial)Info(earth).IndustryDesigns[BlendMath.LuxuryId];
        Empty(storage, luxury);
        var job = new IndustryJob(Info(earth), luxury.UniqueID) { NumberOrdered = 2 };
        var line = earth.GetDataBlob<IndustryAbilityDB>().ProductionLines.Keys.First();
        luxury.OnConstructionComplete(earth, storage, line, job, luxury);
        Assert.That(Blends.Of(storage, luxury).Keys.Single(), Is.EqualTo("Earth Crafts"));
    }

    // ---------------- the hybrid market view ----------------

    [Test]
    public void TheHybridMarket_ListsAnotherOfficesScrapAsAnAssayedLot_GradedAndValuedAtItsMelt()
    {
        var earth = PlayerEarth();
        var luna = Named("Luna Concord");
        var store = luna.GetDataBlob<CargoStorageDB>();
        var scrap = Good(luna, ScrapRecycling.ScrapId);
        Empty(store, scrap);
        Blends.Add(store, scrap, 50_000, new Dictionary<string, double> { ["iron"] = 0.8, ["stainless-steel"] = 0.2 });
        var book = luna.GetDataBlob<Pulsar4X.Logistics.LogiBaseDB>();
        book.Listings[scrap.UniqueID] = new Pulsar4X.Logistics.MarketListing { CargoId = scrap.UniqueID, SellQuantity = 30_000, Ask = 0.01m };

        var view = Pulsar4X.Engine.Api.BlendProjection.MarketOf(earth, _player.Id);
        Assert.That(view, Is.Not.Null);
        var lot = view!.Lots.Single(l => l.SellerId == luna.Id && l.Blend.CargoId == ScrapRecycling.ScrapId);
        Assert.That(lot.Units, Is.EqualTo(30_000), "what the listing sells, not the whole pile");
        Assert.That(lot.Blend.Grade, Is.EqualTo("Bulk"));
        Assert.That(lot.Blend.Shares.Select(x => x.Id), Is.EquivalentTo(new[] { "iron", "stainless-steel" }));
        double melt = (double)ScrapRecycling.MeltPrice(_game, Info(earth), Blends.Of(store, scrap), ScrapRecycling.MarketYield) * scrap.MassPerUnit;
        Assert.That(lot.Blend.MeltPerUnit, Is.EqualTo(melt).Within(1e-9));
        Assert.That(lot.Blend.RefineryMeltPerUnit, Is.EqualTo(melt * 0.25 / 0.6).Within(1e-9));
        Assert.That(lot.Ask, Is.LessThan((decimal)melt), "a lot below its melt value: a bargain");

        // The warehouse row carries the same blend.
        var cargo = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(luna, luna.FactionOwnerID).GetView<CargoStorageView>()!;
        var row = cargo.Stores.SelectMany(t => t.Items).Single(i => i.CargoId == ScrapRecycling.ScrapId);
        Assert.That(row.Blend, Is.Not.Null);
        Assert.That(row.Blend!.Badge, Does.Contain("Iron"));
    }
}
