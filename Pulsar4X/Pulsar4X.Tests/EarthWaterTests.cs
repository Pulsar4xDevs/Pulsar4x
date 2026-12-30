using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Item 34: cheap water on Earth. The early Earth start had no water and no way to get any: the Ice Mine costs
/// Concrete (then Space-Crete), and Concrete needs water. The interim free ocean water is gone (industry-water slice 1):
/// each Earth colony starts with a Water Works (10 t a day) and 30 t of water, and its buildings stop at the water ceiling.
/// </summary>
[TestFixture]
public class EarthWaterTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string SpaceCrete = "space-crete";
    const string IceMine = "default-design-ice-mine";

    Game _game = null!;
    Entity _player = null!;

    void Start(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity Named(string name) => Colonies().Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);
    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    Entity PlayerEarth() => Colonies().Single(c => c.FactionOwnerID == _player.Id
        && ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var planetEntityNameDB) ? planetEntityNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");

    void SetStock(Entity c, string id, long units)
    {
        if (!c.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var good = Info.Data.CargoGoods.GetAny(id)!;
        long have = storage.GetUnitsStored(good, false);
        if (have > units) storage.RemoveCargoByUnit(good, have - units);
        else if (units > have) storage.AddCargoByUnit(good, units - have);
    }

    long Stock(Entity c, string id) => (c.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(Info.Data.CargoGoods.GetAny(id)!, false);

    [Test]
    public void EarlyTechEarth_StartsWithWaterWorks_AndKeepsItsPeopleWatered()
    {
        Start(EarlyTech);
        var earth = PlayerEarth();
        Assert.That(ColonyNeeds.HasLocalWater(earth), Is.True);
        long start = Stock(earth, ColonyNeeds.WaterId);
        Assert.That(start, Is.EqualTo((long)(ColonyNeeds.WaterPerDay(earth) * ColonyNeeds.WarnDays)), "starts with 30 days of water at comfort");
        Assert.That(WaterSector.Capacity(earth, WaterPlantKind.Pump), Is.GreaterThanOrEqualTo(30_000), "three Water Works, 30 t a day");
        var t = earth.StarSysDateTime;
        for (int i = 0; i <= 10; i++)
            ColonyNeeds.RunDay(earth, t.AddDays(i));
        Assert.That(earth.Blob<ColonyNeedsDB>().WaterPerPerson, Is.GreaterThanOrEqualTo(ColonyNeeds.WaterPerPersonPerDay));
        Assert.That(Stock(earth, ColonyNeeds.WaterId), Is.GreaterThanOrEqualTo(start), "the Water Works and the treatment plant keep up");
    }

    /// <summary>The water buildings stop exactly at a player's water Make.</summary>
    [Test]
    public void AWaterMakeRule_IsTheCeiling()
    {
        Start(EarlyTech);
        var earth = PlayerEarth();
        long ceiling = WaterSector.Ceiling(earth);
        // Twice the ceiling: water is in the fluid store (Fluid Tank Farm) since 28 Dec 2026, and a rule that would overfill it is refused.
        Assert.That(Pulsar4X.Logistics.StockRules.Set(earth, ColonyNeeds.WaterId, ceiling * 2, null), Is.Null);
        Assert.That(WaterSector.Ceiling(earth), Is.EqualTo(ceiling * 2));
    }

    /// <summary>
    /// Regolith answer 11, kept for the water buildings: they stop at the warehouse's water Make when one is set (the player's
    /// colony; an old water IndustryMax is ignored there), higher or lower than the 40 days of use they stop at otherwise on
    /// Earth; what they could not store is spare for the people.
    /// </summary>
    [Test]
    public void TheWaterBuildings_StopAtTheWaterMake_ElseFortyDaysOfUseOnEarth()
    {
        Start(EarlyTech);
        var earth = PlayerEarth();
        double use = ColonyNeeds.WaterPerDay(earth) + ColonyNeeds.FarmPoints(earth);
        Assert.That(WaterSector.Ceiling(earth), Is.EqualTo((long)Math.Ceiling(use * WaterSector.HabitableCeilingDays)),
            "no rule: 40 days of the people's and farms' water on a habitable world");

        Assert.That(Pulsar4X.Logistics.StockRules.SetRange(earth, ColonyNeeds.WaterId, null, null, 55_000, null), Is.Null);
        Assert.That(WaterSector.Ceiling(earth), Is.EqualTo((long)Math.Ceiling(use * WaterSector.HabitableCeilingDays)),
            "an old IndustryMax does nothing on the player's colony");

        Assert.That(Pulsar4X.Logistics.StockRules.SetRange(earth, ColonyNeeds.WaterId, null, 55_000, null, null), Is.Null);
        Assert.That(WaterSector.Ceiling(earth), Is.EqualTo(55_000));
        SetStock(earth, ColonyNeeds.WaterId, 50_000);
        long added = WaterSector.SourceDays(earth, 1, out double spare);
        Assert.That(added, Is.EqualTo(5_000), "fills to the Make");
        Assert.That(Stock(earth, ColonyNeeds.WaterId), Is.EqualTo(55_000));
        Assert.That(spare, Is.EqualTo(WaterSector.Capacity(earth, WaterPlantKind.Pump) - 5_000).Within(1), "the rest of the day's pumping is spare");

        Assert.That(Pulsar4X.Logistics.StockRules.SetRange(earth, ColonyNeeds.WaterId, null, 12_000, null, null), Is.Null);
        Assert.That(WaterSector.Ceiling(earth), Is.EqualTo(12_000), "and stops lower when the Make is lower");

        Assert.That(Pulsar4X.Logistics.StockRules.SetRange(earth, ColonyNeeds.WaterId, 5_000, null, null, null), Is.Null,
            "a rule with no Make");
        Assert.That(WaterSector.Ceiling(earth), Is.EqualTo((long)Math.Ceiling(use * WaterSector.HabitableCeilingDays)), "falls back to the days of use");
    }

    [Test]
    public void OnlyOpenWaterWorlds_CanPump()
    {
        Start(WarpTechStart);
        foreach (var name in new[] { "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" })
        {
            Assert.That(ColonyNeeds.HasLocalWater(Named(name)), Is.True, name);
            Assert.That(WaterSector.Capacity(Named(name), WaterPlantKind.Pump), Is.GreaterThanOrEqualTo(10_000), name + " has a Water Works");
        }
        foreach (var name in new[] { "Mars HQ", "Luna Concord", "Ceres Depot" })
        {
            var colony = Named(name);
            Assert.That(ColonyNeeds.HasLocalWater(colony), Is.False, name);
            Assert.That(WaterSector.Works(colony, WaterPlantKind.Pump), Is.False, name + ": a Water Works would not pump here");
        }
    }

    /// <summary>
    /// The playthrough deadlock: an Ice Mine waits on 15,000 Concrete, and Concrete waits on water. With the other
    /// inputs stocked and no water at all, Earth's Water Works lets the refinery make the Concrete and the mine draw it.
    /// </summary>
    [Test]
    public void EarlyTechEarth_WithNoWater_MakesSpaceCrete_AndUnsticksTheIceMine()
    {
        Start(EarlyTech);
        var earth = PlayerEarth();
        if (!earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();

        var crete = Info.IndustryDesigns[SpaceCrete];
        var mine = Info.IndustryDesigns[IceMine];
        long creteNeeded = mine.ResourceCosts[SpaceCrete];
        Assert.That(creteNeeded, Is.EqualTo(15_000), "an Ice Mine costs 15 t of Concrete (30% of a site-built facility, 2026-12-23)");
        int batches = (int)Math.Ceiling(creteNeeded / (double)crete.OutputAmount);

        SetStock(earth, ColonyNeeds.WaterId, 0);
        SetStock(earth, SpaceCrete, 0);
        // Every input but water, enough for the Concrete and the mine.
        foreach (var (id, amount) in crete.ResourceCosts.Where(kv => kv.Key != ColonyNeeds.WaterId))
            SetStock(earth, id, Stock(earth, id) + amount * batches);
        foreach (var (id, amount) in mine.ResourceCosts.Where(kv => kv.Key != SpaceCrete))
            SetStock(earth, id, Stock(earth, id) + amount);

        var refinery = industry.ProductionLines.Values.First(l => l.IndustryTypeRates.ContainsKey(crete.IndustryTypeID));
        var builder = industry.ProductionLines.Values.First(l => l.IndustryTypeRates.ContainsKey(mine.IndustryTypeID));
        var creteJob = new IndustryJob(Info, SpaceCrete);
        creteJob.InitialiseJob((ushort)batches, false);
        refinery.Jobs.Add(creteJob);
        var mineJob = new IndustryJob(Info, IceMine);
        mineJob.InitialiseJob(1, false);
        builder.Jobs.Add(mineJob);

        var t = earth.StarSysDateTime;
        var processor = new IndustryProcessor();
        int day = 0;
        for (; day < 30 && mineJob.ResourcesRequiredRemaining.GetValueOrDefault(SpaceCrete) > 0; day++)
        {
            ColonyNeeds.RunDay(earth, t.AddDays(day));
            ColonyPowerProcessor.Recalc(earth);
            processor.ProcessEntity(earth, 0);
        }
        TestContext.Out.WriteLine($"Day {day}: Concrete batches {creteJob.NumberCompleted}/{batches}, " +
                                  $"mine still needs {mineJob.ResourcesRequiredRemaining.GetValueOrDefault(SpaceCrete)} Concrete, water {Stock(earth, ColonyNeeds.WaterId)}");

        Assert.That(creteJob.NumberCompleted, Is.EqualTo(batches), "the refinery made every batch of Concrete");
        Assert.That(mineJob.ResourcesRequiredRemaining.GetValueOrDefault(SpaceCrete), Is.EqualTo(0), "the Ice Mine drew all its Concrete");
        Assert.That(mineJob.Status, Is.Not.EqualTo(IndustryJobStatus.MissingResources));
        Assert.That(Stock(earth, ColonyNeeds.WaterId), Is.GreaterThan(0), "Earth is not left dry");
    }
}
