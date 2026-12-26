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
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Price intel: a seated market head at Trade quality 1.25 sees same-body trade-partner Bids above
/// this office's Ask and Asks below this office's Bid. Locked without the technique.
/// </summary>
[TestFixture]
[NonParallelizable]
public class PriceIntelTests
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

    [Test]
    public void Locked_NoHead()
    {
        var w = World.Build(seatHead: false);
        w.ListOurs(ask: 10m, bid: 8m);
        w.ListTheirs(bid: 15m, ask: 5m);
        var view = PriceIntel.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.False);
        Assert.That(view.Goods, Is.Empty);
        Assert.That(view.Reason, Is.EqualTo(PriceIntel.LockedNoHead));
    }

    [Test]
    public void Locked_BelowUnlockThreshold()
    {
        var w = World.Build(tradePoints: 24);
        Assert.That(CommanderTechniques.PriceIntel.Known(w.HeadDb), Is.False);
        Assert.That(CommanderSkills.Quality(w.HeadDb, SkillDomain.Trade),
            Is.LessThan(CommanderTechniques.PriceIntelTradeQuality));
        w.ListOurs(ask: 10m, bid: 8m);
        w.ListTheirs(bid: 15m, ask: 5m);
        var view = PriceIntel.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.False);
        Assert.That(view.Goods, Is.Empty);
        Assert.That(view.Reason, Is.EqualTo(PriceIntel.LockedTechnique));
    }

    [Test]
    public void UnlockThreshold_25Points_KnowsPriceIntel()
    {
        var w = World.Build(tradePoints: 25);
        Assert.That(CommanderTechniques.PriceIntel.Known(w.HeadDb), Is.True);
        Assert.That(CommanderSkills.Quality(w.HeadDb, SkillDomain.Trade),
            Is.EqualTo(CommanderTechniques.PriceIntelTradeQuality));
        Assert.That(CommanderTechniques.KnowsPriceIntel(w.Ours), Is.True);
    }

    [Test]
    public void Unlocked_NoBeatingQuotes_ReturnsEmpty()
    {
        var w = World.Build(tradePoints: 25);
        w.ListOurs(ask: 10m, bid: 8m);
        w.ListTheirs(bid: 10m, ask: 8m); // equal, not strictly better
        var view = PriceIntel.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.True);
        Assert.That(view.Goods, Is.Empty);
        Assert.That(view.Reason, Is.Null);
    }

    [Test]
    public void Contents_HigherBidAndLowerAsk_WithPriceAndSpread()
    {
        var w = World.Build(tradePoints: 25);
        w.ListOurs(ask: 10m, bid: 8m);
        w.ListTheirs(bid: 15m, ask: 5m, buyQty: 4, sellQty: 20);
        var view = PriceIntel.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.True);
        Assert.That(view.Goods, Has.Count.EqualTo(1));
        var iron = view.Goods[0];
        Assert.That(iron.CargoId, Is.EqualTo("iron"));
        Assert.That(iron.Name, Is.EqualTo("Iron"));
        Assert.That(iron.OurAsk, Is.EqualTo(10m));
        Assert.That(iron.OurBid, Is.EqualTo(8m));
        Assert.That(iron.HigherBids, Has.Count.EqualTo(1));
        Assert.That(iron.HigherBids[0].ColonyId, Is.EqualTo(w.Theirs.Id));
        Assert.That(iron.HigherBids[0].Price, Is.EqualTo(15m));
        Assert.That(iron.HigherBids[0].Quantity, Is.EqualTo(4));
        Assert.That(iron.HigherBids[0].Spread, Is.EqualTo(5m));
        Assert.That(iron.LowerAsks, Has.Count.EqualTo(1));
        Assert.That(iron.LowerAsks[0].ColonyId, Is.EqualTo(w.Theirs.Id));
        Assert.That(iron.LowerAsks[0].Price, Is.EqualTo(5m));
        Assert.That(iron.LowerAsks[0].Quantity, Is.EqualTo(20));
        Assert.That(iron.LowerAsks[0].Spread, Is.EqualTo(3m));
    }

    [Test]
    public void SameBodyFilter_PartnerOnAnotherBody_IsExcluded()
    {
        var w = World.Build(tradePoints: 25, sameBody: false);
        w.ListOurs(ask: 10m, bid: 8m);
        w.ListTheirs(bid: 15m, ask: 5m);
        var view = PriceIntel.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.True);
        Assert.That(view.Goods, Is.Empty, "a trade partner on another body is out of scope");
    }

    [Test]
    public void PartnerFilter_SameBodyWithoutTradeGrant_IsExcluded()
    {
        var w = World.Build(tradePoints: 25, grantTrade: false);
        w.ListOurs(ask: 10m, bid: 8m);
        w.ListTheirs(bid: 15m, ask: 5m);
        var view = PriceIntel.For(Game, w.Ours);
        Assert.That(view.Unlocked, Is.True);
        Assert.That(view.Goods, Is.Empty, "a same-body office that cannot trade is not a partner");
    }

    sealed class World
    {
        public Entity Ours = null!;
        public Entity Theirs = null!;
        public CommanderDB HeadDb = null!;

        public static World Build(
            bool seatHead = true,
            int tradePoints = 0,
            bool sameBody = true,
            bool grantTrade = true)
        {
            var ourFaction = FactionFactory.CreateFaction(Game, "IntelUs-" + Guid.NewGuid().ToString("N"));
            var theirFaction = FactionFactory.CreateFaction(Game, "IntelThem-" + Guid.NewGuid().ToString("N"));
            if (!ourFaction.TryGetDataBlob<FactionInfoDB>(out var ourInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            if (!theirFaction.TryGetDataBlob<FactionInfoDB>(out var theirInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            ourInfo.Data.Unlock("iron");
            theirInfo.Data.Unlock("iron");
            if (grantTrade)
            {
                ourInfo.Stances[theirFaction.Id] = FactionStance.Friendly;
                theirInfo.Stances[ourFaction.Id] = FactionStance.Friendly;
                FactionStanceRules.SetGrant(ourInfo, theirFaction.Id, FactionGrants.Trade, true);
                FactionStanceRules.SetGrant(theirInfo, ourFaction.Id, FactionGrants.Trade, true);
            }

            var system = new StarSystem();
            system.Initialize(Game, "Intel-" + Guid.NewGuid().ToString("N"), -1);
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            var star = Entity.Create();
            system.AddEntity(star, new List<BaseDataBlob>
            {
                new NameDB("Star"),
                new PositionDB(0, 0, 0),
                MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });
            var planetA = Body(system, star, new Vector3(1.496e11, 0, 0), "A");
            var planetB = sameBody ? planetA : Body(system, star, new Vector3(2.2e11, 0, 0), "B");
            var here = new Vector3(1.496e11, 0, 0);
            var ours = Colony(system, ourFaction, planetA, "Our Office", here, star);
            var theirs = Colony(system, theirFaction, planetB, "Their Office",
                sameBody ? here : new Vector3(2.2e11, 0, 0), star);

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

        static Entity Body(StarSystem system, Entity star, Vector3 pos, string name)
        {
            var planet = Entity.Create();
            system.AddEntity(planet, new List<BaseDataBlob>
            {
                new NameDB(name),
                new PositionDB(pos, star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
                new SystemBodyInfoDB { LengthOfDay = TimeSpan.Zero, BodyType = BodyType.Terrestrial },
            });
            return planet;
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

        public void ListOurs(decimal ask, decimal bid)
        {
            Assert.That(MarketBook.SetListing(Ours, new MarketListing
            {
                CargoId = "iron",
                SellQuantity = 10,
                Ask = ask,
                BuyQuantity = 10,
                Bid = bid,
            }), Is.True);
        }

        public void ListTheirs(decimal bid, decimal ask, long buyQty = 10, long sellQty = 10)
        {
            Assert.That(MarketBook.SetListing(Theirs, new MarketListing
            {
                CargoId = "iron",
                SellQuantity = sellQty,
                Ask = ask,
                BuyQuantity = buyQty,
                Bid = bid,
            }), Is.True);
        }
    }
}
