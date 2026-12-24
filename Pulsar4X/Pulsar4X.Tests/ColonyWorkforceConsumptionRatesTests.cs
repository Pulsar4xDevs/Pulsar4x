using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>Workforce tab Consumption table: per-person rates on ColonyNeedsView and the Rate column text.</summary>
[TestFixture]
public class ColonyWorkforceConsumptionRatesTests
{
    static (Game game, Entity player) Start()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        result!.Value.game.Settings.EnforceSingleThread = true;
        return (result.Value.game, result.Value.faction);
    }

    static ColonyNeedsView View(Game game, Entity player, string name)
    {
        var colony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.FactionOwnerID == player.Id && (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);
        var view = new GameProjector(game).ProjectEntity(colony, player.Id).GetView<ColonyNeedsView>();
        Assert.That(view, Is.Not.Null);
        return view!;
    }

    [Test]
    public void NeedsView_ProjectsRates_EarthAndMarsBothDrawingFromStock()
    {
        var (game, player) = Start();
        var mars = View(game, player, "Mars HQ");
        var earth = View(game, player, "Earth HQ");

        // Since 2026-12-23 Earth eats and drinks from stock like Mars.
        Assert.That(mars.FoodPerDay, Is.GreaterThan(0));
        Assert.That(earth.FoodPerDay, Is.GreaterThan(0));
        Assert.That(earth.WaterPerDay, Is.GreaterThan(0));
        Assert.That(earth.WaterPerPersonToday, Is.EqualTo(ColonyNeeds.WaterPerPersonPerDay), "comfort until the first day runs");

        // The rates are the same on both worlds.
        foreach (var view in new[] { mars, earth })
        {
            Assert.That(view.FoodPerPersonPerDay, Is.EqualTo(ColonyNeeds.FoodPerPersonPerDay));
            Assert.That(view.WaterPerPersonPerDay, Is.EqualTo(ColonyNeeds.WaterPerPersonPerDay));
            Assert.That(view.ConsumerGoodsPer1000PerMonth, Is.EqualTo(ColonyNeeds.ConsumerPer1000PerMonth));
            Assert.That(view.MedicalPer1000PerMonth, Is.EqualTo(ColonyNeeds.MedicalPer1000PerMonth));
            Assert.That(view.LuxuryPer1000PerMonth, Is.EqualTo(ColonyNeeds.LuxuryPer1000PerMonth));
            Assert.That(view.SpicePer1000PerMonth, Is.EqualTo(Spice.WantPer1000(game)));
        }
    }

    [Test]
    public void RateText_PerPersonDailyAndPer1000Monthly()
    {
        Assert.That(ColonyWorkforceDisplay.FormatPerPersonPerDay(0.5), Is.EqualTo("0.5 kg per person a day"));
        Assert.That(ColonyWorkforceDisplay.FormatPer1000PerMonth(2), Is.EqualTo("2 kg per 1,000 people a month"));

        var needs = new ColonyNeedsView
        {
            FoodPerDay = 500, WaterPerDay = 1000,
            FoodPerPersonPerDay = 0.5, WaterPerPersonPerDay = 10,
            ConsumerGoodsPer1000PerMonth = 2, MedicalPer1000PerMonth = 1, LuxuryPer1000PerMonth = 0.5,
            SpiceKnown = true, SpicePer1000PerMonth = 0.25,
        };
        var rates = ColonyWorkforceDisplay.Goods(needs).Select(ColonyWorkforceDisplay.RateText).ToArray();
        Assert.That(rates, Is.EqualTo(new[]
        {
            "0.5 kg per person a day",
            "10 kg per person a day",
            "2 kg per 1,000 people a month",
            "1 kg per 1,000 people a month",
            "0.5 kg per 1,000 people a month",
            "0.25 kg per 1,000 people a month",
        }));
    }

    [Test]
    public void WaterPerPersonText_NamesTheTier()
    {
        Assert.That(ColonyWorkforceDisplay.WaterPerPersonText(0.5), Is.EqualTo("Water per person: 0.5 kg a day (dying of thirst)"));
        Assert.That(ColonyWorkforceDisplay.WaterPerPersonText(3), Is.EqualTo("Water per person: 3 kg a day (short)"));
        Assert.That(ColonyWorkforceDisplay.WaterPerPersonText(6), Is.EqualTo("Water per person: 6 kg a day (rationed)"));
        Assert.That(ColonyWorkforceDisplay.WaterPerPersonText(10), Is.EqualTo("Water per person: 10 kg a day (comfortable)"));
        Assert.That(ColonyWorkforceDisplay.WaterPerPersonText(42), Is.EqualTo("Water per person: 42 kg a day (plenty)"));
    }
}
