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
/// Market head Trade XP: 1 per successful sale, capped at 10 per head per game day.
/// Price-0 sales, cancels, passenger fares, and SellToMarket do not grant.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MarketHeadXpTests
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
    public void GrantForSale_SeatedHead_GetsOneTradeXp()
    {
        var w = World.Build();
        var now = w.Seller.StarSysDateTime;
        Assert.That(MarketSeat.GrantForSale(w.Seller, now, 10m), Is.EqualTo(1));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(1));
        Assert.That(w.HeadDb.Experience, Is.EqualTo(1));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Industry), Is.EqualTo(0));
    }

    [Test]
    public void GrantForSale_NoHead_IsANoOp()
    {
        var w = World.Build(seatHead: false);
        Assert.That(MarketSeat.GrantForSale(w.Seller, w.Seller.StarSysDateTime, 10m), Is.EqualTo(0));
    }

    [Test]
    public void GrantForSale_PriceZero_GrantsNothing()
    {
        var w = World.Build();
        Assert.That(MarketSeat.GrantForSale(w.Seller, w.Seller.StarSysDateTime, 0m), Is.EqualTo(0));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(0));
    }

    [Test]
    public void GrantForSale_DailyCap_IsTenPerHead_AndResetsNextDay()
    {
        var w = World.Build();
        var day1 = w.Seller.StarSysDateTime;
        int granted = 0;
        for (int i = 0; i < 15; i++)
            granted += MarketSeat.GrantForSale(w.Seller, day1.AddHours(i), 5m);
        Assert.That(granted, Is.EqualTo(MarketSeat.SaleXpDailyCap));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(10));

        Assert.That(MarketSeat.GrantForSale(w.Seller, day1.AddDays(1), 5m), Is.EqualTo(1));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(11));
    }

    [Test]
    public void BuyFromMarket_GrantsTheMarketsHead_NotTheShip()
    {
        var w = World.Build(sameFaction: false);
        w.ListSell(30, 10m);
        w.FundBuyer(1000m);
        w.StockSeller("iron", 40);

        var action = w.RunExchange(MarketSide.BuyFromMarket, 4);

        Assert.That(action.PollFinished(), Is.True);
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.Details);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(1));
        Assert.That(w.Ship.HasDataBlob<CommanderDB>(), Is.False);
    }

    [Test]
    public void BuyFromMarket_PriceZero_GrantsNothing()
    {
        var w = World.Build(sameFaction: false);
        w.ListSell(30, 0m);
        w.FundBuyer(1000m);
        w.StockSeller("iron", 40);

        var action = w.RunExchange(MarketSide.BuyFromMarket, 4);
        Assert.That(action.PollFinished(), Is.True);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(0));
    }

    [Test]
    public void SellToMarket_DoesNotGrantTheOfficeHead()
    {
        var w = World.Build(sameFaction: false);
        w.ListBuy(10, 12m);
        w.FundSeller(500m);
        w.StockShip("iron", 15);

        var action = w.RunExchange(MarketSide.SellToMarket, 6);
        Assert.That(action.PollFinished(), Is.True);
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.Details);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(0));
    }

    [Test]
    public void SameBodySale_GrantsTheSellersHead()
    {
        var w = World.Build(sameFaction: false, sameBody: true);
        w.ListSell(20, 8m);
        w.FundBuyer(1000m);
        w.StockSeller("iron", 40);

        Assert.That(ShipmentBook.TrySealMarket(w.Buyer, w.Seller, false,
            new List<(ICargoable, long)> { (w.Iron, 5) }, 0m, out _, out var reason), Is.True, reason);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(1));
    }

    [Test]
    public void SameBodySale_PriceZero_GrantsNothing()
    {
        var w = World.Build(sameFaction: false, sameBody: true);
        w.ListSell(20, 0m);
        w.FundBuyer(1000m);
        w.StockSeller("iron", 40);

        Assert.That(ShipmentBook.TrySealMarket(w.Buyer, w.Seller, false,
            new List<(ICargoable, long)> { (w.Iron, 5) }, 0m, out _, out var reason), Is.True, reason);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(0));
    }

    [Test]
    public void OffBodySeal_GrantsTheSellersHead()
    {
        var w = World.Build(sameFaction: false, sameBody: false);
        w.ListSell(20, 8m);
        w.FundBuyer(1000m);
        w.StockSeller("iron", 40);

        Assert.That(ShipmentBook.TrySealMarket(w.Buyer, w.Seller, false,
            new List<(ICargoable, long)> { (w.Iron, 5) }, 0m, out var made, out var reason), Is.True, reason);
        Assert.That(made, Is.Not.Empty);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(1));
    }

    [Test]
    public void Cancel_DoesNotGrantXp()
    {
        var w = World.Build(sameFaction: false, sameBody: false);
        w.ListSell(20, 8m);
        w.FundBuyer(1000m);
        w.StockSeller("iron", 40);

        Assert.That(ShipmentBook.TrySealMarket(w.Buyer, w.Seller, false,
            new List<(ICargoable, long)> { (w.Iron, 5) }, 0m, out var made, out var reason), Is.True, reason);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(1), "XP is granted when the seller is paid at seal");

        // Cancelling does not grant again (and does not go through the sale hook).
        Assert.That(ShipmentBook.TryCancel(w.Buyer, made[0].UniqueID, out var cancelReason), Is.True, cancelReason);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(1));
    }

    sealed class World
    {
        public Entity SellerFaction = null!;
        public Entity BuyerFaction = null!;
        public Entity Seller = null!;
        public Entity Buyer = null!;
        public Entity Ship = null!;
        public Entity Head = null!;
        public CommanderDB HeadDb = null!;
        public ICargoable Iron = null!;
        public FactionInfoDB SellerInfo = null!;
        public FactionInfoDB BuyerInfo = null!;

        public static World Build(bool sameFaction = true, bool sameBody = true, bool seatHead = true)
        {
            var sellerFaction = FactionFactory.CreateFaction(Game, "Sell-" + Guid.NewGuid().ToString("N"));
            var buyerFaction = sameFaction ? sellerFaction : FactionFactory.CreateFaction(Game, "Buy-" + Guid.NewGuid().ToString("N"));
            if (!sellerFaction.TryGetDataBlob<FactionInfoDB>(out var sellerInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            if (!buyerFaction.TryGetDataBlob<FactionInfoDB>(out var buyerInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            sellerInfo.Data.Unlock("iron");
            if (!sameFaction)
            {
                buyerInfo.Data.Unlock("iron");
                sellerInfo.Stances[buyerFaction.Id] = FactionStance.Friendly;
                buyerInfo.Stances[sellerFaction.Id] = FactionStance.Friendly;
                FactionStanceRules.SetGrant(sellerInfo, buyerFaction.Id, FactionGrants.Trade, true);
                FactionStanceRules.SetGrant(buyerInfo, sellerFaction.Id, FactionGrants.Trade, true);
            }

            var system = new StarSystem();
            system.Initialize(Game, "Xp-" + Guid.NewGuid().ToString("N"), -1);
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
            var seller = Colony(system, sellerFaction, planetA, "Seller", here, star);
            var buyer = Colony(system, buyerFaction, planetB, "Buyer",
                sameBody ? here : new Vector3(2.2e11, 0, 0), star);

            var ship = Entity.Create(buyerFaction.Id);
            system.AddEntity(ship, new List<BaseDataBlob>
            {
                new CargoStorageDB("general-storage", 10000),
                new PositionDB(here, star),
                new ActionQueueDB(),
            });

            CommanderDB? headDb = null;
            Entity? head = null;
            if (seatHead)
            {
                head = CommanderFactory.Create(system, sellerFaction.Id, new CommanderDB("Mara", 1, CommanderTypes.Civilian));
                ColonyAdminTestKit.AddHeadSeats(seller);
                Assert.That(MarketSeat.Seat(seller, head, seller.StarSysDateTime), Is.Null);
                if (!head.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
                headDb = commanderDB;
            }

            return new World
            {
                SellerFaction = sellerFaction,
                BuyerFaction = buyerFaction,
                Seller = seller,
                Buyer = buyer,
                Ship = ship,
                Head = head!,
                HeadDb = headDb!,
                Iron = sellerInfo.Data.CargoGoods.GetAny("iron")!,
                SellerInfo = sellerInfo,
                BuyerInfo = buyerInfo,
            };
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

        public void ListSell(long qty, decimal ask)
        {
            Assert.That(MarketBook.SetListing(Seller, new MarketListing
            {
                CargoId = "iron",
                SellQuantity = qty,
                Ask = ask,
            }), Is.True);
        }

        public void ListBuy(long qty, decimal bid)
        {
            Assert.That(MarketBook.SetListing(Seller, new MarketListing
            {
                CargoId = "iron",
                BuyQuantity = qty,
                Bid = bid,
            }), Is.True);
        }

        public void StockSeller(string id, long units)
            => Assert.That((Seller.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).AddCargoByUnit(SellerInfo.Data.CargoGoods.GetAny(id)!, units), Is.EqualTo(units));

        public void StockShip(string id, long units)
        {
            var good = BuyerInfo.Data.CargoGoods.GetAny(id)!;
            if (!Ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Assert.That(shipCargoStorageDB.AddCargoByUnit(good, units), Is.EqualTo(units));
        }

        public void FundBuyer(decimal amount)
            => BuyerInfo.Money.AddIncome(Buyer.StarSysDateTime, TransactionCategory.InitialInvestment, "test", amount);

        public void FundSeller(decimal amount)
            => SellerInfo.Money.AddIncome(Seller.StarSysDateTime, TransactionCategory.InitialInvestment, "test", amount);

        public MarketExchangeAction RunExchange(MarketSide side, long units)
        {
            var action = MarketExchangeAction.Create(Ship, Seller.Id, "iron", side, units);
            Assert.That(action.IsValidCommand(Game), Is.True);
            action.Execute(Seller.StarSysDateTime);
            return action;
        }
    }
}
