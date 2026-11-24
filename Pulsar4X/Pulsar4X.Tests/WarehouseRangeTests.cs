using System;
using System.Linq;
using GameEngine.People;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>Warp Tech Earth, for the warehouse range tests.</summary>
public abstract class WarehouseRangeFixture
{
    protected Game _game = null!;
    protected Entity _player = null!;
    protected Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _earth = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.FactionOwnerID == _player.Id && c.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName == "Earth");
    }

    protected CommandResult Send(GameCommand command) => new CommandTranslator(_game).Translate(_player, _earth, command);
}

/// <summary>The four-bound warehouse range: MarketMin &lt;= IndustryMin &lt;= IndustryMax &lt;= MarketMax.</summary>
[TestFixture]
[NonParallelizable]
public class WarehouseRangeTests : WarehouseRangeFixture
{
    StockRuleView View(string id) => new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<CargoStorageView>()!
        .StockRules.Single(r => r.CargoId == id);

    [Test]
    public void SetStockRange_EnforcesTheOrder_SkipsNulls_AndShowsAllFourBounds()
    {
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", 10, 20, 30, 40)).Accepted, Is.True);
        var iron = View("iron");
        Assert.That((iron.MarketMin, iron.IndustryMin, iron.IndustryMax, iron.MarketMax), Is.EqualTo(((long?)10, (long?)20, (long?)30, (long?)40)));
        Assert.That((iron.Min, iron.Max), Is.EqualTo(((long?)20, (long?)40)), "Min is IndustryMin, Max is MarketMax");

        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", 10, 10, 10, 10)).Accepted, Is.True, "equal bounds are fine");
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", 25, 20, null, null)).RejectionReason, Is.EqualTo("Industry min cannot be below market min."));
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", null, 20, 15, null)).RejectionReason, Is.EqualTo("Industry max cannot be below industry min."));
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", null, null, 50, 40)).RejectionReason, Is.EqualTo("Market max cannot be below industry max."));
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", 50, null, null, 40)).Accepted, Is.False, "a null between is skipped, not a gap");
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", -1, null, null, null)).Accepted, Is.False, "negative");
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "no-such-item", 1, null, null, null)).Accepted, Is.False, "unknown item");
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "water", null, null, 7, null)).Accepted, Is.True, "nulls allowed");

        // The two-bound command keeps the newer bounds, and is refused when the pair would break the order.
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", 5, 10, 30, 40)).Accepted, Is.True);
        Assert.That(Send(new SetStockRuleCommand(_earth.Id, "iron", 12, 50)).Accepted, Is.True);
        iron = View("iron");
        Assert.That((iron.MarketMin, iron.IndustryMin, iron.IndustryMax, iron.MarketMax), Is.EqualTo(((long?)5, (long?)12, (long?)30, (long?)50)));
        Assert.That(Send(new SetStockRuleCommand(_earth.Id, "iron", 3, null)).Accepted, Is.False, "IndustryMin 3 below the kept MarketMin 5");
    }

    [Test]
    public void Clear_ClearsAllFourBounds_AndOldSavesLoadWithTheNewBoundsUnset()
    {
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", 1, 2, 3, 4)).Accepted, Is.True);
        Assert.That(Send(new ClearStockRuleCommand(_earth.Id, "iron")).Accepted, Is.True);
        Assert.That(StockRules.Get(_earth, "iron"), Is.Null);

        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", 1, null, 3, null)).Accepted, Is.True);
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", null, null, null, null)).Accepted, Is.True, "all four null clears");
        Assert.That(StockRules.Get(_earth, "iron"), Is.Null);

        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", 1, null, 3, null)).Accepted, Is.True);
        Assert.That(Send(new SetStockRuleCommand(_earth.Id, "iron", null, null)).Accepted, Is.True, "the two-bound clear clears the range too");
        Assert.That(StockRules.Get(_earth, "iron"), Is.Null);

        // A rule saved before the range existed has only Min and Max.
        var old = JsonConvert.DeserializeObject<StockRule>(@"{ ""CargoId"": ""iron"", ""Min"": 5, ""Max"": 9 }")!;
        Assert.That((old.IndustryMin, old.MarketMax, old.IndustryMax, old.MarketMin), Is.EqualTo(((long?)5, (long?)9, (long?)null, (long?)null)));

        // And the new bounds survive a save.
        Assert.That(StockRules.SetRange(_earth, "iron", 1, 2, 3, 4), Is.Null);
        string json = Game.Save(_game);
        int next = EntityIDGenerator.NextId;
        var loaded = Game.Load(json);
        EntityIDGenerator.NextId = Math.Max(next, EntityIDGenerator.NextId);
        var earth = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Single(c => c.Id == _earth.Id);
        var rule = earth.GetDataBlob<ColonyStockRulesDB>().Rules["iron"];
        Assert.That((rule.MarketMin, rule.Min, rule.IndustryMax, rule.Max), Is.EqualTo(((long?)1, (long?)2, (long?)3, (long?)4)));
    }
}
