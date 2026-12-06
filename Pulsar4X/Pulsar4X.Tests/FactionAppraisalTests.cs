using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog 23, assets valuation (docs/plans/assets-valuation.md): bank, ships, installations/components, stockpiles
/// and tech at build cost on a real Warp Tech start; population reported and left out of the total; a damaged ship
/// keeps its value; appraising changes nothing; the faction snapshot carries the breakdown.
/// </summary>
[TestFixture]
[NonParallelizable]
public class FactionAppraisalTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        (_game, _player) = (created.game, created.faction);
        _earth = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _player.Id && c.HasDataBlob<NavalAcademyDB>());
    }

    FactionInfoDB Info => _player.GetDataBlob<FactionInfoDB>();
    FactionAppraisal.Result Appraise() => FactionAppraisal.Appraise(_game, _player.Id)!;
    double CreditsPerKWh => EnergyPricing.CreditsPerKWh(_game);

    [Test]
    public void EarthStart_HasAValueInEveryCategory_AndTotalIsTheirSum()
    {
        var a = Appraise();
        TestContext.Progress.WriteLine(
            $"Warp Tech start, player: bank {a.Bank:N2}, ships {a.Ships:N2}, installations/components {a.InstallationsAndComponents:N2}, " +
            $"stockpiles {a.Stockpiles:N2}, tech {a.Tech:N2}, total {a.Total:N2}; population {a.PopulationHeadCount:N0} (not valued); " +
            $"cr per research point {FactionAppraisal.CreditsPerResearchPoint(_game, Info):N2}, research points {FactionAppraisal.ResearchPoints(Info.Data):N0}");

        Assert.That(a.Bank, Is.EqualTo(Math.Round(Info.Money.GetCurrentFunds(), 2)));
        Assert.That(a.Ships, Is.GreaterThan(0m));
        Assert.That(a.InstallationsAndComponents, Is.GreaterThan(0m));
        Assert.That(a.Stockpiles, Is.GreaterThan(0m));
        Assert.That(a.Tech, Is.GreaterThanOrEqualTo(0m));
        Assert.That(a.Total, Is.EqualTo(a.Bank + a.Ships + a.InstallationsAndComponents + a.Stockpiles + a.Tech));
    }

    [Test]
    public void Ships_AreEachOwnedShipsDesignAtBuildCost()
    {
        var energy = EmbodiedEnergy.For(Info.Data);
        double kWh = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Where(s => s.FactionOwnerID == _player.Id)
            .Sum(s => energy.OfDesign(s.GetDataBlob<ShipInfoDB>().Design, Info));

        Assert.That(kWh, Is.GreaterThan(0));
        Assert.That(Appraise().Ships, Is.EqualTo(Math.Round((decimal)(kWh * CreditsPerKWh), 2)));
    }

    [Test]
    public void Installations_AreEveryMountedPartOnTheColoniesAtBuildCost()
    {
        var energy = EmbodiedEnergy.For(Info.Data);
        double kWh = 0;
        foreach (var colony in _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Where(c => c.FactionOwnerID == _player.Id))
            if (colony.TryGetDataBlob<ComponentInstancesDB>(out var installed))
                foreach (var instance in installed.AllComponents.Values)
                    kWh += energy.OfDesign(instance.Design, Info);

        Assert.That(kWh, Is.GreaterThan(0));
        Assert.That(Appraise().InstallationsAndComponents, Is.EqualTo(Math.Round((decimal)(kWh * CreditsPerKWh), 2)));
    }

    [Test]
    public void Stockpiles_RiseByTheBuildCostOfAddedIron()
    {
        var before = Appraise();
        var iron = Info.Data.CargoGoods.GetAny("iron")!;
        var storage = _earth.GetDataBlob<CargoStorageDB>();
        long added = storage.AddCargoByUnit(iron, 1000);
        Assume.That(added, Is.EqualTo(1000), "Earth has room for 1000 iron");

        double perUnit = EmbodiedEnergy.For(Info.Data).PerUnit("iron");
        Assert.That(perUnit, Is.GreaterThan(0));
        var after = Appraise();
        Assert.That((double)(after.Stockpiles - before.Stockpiles), Is.EqualTo(1000 * perUnit * CreditsPerKWh).Within(0.011));
        Assert.That(after.Ships, Is.EqualTo(before.Ships));
        Assert.That(after.InstallationsAndComponents, Is.EqualTo(before.InstallationsAndComponents));
    }

    [Test]
    public void Bank_IsTheLedgerBalance()
    {
        var before = Appraise();
        Info.Money.AddIncome(_earth.StarSysDateTime, TransactionCategory.Trade, "appraisal test", 1234.5m);
        var after = Appraise();
        Assert.That(after.Bank - before.Bank, Is.EqualTo(1234.5m));
        Assert.That(after.Total - before.Total, Is.EqualTo(1234.5m));
    }

    [Test]
    public void Tech_IsResearchPointsAtTheResearchLabsDailyCostAndEnergy()
    {
        // basemod Research Lab: 5 points a day, 10,000 cr a day, 1,500 kW → (10,000 + 1,500 x 24 x 1) / 5.
        double perPoint = FactionAppraisal.CreditsPerResearchPoint(_game, Info);
        Assert.That(perPoint, Is.EqualTo((10000 + 1500 * 24 * CreditsPerKWh) / 5).Within(1e-6));

        var before = Appraise();
        var tech = Info.Data.Techs.Values.OrderBy(t => t.UniqueID, StringComparer.Ordinal).First(t => t.Level < t.MaxLevel);
        int levelCost = tech.TechCostFormula();
        Info.Data.IncrementTechLevel(tech);
        var after = Appraise();

        Assert.That((double)(after.Tech - before.Tech), Is.EqualTo(levelCost * perPoint).Within(0.011));
    }

    [Test]
    public void Population_IsReportedAndNotValued()
    {
        long heads = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == _player.Id)
            .Sum(c => c.GetDataBlob<ColonyInfoDB>().Population.Values.Sum());
        var a = Appraise();

        Assert.That(heads, Is.GreaterThan(0));
        Assert.That(a.PopulationHeadCount, Is.EqualTo(heads));
        Assert.That(a.Total, Is.EqualTo(a.Bank + a.Ships + a.InstallationsAndComponents + a.Stockpiles + a.Tech));

        var earthPeople = _earth.GetDataBlob<ColonyInfoDB>().Population;
        int species = earthPeople.Keys.First();
        earthPeople[species] += 1_000_000;
        var more = Appraise();
        Assert.That(more.PopulationHeadCount, Is.EqualTo(heads + 1_000_000));
        Assert.That(more.Total, Is.EqualTo(a.Total));
    }

    [Test]
    public void DamagedShip_KeepsItsFullValue()
    {
        var before = Appraise();
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).First(s => s.FactionOwnerID == _player.Id);
        var parts = ship.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.ToList();
        Assume.That(parts, Is.Not.Empty);
        foreach (var part in parts)
            part.HealthPercent = 0.1f;

        Assert.That(Appraise().Ships, Is.EqualTo(before.Ships));
    }

    [Test]
    public void Appraising_ChangesNothing()
    {
        decimal funds = Info.Money.GetCurrentFunds();
        int rows = Info.Money.GetAllTransactions().Count;
        var levels = Info.Data.Techs.Values.ToDictionary(t => t.UniqueID, t => (t.Level, t.ResearchProgress, t.ResearchCost));
        var cargo = _earth.GetDataBlob<CargoStorageDB>().TypeStores
            .SelectMany(kv => kv.Value.CurrentStoreInUnits.Select(u => (kv.Key, u.Key, u.Value))).ToList();
        int ships = _game.Systems.Sum(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>().Count);

        var first = Appraise();
        var second = Appraise();

        Assert.That(second, Is.EqualTo(first));
        Assert.That(Info.Money.GetCurrentFunds(), Is.EqualTo(funds));
        Assert.That(Info.Money.GetAllTransactions().Count, Is.EqualTo(rows));
        Assert.That(Info.Data.Techs.Values.ToDictionary(t => t.UniqueID, t => (t.Level, t.ResearchProgress, t.ResearchCost)), Is.EqualTo(levels));
        Assert.That(_earth.GetDataBlob<CargoStorageDB>().TypeStores
            .SelectMany(kv => kv.Value.CurrentStoreInUnits.Select(u => (kv.Key, u.Key, u.Value))).ToList(), Is.EqualTo(cargo));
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
        Assert.That(view.Tech, Is.EqualTo(a.Tech));
        Assert.That(view.Total, Is.EqualTo(a.Total));
        Assert.That(view.PopulationHeadCount, Is.EqualTo(a.PopulationHeadCount));
    }

    [Test]
    public void UnknownFaction_IsNotAppraised()
    {
        Assert.That(FactionAppraisal.Appraise(_game, -12345), Is.Null);
    }
}
