using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Discord #game-feedback "Farms don't work or respect stock rules": farms grow food on their own, so a farm line offers
/// no food job and refuses one, and the Industry window shows the farm as a passive row that can be paused.
/// </summary>
[TestFixture]
public class PassiveFarmWidgetTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(_game, store.Systems["system-sol"]);

        _player = FactionFactory.CreateBasicFaction(_game, "United Earth Corp", "UEC", 0);
        _player.FactionOwnerID = _player.Id;
        var sol = _game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = _player.Id;
        _earth = ColonyFactory.CreateFromBlueprint(_game, _player, species, sol,
            NameLookup.GetFirstEntityWithName(sol, "Earth"), store.Colonies["colony-earth"]);
        ColonyNeeds.Ensure(_earth);
    }

    CommandResult Send(GameCommand command) => new CommandTranslator(_game).Translate(_player, _earth, command);

    ProductionLineView FarmLine()
        => new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<IndustryView>()!.ProductionLines.First(l => l.Farm != null);

    ICargoable Good(string id) => (_player.TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data.CargoGoods.GetAny(id)!;

    void SetStock(string id, long units)
    {
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var good = Good(id);
        long have = storage.GetUnitsStored(good, false);
        if (have > units) storage.RemoveCargoByUnit(good, have - units);
        else if (units > have) storage.AddCargoByUnit(good, units - have);
    }

    /// <summary>What the colony's farm facilities draw from the grid, kW.</summary>
    double FarmDraw_kW()
    {
        var farmLines = _earth.Blob<Pulsar4X.Industry.IndustryAbilityDB>().ProductionLines
            .Where(l => l.Value.IndustryTypeRates.ContainsKey(ColonyNeeds.AgricultureId)).Select(l => l.Key).ToHashSet();
        var instances = _earth.Blob<ComponentInstancesDB>();
        var designs = instances.DesignsAndComponentCount
            .Where(d => instances.GetComponentsBySpecificDesign(d.Key.UniqueID).Any(c => farmLines.Contains(c.UniqueID)))
            .Select(d => d.Key.UniqueID).ToHashSet();
        Assert.That(designs, Is.Not.Empty);
        return _earth.Blob<ColonyPowerDB>().Consumers.Where(c => designs.Contains(c.DesignId)).Sum(c => c.Draw_kW);
    }

    [Test]
    public void AFarmLine_OffersNoFoodJob_AndRefusesOne()
    {
        var line = FarmLine();
        Assert.That(line.Farm!.FoodId, Is.EqualTo("food"));
        Assert.That(line.Constructibles.Select(c => c.DesignId), Has.None.EqualTo("food"));
        Assert.That(line.Farm.MaxPerDay, Is.GreaterThan(0));

        var result = Send(new QueueIndustryJobCommand(_earth.Id, line.Id, "food", 1, false, false));
        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Does.Contain("Farms grow food on their own").And.Contain("Make"));
        Assert.That(_earth.Blob<Pulsar4X.Industry.IndustryAbilityDB>().ProductionLines[line.Id].Jobs, Is.Empty);
    }

    [Test]
    public void PausedFarms_GrowNothing_TakeNoWaterOrPower_AndGrowAgainOnResume()
    {
        SetStock("food", 0);
        SetStock("water", 1_000_000);
        string lineId = FarmLine().Id;

        Assert.That(Send(new SetFarmsPausedCommand(_earth.Id, true)).Accepted);
        var paused = FarmLine().Farm!;
        Assert.That(paused.Paused);
        Assert.That(paused.Status, Is.EqualTo(PassiveFarmStatus.Paused));
        Assert.That(paused.CurrentPerDay, Is.EqualTo(0));
        Assert.That(ColonyNeeds.FarmWaterPerDay(_earth), Is.EqualTo(0));
        Assert.That(ColonyNeeds.FarmDays(_earth, 1), Is.EqualTo(0));
        Assert.That(ColonyNeeds.Stock(_earth, "food"), Is.EqualTo(0));
        Assert.That(ColonyNeeds.Stock(_earth, "water"), Is.EqualTo(1_000_000));
        Assert.That(FarmDraw_kW(), Is.EqualTo(0));

        Assert.That(Send(new SetFarmsPausedCommand(_earth.Id, false)).Accepted);
        var growing = FarmLine().Farm!;
        Assert.That(growing.Paused, Is.False);
        Assert.That(growing.CurrentPerDay, Is.GreaterThan(0));
        Assert.That(ColonyNeeds.FarmWaterPerDay(_earth), Is.GreaterThan(0));
        long grown = ColonyNeeds.FarmDays(_earth, 1);
        Assert.That(grown, Is.GreaterThan(0));
        Assert.That(ColonyNeeds.Stock(_earth, "food"), Is.EqualTo(grown));
        Assert.That(ColonyNeeds.Stock(_earth, "water"), Is.EqualTo(1_000_000 - grown));
        Assert.That(FarmDraw_kW(), Is.GreaterThan(0));

        // Paused farms still clear a stray food job, as a save from before the refusal may hold one.
        Assert.That(Send(new SetFarmsPausedCommand(_earth.Id, true)).Accepted);
        var line = _earth.Blob<Pulsar4X.Industry.IndustryAbilityDB>().ProductionLines[lineId];
        var job = new Pulsar4X.Industry.IndustryJob(_player.Blob<FactionInfoDB>(), "food");
        job.InitialiseJob(1, false);
        line.Jobs.Add(job);
        ColonyNeeds.FarmDays(_earth, 1);
        Assert.That(line.Jobs, Is.Empty);
    }

    [Test]
    public void TheFarmStatus_IsAtCap_WhenTheStockIsFull_AndWaitsOnWater_WithNone()
    {
        SetStock("water", 1_000_000);
        SetStock("food", ColonyNeeds.FoodCap(_earth));
        var full = FarmLine().Farm!;
        Assert.That(full.Status, Is.EqualTo(PassiveFarmStatus.AtCap));
        Assert.That(full.FoodStock, Is.EqualTo(full.FoodCap));

        SetStock("food", 0);
        Assert.That(FarmLine().Farm!.Status, Is.EqualTo(PassiveFarmStatus.Growing));
        SetStock("water", 0);
        Assert.That(FarmLine().Farm!.Status, Is.EqualTo(PassiveFarmStatus.WaitingOnWater));
    }

    [Test]
    public void AColonyWithoutFarms_CannotPauseThem()
    {
        var lines = _earth.Blob<Pulsar4X.Industry.IndustryAbilityDB>().ProductionLines.Values;
        foreach (var line in lines)
            line.IndustryTypeRates.Remove(ColonyNeeds.AgricultureId);
        Assert.That(Send(new SetFarmsPausedCommand(_earth.Id, true)).Accepted, Is.False);
    }
}
