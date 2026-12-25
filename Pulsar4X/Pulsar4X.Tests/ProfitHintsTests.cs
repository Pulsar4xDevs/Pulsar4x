using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Profit hints: a seated market head at Trade quality 1.25 ranks goods the colony can make now by expected profit
/// (same-body buyer Bid against recipe cost at market prices). Locked without the technique.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ProfitHintsTests
{
    static readonly Game Game = InitializeGame();

    static Game InitializeGame()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 8, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        return game;
    }

    [SetUp]
    public void QuietSystems()
    {
        foreach (var sys in Game.Systems)
            sys.SetActivityStateInternal(SystemActivityState.Stasis);
    }

    // ---- gating ----

    [Test]
    public void Locked_NoHead()
    {
        var w = World.Build(seatHead: false);
        w.Bid("plastic", 1000m, 10);
        var view = ProfitHints.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.False);
        Assert.That(view.Hints, Is.Empty);
        Assert.That(view.Reason, Is.EqualTo(ProfitHints.LockedNoHead));
    }

    [Test]
    public void Locked_BelowUnlockThreshold()
    {
        var w = World.Build(tradePoints: 24);
        Assert.That(CommanderTechniques.ProfitHints.Known(w.HeadDb), Is.False);
        w.Bid("plastic", 1000m, 10);
        var view = ProfitHints.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.False);
        Assert.That(view.Hints, Is.Empty);
        Assert.That(view.Reason, Is.EqualTo(ProfitHints.LockedTechnique));
    }

    [Test]
    public void UnlockThreshold_25Points_KnowsProfitHints()
    {
        var w = World.Build(tradePoints: 25);
        Assert.That(CommanderSkills.Quality(w.HeadDb, SkillDomain.Trade),
            Is.EqualTo(CommanderTechniques.ProfitHintsTradeQuality));
        Assert.That(CommanderTechniques.KnowsProfitHints(w.Ours), Is.True);
        Assert.That(CommanderTechniques.All, Does.Contain(CommanderTechniques.ProfitHints));
    }

    // ---- engine contents ----

    [Test]
    public void Producible_Profitable_IsListed_WithMarginDemandAndBuyer()
    {
        var w = World.Build(tradePoints: 25);
        decimal cost = UnitCost(w, "plastic");
        w.Bid("plastic", cost + 3m, 40);
        var view = ProfitHints.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.True);
        var hint = view.Hints.Single(h => h.CargoId == "plastic");
        Assert.That(hint.UnitCost, Is.EqualTo(cost));
        Assert.That(hint.SellPrice, Is.EqualTo(cost + 3m));
        Assert.That(hint.Margin, Is.EqualTo(3m));
        Assert.That(hint.Demand, Is.EqualTo(40));
        Assert.That(hint.EstimatedProfit, Is.EqualTo(120m));
        Assert.That(hint.EstimatedRevenue, Is.EqualTo((cost + 3m) * 40));
        Assert.That(hint.Buyer, Is.EqualTo("Their Office"));
    }

    [Test]
    public void HigherExpectedProfit_RanksFirst()
    {
        var w = World.Build(tradePoints: 25);
        w.Bid("plastic", UnitCost(w, "plastic") + 1m, 1000);          // profit 1000
        w.Bid("stainless-steel", UnitCost(w, "stainless-steel") + 50m, 2); // profit 100, bigger margin
        var view = ProfitHints.For(Game, w.Ours);
        Assert.That(view.Hints.Select(h => h.CargoId), Is.EqualTo(new[] { "plastic", "stainless-steel" }));
    }

    [Test]
    public void Unproducible_IsExcluded()
    {
        var w = World.Build(tradePoints: 25, withLine: false);
        w.Bid("plastic", UnitCost(w, "plastic") + 100m, 10);
        var view = ProfitHints.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.True);
        Assert.That(view.Hints, Is.Empty, "no production line can make it");
    }

    [Test]
    public void Unprofitable_IsExcluded()
    {
        var w = World.Build(tradePoints: 25);
        decimal cost = UnitCost(w, "plastic");
        w.Bid("plastic", cost, 10);
        var view = ProfitHints.For(Game, w.Ours);
        Assert.That(view.Hints.Select(h => h.CargoId), Does.Not.Contain("plastic"));
    }

    [Test]
    public void NoPartnerBid_FallsBackToOurAsk_DemandUnknown()
    {
        var w = World.Build(tradePoints: 25);
        decimal cost = UnitCost(w, "plastic");
        Assert.That(MarketBook.SetListing(w.Ours, new MarketListing { CargoId = "plastic", Ask = cost + 2m, SellQuantity = 5 }), Is.True);
        var view = ProfitHints.For(Game, w.Ours);
        var hint = view.Hints.Single(h => h.CargoId == "plastic");
        Assert.That(hint.Buyer, Is.EqualTo("our ask"));
        Assert.That(hint.Demand, Is.Null);
        Assert.That(hint.EstimatedProfit, Is.Null);
        Assert.That(hint.Margin, Is.EqualTo(2m));
    }

    // ---- pure ranking ----

    static ProfitCandidate C(string id, decimal? price, decimal? cost, long? demand = null, bool producible = true, string? note = null)
        => new(id, id.ToUpperInvariant(), price, cost, demand, "B", producible, note);

    [Test]
    public void Rank_UsesMarginTimesDemand_ElseMargin()
    {
        var view = ProfitHints.Rank(1, new[]
        {
            C("a", 20m, 10m, demand: 1),     // 10
            C("b", 12m, 10m, demand: 100),   // 200
            C("c", 60m, 10m),                // 50, demand unknown
        });
        Assert.That(view.Hints.Select(h => h.CargoId), Is.EqualTo(new[] { "b", "c", "a" }));
        var b = view.Hints[0];
        Assert.That(b.Margin, Is.EqualTo(2m));
        Assert.That(b.MarginPercent, Is.EqualTo(20m));
        Assert.That(b.EstimatedRevenue, Is.EqualTo(1200m));
        Assert.That(b.EstimatedProfit, Is.EqualTo(200m));
        Assert.That(view.Hints[1].EstimatedProfit, Is.Null);
    }

    [Test]
    public void Rank_ExcludesUnproducible_Unprofitable_AndUnpriced()
    {
        var view = ProfitHints.Rank(1, new[]
        {
            C("ok", 15m, 10m, 1),
            C("cannot", 99m, 1m, 1, producible: false),
            C("loss", 9m, 10m, 1),
            C("even", 10m, 10m, 1),
            C("nobuyer", null, 1m),
        });
        Assert.That(view.Hints.Select(h => h.CargoId), Is.EqualTo(new[] { "ok" }));
        Assert.That(view.Skipped, Is.Empty);
    }

    [Test]
    public void Rank_MissingCost_IsSkippedAndNamed()
    {
        var view = ProfitHints.Rank(1, new[]
        {
            C("gear", 15m, null, 1, note: "recipe cycle"),
            C("widget", 15m, null, 1, note: "missing prices"),
            C("ok", 15m, 10m, 1),
        });
        Assert.That(view.Hints.Select(h => h.CargoId), Is.EqualTo(new[] { "ok" }));
        Assert.That(view.Skipped, Is.EqualTo(new[] { "GEAR (recipe cycle)", "WIDGET (missing prices)" }));
    }

    [Test]
    public void Rank_KeepsTopN_AndZeroCostHasNoPercent()
    {
        var many = Enumerable.Range(1, 8).Select(i => C("g" + i, 10m + i, 0m, 1)).ToList();
        var view = ProfitHints.Rank(1, many);
        Assert.That(view.Hints, Has.Count.EqualTo(ProfitHints.DefaultTop));
        Assert.That(view.Hints[0].CargoId, Is.EqualTo("g8"));
        Assert.That(view.Hints[0].MarginPercent, Is.Null);
    }

    static decimal UnitCost(World w, string id)
    {
        var appraisal = MarketAppraisal.Appraise(Game, w.Ours, id, 1);
        Assert.That(appraisal.UnitCost, Is.Not.Null, id + " must be costed: " + appraisal.Reason);
        Assert.That(appraisal.MissingPrices, Is.Empty);
        return appraisal.UnitCost!.Value;
    }

    sealed class World
    {
        public Entity Ours = null!;
        public Entity Theirs = null!;
        public CommanderDB HeadDb = null!;

        public static World Build(bool seatHead = true, int tradePoints = 0, bool withLine = true)
        {
            var ourFaction = FactionFactory.CreateFaction(Game, "HintUs-" + Guid.NewGuid().ToString("N"));
            var theirFaction = FactionFactory.CreateFaction(Game, "HintThem-" + Guid.NewGuid().ToString("N"));
            if (!ourFaction.TryGetDataBlob<FactionInfoDB>(out var ourInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            if (!theirFaction.TryGetDataBlob<FactionInfoDB>(out var theirInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            foreach (var id in new[] { "plastic", "stainless-steel", "iron", "chromium", "hydrocarbons" })
            {
                ourInfo.Data.Unlock(id);
                theirInfo.Data.Unlock(id);
            }
            string industryType = "";
            foreach (var id in new[] { "plastic", "stainless-steel" })
            {
                var design = (IConstructableDesign)ourInfo.Data.CargoGoods[id];
                ourInfo.IndustryDesigns[id] = design;
                industryType = design.IndustryTypeID;
            }
            ourInfo.Stances[theirFaction.Id] = FactionStance.Friendly;
            theirInfo.Stances[ourFaction.Id] = FactionStance.Friendly;
            FactionStanceRules.SetGrant(ourInfo, theirFaction.Id, FactionGrants.Trade, true);
            FactionStanceRules.SetGrant(theirInfo, ourFaction.Id, FactionGrants.Trade, true);

            var system = new StarSystem();
            system.Initialize(Game, "Hints-" + Guid.NewGuid().ToString("N"), -1);
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            var star = Entity.Create();
            system.AddEntity(star, new List<BaseDataBlob>
            {
                new NameDB("Star"),
                new PositionDB(0, 0, 0),
                MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });
            var here = new Vector3(1.496e11, 0, 0);
            var planet = Entity.Create();
            system.AddEntity(planet, new List<BaseDataBlob>
            {
                new NameDB("A"),
                new PositionDB(here, star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
                new SystemBodyInfoDB { LengthOfDay = TimeSpan.Zero, BodyType = BodyType.Terrestrial },
            });
            var ours = Colony(system, ourFaction, planet, "Our Office", here, star);
            var theirs = Colony(system, theirFaction, planet, "Their Office", here, star);

            var rates = new Dictionary<string, int>();
            if (withLine)
                rates[industryType] = 100;
            ours.SetDataBlob(new IndustryAbilityDB("line", new IndustryAbilityDB.ProductionLine
            {
                Name = "Refinery",
                IndustryTypeRates = rates,
            }));

            CommanderDB? headDb = null;
            if (seatHead)
            {
                var head = CommanderFactory.Create(system, ourFaction.Id, new CommanderDB("Mara", 1, CommanderTypes.Civilian));
                ColonyAdminTestKit.AddHeadSeats(ours);
                Assert.That(MarketSeat.Seat(ours, head, ours.StarSysDateTime), Is.Null);
                if (!head.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
                headDb = commanderDB;
                if (tradePoints > 0)
                    CommanderSkills.Grant(headDb, SkillDomain.Trade, tradePoints);
            }

            return new World { Ours = ours, Theirs = theirs, HeadDb = headDb! };
        }

        static Entity Colony(StarSystem system, Entity faction, Entity planet, string name, Vector3 pos, Entity star)
        {
            var colony = Entity.Create(faction.Id);
            system.AddEntity(colony, new List<BaseDataBlob>
            {
                new NameDB(name),
                new ColonyInfoDB { PlanetEntity = planet },
                new CargoStorageDB("general-storage", 1e8),
                new LogiBaseDB { Capacity = 8 },
                new PositionDB(pos, star),
                new ActionQueueDB(),
            });
            return colony;
        }

        public void Bid(string cargoId, decimal bid, long buyQty)
        {
            Assert.That(MarketBook.SetListing(Theirs, new MarketListing
            {
                CargoId = cargoId,
                BuyQuantity = buyQty,
                Bid = bid,
            }), Is.True);
        }
    }
}
