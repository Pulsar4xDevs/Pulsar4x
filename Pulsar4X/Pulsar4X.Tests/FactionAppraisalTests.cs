using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog 23, assets valuation (docs/plans/assets-valuation.md): bank (accrual), ships (with hulls on slips),
/// installations/components, stockpiles (with ordnance in magazines), in production (part-built jobs) and tech, each at
/// build cost and at market price, on a real Warp Tech start; population reported and left out of the total; a
/// damaged ship keeps its value; appraising changes nothing; the faction snapshot carries the breakdown; the
/// embodied energy cache survives parallel callers.
/// </summary>
[TestFixture]
[NonParallelizable]
public class FactionAppraisalTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _earth = null!;

    /// <summary>Set by a test that changes the game: the next test then gets a new one. The others share it.</summary>
    bool _changed = true;

    [SetUp]
    public void SetUp()
    {
        if (!_changed)
            return;
        _changed = false;
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        (_game, _player) = (created.game, created.faction);
        _earth = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _player.Id && c.HasDataBlob<NavalAcademyDB>());
    }

    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    FactionAppraisal.Result Appraise() => FactionAppraisal.Appraise(_game, _player.Id)!;
    double CreditsPerKWh => EnergyPricing.CreditsPerKWh(_game);

    static AssetsValue Sum(FactionAppraisal.Result a)
        => a.Bank + a.Ships + a.InstallationsAndComponents + a.Stockpiles + a.InProduction + a.Tech;

    [Test]
    public void EarthStart_HasAValueInEveryCategory_AndTotalIsTheirSum()
    {
        var a = Appraise();
        TestContext.Progress.WriteLine(
            $"Warp Tech start, player, build (market): bank {a.Bank.Build:N2} ({a.Bank.Market:N2}), ships {a.Ships.Build:N2} ({a.Ships.Market:N2}), " +
            $"installations/components {a.InstallationsAndComponents.Build:N2} ({a.InstallationsAndComponents.Market:N2}), " +
            $"stockpiles {a.Stockpiles.Build:N2} ({a.Stockpiles.Market:N2}), in production {a.InProduction.Build:N2} ({a.InProduction.Market:N2}), " +
            $"tech {a.Tech.Build:N2} ({a.Tech.Market:N2}), total {a.Total.Build:N2} ({a.Total.Market:N2}); " +
            $"ledger {a.LedgerBalance:N2}, accrued wages {a.AccruedWages:N2}, accrued lab costs {a.AccruedLabCosts:N2}; " +
            $"population {a.PopulationHeadCount:N0} (not valued); research kWh per point {FactionAppraisal.ResearchKWhPerPoint(Info):N2}, " +
            $"research points {FactionAppraisal.ResearchPoints(Info.Data):N0}, tech multiplier {FactionAppraisal.TechValueMultiplier}");

        Assert.That(a.Bank.Build, Is.EqualTo(Math.Round(Info.Money.GetCurrentFunds() - Info.AccruedOwed, 2)));
        Assert.That(a.Ships.Build, Is.GreaterThan(0m));
        Assert.That(a.InstallationsAndComponents.Build, Is.GreaterThan(0m));
        Assert.That(a.Stockpiles.Build, Is.GreaterThan(0m));
        Assert.That(a.Tech.Build, Is.GreaterThanOrEqualTo(0m));
        Assert.That(a.Total, Is.EqualTo(Sum(a)));
    }

    [Test]
    public void EveryCategory_HasBuildAndMarket_MarketAtLeastBuildForGoods_AndEqualWhereThereIsNoMarket()
    {
        var a = Appraise();

        Assert.That(a.Ships.Market, Is.GreaterThanOrEqualTo(a.Ships.Build));
        Assert.That(a.Ships.Market, Is.GreaterThan(a.Ships.Build), "ships take the seed-ask markup");
        Assert.That(a.InstallationsAndComponents.Market, Is.GreaterThanOrEqualTo(a.InstallationsAndComponents.Build));
        Assert.That(a.Stockpiles.Market, Is.GreaterThanOrEqualTo(a.Stockpiles.Build));
        Assert.That(a.Stockpiles.Market, Is.GreaterThan(a.Stockpiles.Build));
        Assert.That(a.Bank.Market, Is.EqualTo(a.Bank.Build), "bank has no market price");
        Assert.That(a.Tech.Market, Is.EqualTo(a.Tech.Build), "tech has no market price");
        Assert.That(a.InProduction.Market, Is.EqualTo(a.InProduction.Build), "a part-built job has no market price");
        Assert.That(a.Total.Market, Is.EqualTo(Sum(a).Market));
    }

    [Test]
    public void Ships_AreEachOwnedShipsDesignAtBuildCost()
    {
        var energy = EmbodiedEnergy.For(Info.Data);
        double kWh = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Where(s => s.FactionOwnerID == _player.Id)
            .Sum(s => energy.OfDesign((s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design, Info));
        double hullKWh = OwnedColonies().Where(c => c.HasDataBlob<IndustryAbilityDB>())
            .SelectMany(c => (c.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB) ? industryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB))).ProductionLines.Values)
            .SelectMany(l => l.Hulls).Sum(h => energy.PerUnit(h.DesignId, Info));

        Assert.That(kWh, Is.GreaterThan(0));
        Assert.That(Appraise().Ships.Build, Is.EqualTo(Math.Round((decimal)((kWh + hullKWh) * CreditsPerKWh), 2)));
        Assert.That(Appraise().Ships.Market, Is.EqualTo(EnergyPricing.Round(EnergyPricing.Credits(_game, kWh + hullKWh))));
    }

    [Test]
    public void HullOnASlip_CountsAsAShipAtItsDesignsBuildCost()
    {
        _changed = true;
        var design = Info.ShipDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal).First();
        double kWh = EmbodiedEnergy.For(Info.Data).PerUnit(design.UniqueID, Info);
        Assume.That(kWh, Is.GreaterThan(0));
        var before = Appraise();

        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var earthIndustryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        earthIndustryAbilityDB.ProductionLines.Values.First().Hulls.Add(
            new IndustryAbilityDB.YardHull { DesignId = design.UniqueID, Name = "Slip test", Mass = design.MassPerUnit });
        var after = Appraise();

        Assert.That((double)(after.Ships.Build - before.Ships.Build), Is.EqualTo(kWh * CreditsPerKWh).Within(0.011));
        Assert.That(after.Ships.Market - before.Ships.Market, Is.GreaterThan(after.Ships.Build - before.Ships.Build));
        Assert.That(after.Stockpiles, Is.EqualTo(before.Stockpiles));
        Assert.That(after.InProduction, Is.EqualTo(before.InProduction));
    }

    [Test]
    public void PartBuiltJob_CountsTheInputsTakenAndTheEnergyOfThePointsDone_InProduction()
    {
        _changed = true;
        var design = Info.IndustryDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal)
            .First(d => d.ResourceCosts != null && d.ResourceCosts.Any(kv => kv.Value > 0) && d.IndustryPointCosts > 2 && d.EnergyCost > 0);
        var job = new IndustryJob(Info, design.UniqueID);
        var (input, cost) = job.ResourcesCosts.First(kv => kv.Value > 0);
        job.ResourcesRequiredRemaining[input] = 0;           // all of one input taken from the stores
        job.ProductionPointsLeft = job.ProductionPointsCost - 2; // two points done
        var energy = EmbodiedEnergy.For(Info.Data);
        double expected = cost * energy.PerUnit(input, Info) + 2 * job.EnergyPerPoint;
        Assume.That(expected, Is.GreaterThan(0));
        var before = Appraise();

        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        industryAbilityDB.ProductionLines.Values.First().Jobs.Add(job);
        var after = Appraise();

        Assert.That((double)(after.InProduction.Build - before.InProduction.Build), Is.EqualTo(expected * CreditsPerKWh).Within(0.011));
        Assert.That(after.InProduction.Market, Is.EqualTo(after.InProduction.Build));
        Assert.That(after.Total.Build - before.Total.Build, Is.EqualTo(after.InProduction.Build - before.InProduction.Build));
    }

    [Test]
    public void QueuedJobNotStarted_IsNotCounted()
    {
        _changed = true;
        var before = Appraise();
        var design = Info.IndustryDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal).First();
        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        industryAbilityDB.ProductionLines.Values.First().Jobs.Add(new IndustryJob(Info, design.UniqueID));
        Assert.That(Appraise().InProduction, Is.EqualTo(before.InProduction));
    }

    [Test]
    public void OrdnanceInALaunchersMagazine_CountsAsStockpiles()
    {
        _changed = true;
        var launcher = Design("missile-launcher");
        var missile = new OrdnanceDesign(Info, "appraisal-missile", 0, new List<(ComponentDesign, int)> { (Design("missile-srb"), 3) });
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).First(s => s.FactionOwnerID == _player.Id);
        var before = Appraise();

        ship.AddComponent(launcher);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var weapon = componentInstancesDB.AllComponents.Values
            .Single(c => c.Design == launcher).GetAbilityState<WeaponState>();
        Assert.That(weapon.AssignOrdnance(missile), Is.True);
        var generic = launcher.GetAttribute<GenericWeaponAtb>();
        long rounds = weapon.InternalMagCurAmount / generic.AmountPerShot;
        Assume.That(rounds, Is.GreaterThan(0));
        double perRound = EmbodiedEnergy.For(Info.Data).OfDesign(missile, Info);
        Assume.That(perRound, Is.GreaterThan(0));
        var after = Appraise();

        Assert.That((double)(after.Stockpiles.Build - before.Stockpiles.Build), Is.EqualTo(rounds * perRound * CreditsPerKWh).Within(0.011));
        Assert.That(after.Stockpiles.Market - before.Stockpiles.Market, Is.GreaterThanOrEqualTo(after.Stockpiles.Build - before.Stockpiles.Build));
        Assert.That(after.Ships, Is.EqualTo(before.Ships), "a ship is valued at its design; the mounted launcher is not in it");
    }

    [Test]
    public void Installations_AreEveryMountedPartOnTheColoniesAtBuildCost()
    {
        var energy = EmbodiedEnergy.For(Info.Data);
        double kWh = 0;
        foreach (var colony in OwnedColonies())
            if (colony.TryGetDataBlob<ComponentInstancesDB>(out var installed))
                foreach (var instance in installed.AllComponents.Values)
                    kWh += energy.OfDesign(instance.Design, Info);

        Assert.That(kWh, Is.GreaterThan(0));
        Assert.That(Appraise().InstallationsAndComponents.Build, Is.EqualTo(Math.Round((decimal)(kWh * CreditsPerKWh), 2)));
    }

    [Test]
    public void Stockpiles_RiseByTheBuildCostOfAddedIron_AndItsMarketPrice()
    {
        _changed = true;
        var before = Appraise();
        var iron = Info.Data.CargoGoods.GetAny("iron")!;
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long added = storage.AddCargoByUnit(iron, 1000);
        Assume.That(added, Is.EqualTo(1000), "Earth has room for 1000 iron");

        double perUnit = EmbodiedEnergy.For(Info.Data).PerUnit("iron");
        decimal price = Pulsar4X.Logistics.MarketAppraisal.MarketUnitPrice(_game, _earth, Info.Data, "iron", out _)!.Value;
        Assert.That(perUnit, Is.GreaterThan(0));
        var after = Appraise();
        Assert.That((double)(after.Stockpiles.Build - before.Stockpiles.Build), Is.EqualTo(1000 * perUnit * CreditsPerKWh).Within(0.011));
        Assert.That(after.Stockpiles.Market - before.Stockpiles.Market, Is.EqualTo(1000 * price));
        Assert.That(price, Is.GreaterThanOrEqualTo((decimal)(perUnit * CreditsPerKWh)));
        Assert.That(after.Ships, Is.EqualTo(before.Ships));
        Assert.That(after.InstallationsAndComponents, Is.EqualTo(before.InstallationsAndComponents));
    }

    [Test]
    public void Bank_IsTheLedgerBalance()
    {
        _changed = true;
        var before = Appraise();
        Info.Money.AddIncome(_earth.StarSysDateTime, TransactionCategory.Trade, "appraisal test", 1234.5m);
        var after = Appraise();
        Assert.That(after.Bank.Build - before.Bank.Build, Is.EqualTo(1234.5m));
        Assert.That(after.LedgerBalance - before.LedgerBalance, Is.EqualTo(1234.5m));
        Assert.That(after.Total.Build - before.Total.Build, Is.EqualTo(1234.5m));
        Assert.That(after.Total.Market - before.Total.Market, Is.EqualTo(1234.5m));
    }

    [Test]
    public void Bank_IsAccrual_AccruedWagesAndLabCostsAreLiabilities()
    {
        _changed = true;
        var before = Appraise();
        Info.AccruedWages += 1000m;
        Info.AccruedStaffWages += 200m;
        Info.AccruedResearch += 30m;
        var after = Appraise();

        Assert.That(after.LedgerBalance, Is.EqualTo(before.LedgerBalance), "nothing is billed");
        Assert.That(after.AccruedWages - before.AccruedWages, Is.EqualTo(1200m));
        Assert.That(after.AccruedLabCosts - before.AccruedLabCosts, Is.EqualTo(30m));
        Assert.That(after.Bank.Build, Is.EqualTo(after.LedgerBalance - after.AccruedWages - after.AccruedLabCosts));
        Assert.That(before.Bank.Build - after.Bank.Build, Is.EqualTo(1230m));
        Assert.That(before.Total.Build - after.Total.Build, Is.EqualTo(1230m));
    }

    [Test]
    public void Tech_IsBaseResearchEnergyCostTimesTheNamedMultiplier()
    {
        _changed = true;
        // basemod Research Lab: 5 points a day, 1,500 kW → 1,500 x 24 / 5 kWh a point. The 10,000 cr a day running cost is not energy.
        double kWhPerPoint = FactionAppraisal.ResearchKWhPerPoint(Info);
        Assert.That(kWhPerPoint, Is.EqualTo(1500.0 * 24 / 5).Within(1e-6));
        Assert.That(FactionAppraisal.TechValueMultiplier, Is.EqualTo(1.5));

        var start = Appraise();
        Assert.That((double)start.Tech.Build,
            Is.EqualTo(FactionAppraisal.ResearchPoints(Info.Data) * kWhPerPoint * CreditsPerKWh * FactionAppraisal.TechValueMultiplier).Within(0.011),
            "starting techs count");

        var tech = Info.Data.Techs.Values.OrderBy(t => t.UniqueID, StringComparer.Ordinal).First(t => t.Level < t.MaxLevel);
        Assert.That(FactionAppraisal.TechRarityFactor(_game, _player.Id, tech), Is.EqualTo(1), "the rarity hook is not built");
        int levelCost = tech.TechCostFormula();
        Info.Data.IncrementTechLevel(tech);
        var after = Appraise();

        Assert.That((double)(after.Tech.Build - start.Tech.Build),
            Is.EqualTo(levelCost * kWhPerPoint * CreditsPerKWh * FactionAppraisal.TechValueMultiplier).Within(0.011));
    }

    [Test]
    public void ColonyBody_IsNotValued()
    {
        // The body only counts as its scan data / intel, which has no engine price yet: 0, so there is no body line
        // and the total is the six categories.
        var a = Appraise();
        Assert.That(a.Total, Is.EqualTo(Sum(a)), "no body line in the total");
        Assert.That(typeof(FactionAppraisal.Result).GetProperties().Select(p => p.Name),
            Has.None.Contains("Body"), "no body category");
    }

    [Test]
    public void Population_IsReportedAndNotValued()
    {
        _changed = true;
        long heads = OwnedColonies().Sum(c => c.Blob<ColonyInfoDB>().Population.Values.Sum());
        var a = Appraise();

        Assert.That(heads, Is.GreaterThan(0));
        Assert.That(a.PopulationHeadCount, Is.EqualTo(heads));
        Assert.That(a.Total, Is.EqualTo(Sum(a)));

        if (!_earth.TryGetDataBlob<ColonyInfoDB>(out var earthColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var earthPeople = earthColonyInfoDB.Population;
        int species = earthPeople.Keys.First();
        earthPeople[species] += 1_000_000;
        var more = Appraise();
        Assert.That(more.PopulationHeadCount, Is.EqualTo(heads + 1_000_000));
        Assert.That(more.Total, Is.EqualTo(a.Total));
    }

    [Test]
    public void DamagedShip_KeepsItsFullValue()
    {
        _changed = true;
        var before = Appraise();
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).First(s => s.FactionOwnerID == _player.Id);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var parts = shipComponentInstancesDB.AllComponents.Values.ToList();
        Assume.That(parts, Is.Not.Empty);
        foreach (var part in parts)
            part.HealthPercent = 0.1f;

        Assert.That(Appraise().Ships, Is.EqualTo(before.Ships));
    }

    [Test]
    public void Appraising_ChangesNothing()
    {
        decimal funds = Info.Money.GetCurrentFunds();
        decimal owed = Info.AccruedOwed;
        int rows = Info.Money.GetAllTransactions().Count;
        var levels = Info.Data.Techs.Values.ToDictionary(t => t.UniqueID, t => (t.Level, t.ResearchProgress, t.ResearchCost));
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var cargo = cargoStorageDB.TypeStores
            .SelectMany(kv => kv.Value.CurrentStoreInUnits.Select(u => (kv.Key, u.Key, u.Value))).ToList();
        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        var jobs = industryAbilityDB.ProductionLines.Values
            .SelectMany(l => l.Jobs.Select(j => (j.JobID, j.ProductionPointsLeft, j.ResourcesRequiredRemaining.Values.Sum()))).ToList();
        int ships = _game.Systems.Sum(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>().Count);

        var first = Appraise();
        var second = Appraise();

        Assert.That(second, Is.EqualTo(first));
        Assert.That(Info.Money.GetCurrentFunds(), Is.EqualTo(funds));
        Assert.That(Info.AccruedOwed, Is.EqualTo(owed));
        Assert.That(Info.Money.GetAllTransactions().Count, Is.EqualTo(rows));
        Assert.That(Info.Data.Techs.Values.ToDictionary(t => t.UniqueID, t => (t.Level, t.ResearchProgress, t.ResearchCost)), Is.EqualTo(levels));
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var earthCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(earthCargoStorageDB.TypeStores
            .SelectMany(kv => kv.Value.CurrentStoreInUnits.Select(u => (kv.Key, u.Key, u.Value))).ToList(), Is.EqualTo(cargo));
        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB2)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(industryAbilityDB2.ProductionLines.Values
            .SelectMany(l => l.Jobs.Select(j => (j.JobID, j.ProductionPointsLeft, j.ResourcesRequiredRemaining.Values.Sum()))).ToList(), Is.EqualTo(jobs));
        Assert.That(_game.Systems.Sum(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>().Count), Is.EqualTo(ships));
    }

    [Test]
    public void FactionSnapshot_CarriesTheBreakdown()
    {
        var a = Appraise();
        var view = new GameProjector(_game).ProjectFaction(_player.Id)!.AssetsValuation;

        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Bank, Is.EqualTo(a.Bank));
        Assert.That(view.Ships, Is.EqualTo(a.Ships));
        Assert.That(view.InstallationsAndComponents, Is.EqualTo(a.InstallationsAndComponents));
        Assert.That(view.Stockpiles, Is.EqualTo(a.Stockpiles));
        Assert.That(view.InProduction, Is.EqualTo(a.InProduction));
        Assert.That(view.Tech, Is.EqualTo(a.Tech));
        Assert.That(view.Total, Is.EqualTo(a.Total));
        Assert.That(view.LedgerBalance, Is.EqualTo(a.LedgerBalance));
        Assert.That(view.AccruedWages, Is.EqualTo(a.AccruedWages));
        Assert.That(view.AccruedLabCosts, Is.EqualTo(a.AccruedLabCosts));
        Assert.That(view.PopulationHeadCount, Is.EqualTo(a.PopulationHeadCount));
    }

    [Test]
    public void UnknownFaction_IsNotAppraised()
    {
        Assert.That(FactionAppraisal.Appraise(_game, -12345), Is.Null);
    }

    [Test]
    public void EmbodiedEnergyCache_GivesTheSameValues_UnderAParallelHammer()
    {
        var ids = Info.Data.CargoGoods.GetAll().Select(kv => kv.Value.UniqueID)
            .Concat(Info.ComponentDesigns.Keys).Concat(Info.ShipDesigns.Keys).Concat(Info.IndustryDesigns.Keys)
            .Distinct().ToList();
        EmbodiedEnergy.Invalidate(Info.Data);
        var reference = ids.ToDictionary(id => id, id => EmbodiedEnergy.For(Info.Data).PerUnit(id, Info));
        Assume.That(EmbodiedEnergy.For(Info.Data).Cycles, Is.Empty);

        for (int round = 0; round < 10; round++)
        {
            EmbodiedEnergy.Invalidate(Info.Data);
            var energy = EmbodiedEnergy.For(Info.Data);
            var wrong = new ConcurrentBag<string>();
            var errors = new ConcurrentBag<Exception>();
            Parallel.For(0, ids.Count * 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            {
                // Each thread walks the ids from a different start, so the same recipe tree is summed at once.
                string id = ids[(i * 7919) % ids.Count];
                try
                {
                    if (energy.PerUnit(id, Info) != reference[id])
                        wrong.Add(id);
                }
                catch (Exception e)
                {
                    errors.Add(e);
                }
            });

            Assert.That(errors, Is.Empty, $"round {round}");
            Assert.That(wrong, Is.Empty, $"round {round}");
            Assert.That(energy.Cycles, Is.Empty, $"round {round}: no false cycles");
        }
    }

    IEnumerable<Entity> OwnedColonies()
        => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Where(c => c.FactionOwnerID == _player.Id);

    int _designs;

    /// <summary>A component design from a basemod template at its default properties (as CrewFormulaTests builds one).</summary>
    ComponentDesign Design(string templateId)
    {
        Info.Data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-appraisal-" + (++_designs),
            Name = templateId,
            TemplateId = templateId,
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_player, Info.Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }
}
