using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Drop-pod ship orders 1219: Move goods and Load at colony in range can pack the goods in drop pods at the source colony (the
/// "Pack in drop pods" box), and a haul captain packs them on each trip whose destination cannot take unpacked cargo from the ship.
/// Packed goods are dropped onto a colony with no Spaceport and unpack into its stores.
/// <para>The scene: two colonies on Mars, Port (a Spaceport, the iron) and Bare (none), and a freighter 300 km up with Standard
/// shuttles, which cannot land on Mars.</para>
/// </summary>
[TestFixture]
public class DropPodShipOrdersTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _port = null!;
    Entity _bare = null!;
    Entity _ship = null!;
    ICargoable _iron = null!;
    long _perPack;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        _faction = FactionFactory.CreateBasicFaction(_game, "Pods", "POD", 0);
        _faction.FactionOwnerID = _faction.Id;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock("iron");
        _iron = data.CargoGoods.GetAny("iron")!;
        _perPack = new PackedCargo(_iron!).UnitsPerPack;

        StarSystemFactory.LoadFromBlueprint(_game, store.Systems["system-sol"]);
        var sol = _game.Systems.Single(s => s.ID == "system-sol");
        var mars = NameLookup.GetFirstEntityWithName(sol, "Mars");
        if (!mars.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM;

        _port = Colony(sol, mars, radius, "Port", spaceport: true);
        _bare = Colony(sol, mars, radius, "Bare", spaceport: false);
        _port.Blob<CargoStorageDB>().AddCargoByUnit(_iron, 2000);
        data.Unlock(DropPodPacking.PartsId);
        _port.Blob<CargoStorageDB>().AddCargoByUnit(data.CargoGoods.GetAny(DropPodPacking.PartsId)!, 10_000);

        ComponentDesigner.StartResearched = true;
        CargoTransferAtb bay;
        try
        {
            data.Unlock("cargo-Shuttlebay");
            bay = ComponentDesignFromJson.Create(_faction, data, new ComponentDesignBlueprint
            {
                UniqueID = "drop-pod-orders-bay", Name = "Bay", TemplateId = "cargo-Shuttlebay", Properties = new(),
            }).GetAttribute<CargoTransferAtb>();
        }
        finally { ComponentDesigner.StartResearched = false; }

        _ship = Entity.Create();
        var hold = new CargoStorageDB("general-storage", 1e6);
        hold.SetTransferBays(new List<(double, double)> { (bay.TransferRate_kgs, bay.TransferRange_ms) });
        sol.AddEntity(_ship, new BaseDataBlob[]
        {
            hold, new PositionDB(new Vector3(radius + 300_000, 0, 0), mars), new MassVolumeDB { MassDry = 10000 }, new NameDB("Freighter"),
            new ActionQueueDB(), new ShipInfoDB(),
        });
        _ship.FactionOwnerID = _faction.Id;

        Assert.That(SurfaceLaunch.Rate(_ship, _bare), Is.EqualTo(0), "the shuttles cannot land on Mars");
        Assert.That(SurfaceLaunch.ReceivesUnpacked(_ship, _bare), Is.False);
        Assert.That(SurfaceLaunch.ReceivesUnpacked(_ship, _port), Is.True);
        Assert.That(DropPods.CanDrop(_ship, _bare), "drop pods can go down on Bare from 300 km");
    }

    Entity Colony(StarSystem sol, Entity mars, double radius, string name, bool spaceport)
    {
        var colony = Entity.Create();
        var ground = new CargoStorageDB("general-storage", 1e6);
        if (spaceport)
            ground.SetTransferBays(new List<(double, double)> { (55.0, 14000.0) });
        sol.AddEntity(colony, new BaseDataBlob[]
        {
            new ColonyInfoDB(new Dictionary<int, long>(), mars), ground, new PositionDB(new Vector3(radius, 0, 0), mars),
            new NameDB(name), new ComponentInstancesDB(), new MassVolumeDB(), new ActionQueueDB(), new LogiBaseDB { Capacity = 5 },
        });
        colony.FactionOwnerID = _faction.Id;
        if (spaceport)
        {
            // ADA-352: the Spaceport burns RP-1 to lift cargo off Mars.
            ground.TypeStores.Add("fuel-storage", new TypeStore(1e6));
            if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionFactionInfoDB.Data;
            CargoTransferProcessor.AddRemoveCargoMass(colony, (data.CargoGoods.GetAny("rp-1") ?? data.LockedCargoGoods.GetAny("rp-1"))!, 500_000);
        }
        return colony;
    }

    CargoStorageDB Hold => _ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB) ? shipCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB));

    long Stored(Entity holder, ICargoable item) => (holder.TryGetDataBlob<CargoStorageDB>(out var holderCargoStorageDB) ? holderCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(item, false);

    /// <summary>Runs every transfer escrowed on <paramref name="holder"/> to its end.</summary>
    static void RunTransfers(Entity holder)
    {
        var processor = new CargoTransferProcessor();
        if (!holder.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        foreach (var data in cargoStorageDB.EscroItems.ToList())
        {
            var ends = new[] { data.PrimaryEntity, data.SecondaryEntity };
            foreach (var end in ends)
            {
                if (!end.TryGetDataBlob<CargoStorageDB>(out var endCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                end.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = endCargoStorageDB });
            }
            for (int t = 0; t < 4 * 3600; t += 60)
                foreach (var end in ends)
                {
                    if (!end.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
                    processor.ProcessEntity(cargoTransferDB, 60);
                }
        }
    }

    [Test]
    public void MoveGoods_PackInDropPods_LoadsPackedAtTheSource_AndDropsAndUnpacksOntoAColonyWithNoSpaceport()
    {
        var goal = new Goal(GoalType.MoveGoods)
        {
            SourceEntityId = _port.Id,
            DestEntityId = _bare.Id,
            MoveGoodsLines = new List<MoveGoodsLine> { new() { ItemId = _iron.ID, Requested = 1000 } },
            PackInDropPods = true,
        };
        var plan = new MoveGoodsPlan().Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(plan.Actions.OfType<CargoTransferOrder>().Count(), Is.EqualTo(1));
        var line = goal.MoveGoodsLines.Single();
        Assert.That((line.Loaded, line.Packed), Is.EqualTo((1000L, true)), "counted in the goods' units");

        RunTransfers(_port);
        var packed = PackedCargo.In(Hold, _iron)!;
        Assert.That(packed, Is.Not.Null);
        Assert.That(Stored(_ship, packed), Is.EqualTo(1000 / _perPack), "packs aboard");
        Assert.That(Stored(_ship, _iron), Is.EqualTo(0), "nothing aboard unpacked");
        Assert.That(Stored(_port, _iron), Is.EqualTo(1000));

        plan = new MoveGoodsPlan().Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(goal.MoveGoodsLeg, Is.EqualTo(MoveGoodsLeg.Unload));
        Assert.That(goal.MoveGoodsUnloaded, Is.True, "dropped from where it is: no Spaceport needed");
        Assert.That(line.Delivered, Is.EqualTo(1000));

        RunTransfers(_bare);
        Assert.That(Stored(_bare, _iron), Is.EqualTo(1000), "unpacked into the colony's stores");
        Assert.That(Stored(_ship, packed), Is.EqualTo(0));
        if (!_bare.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        Assert.That(dropPodLandingsDB.Landings.Single().Cargo, Is.True);

        plan = new MoveGoodsPlan().Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Completed), plan.Message);
    }

    [Test]
    public void MoveGoods_ToAColonyWithNoSpaceport_PacksUnasked_AndToOneWithASpaceport_DoesNot()
    {
        // Target named, packing not asked for: Bare cannot take unpacked cargo from the ship, so it goes packed.
        var goal = new Goal(GoalType.MoveGoods)
        {
            SourceEntityId = _port.Id,
            DestEntityId = _bare.Id,
            MoveGoodsLines = new List<MoveGoodsLine> { new() { ItemId = _iron.ID, Requested = 100 } },
        };
        new MoveGoodsPlan().Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(goal.MoveGoodsLines.Single().Packed, Is.True);
        RunTransfers(_port);
        Assert.That(Stored(_ship, _iron), Is.EqualTo(0));
        var plan = new MoveGoodsPlan().Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        RunTransfers(_bare);
        Assert.That(Stored(_bare, _iron), Is.EqualTo(100), "dropped and unpacked");

        // Target named with a Spaceport: loaded as it is.
        var back = new Goal(GoalType.MoveGoods)
        {
            SourceEntityId = _bare.Id,
            DestEntityId = _port.Id,
            MoveGoodsLines = new List<MoveGoodsLine> { new() { ItemId = _iron.ID, Requested = 100 } },
        };
        if (!_bare.TryGetDataBlob<CargoStorageDB>(out var bareCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        bareCargoStorageDB.SetTransferBays(new List<(double, double)> { (55.0, 14000.0) });
        Assert.That(DropPods.PacksFor(_ship, _port), Is.False);
        new MoveGoodsPlan().Plan(_ship, back, _ship.StarSysDateTime);
        Assert.That(back.MoveGoodsLines.Single().Packed, Is.False);
    }

    [Test]
    public void LoadGoods_WithNoTarget_PacksOnlyWhenAsked_AndWithABareTarget_PacksUnasked()
    {
        var lines = new List<MoveGoodsLine> { new() { ItemId = _iron.ID, Requested = 100 } };

        // No destination: loaded unpacked; packing stays the player's choice (pre-packed cargo to drop later).
        var open = LoadGoodsAction.Create(_ship, _port.Id, 0, lines, plotDestination: false);
        Assert.That(open.IsValidCommand(_game));
        open.Execute(_ship.StarSysDateTime);
        RunTransfers(_port);
        Assert.That(open.PollFinished(), Is.True);
        Assert.That(Stored(_ship, _iron), Is.EqualTo(100));
        Assert.That(PackedCargo.In(Hold, _iron), Is.Null);

        // Destination Bare named: packed, as Move goods packs it.
        var toBare = LoadGoodsAction.Create(_ship, _port.Id, _bare.Id, lines, plotDestination: false);
        Assert.That(toBare.IsValidCommand(_game));
        toBare.Execute(_ship.StarSysDateTime);
        RunTransfers(_port);
        Assert.That(toBare.PollFinished(), Is.True);
        Assert.That(Stored(_ship, PackedCargo.In(Hold, _iron)!), Is.EqualTo(100 / _perPack));
        Assert.That(Stored(_ship, _iron), Is.EqualTo(100), "the first load is untouched");
    }

    [Test]
    public void MoveGoods_FuelToAColonyWithNoSpaceport_GoesInDropPods_IntoAFuelStoreItDidNotHave()
    {
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        var rp1 = (data.CargoGoods.GetAny("rp-1") ?? data.LockedCargoGoods.GetAny("rp-1"))!;
        if (!_bare.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.TypeStores.ContainsKey(rp1.CargoTypeID), Is.False);
        var goal = new Goal(GoalType.MoveGoods)
        {
            SourceEntityId = _port.Id,
            DestEntityId = _bare.Id,
            MoveGoodsLines = new List<MoveGoodsLine> { new() { ItemId = rp1.ID, Requested = 5000 } },
        };
        var plan = new MoveGoodsPlan().Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        RunTransfers(_port);
        var packed = PackedCargo.In(Hold, rp1)!;
        Assert.That(packed, Is.Not.Null, "fuel crates in the general hold");
        Assert.That(Hold.TypeStores.ContainsKey(rp1.CargoTypeID), Is.False, "the freighter has no tank and needs none");

        plan = new MoveGoodsPlan().Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        RunTransfers(_bare);
        Assert.That(Stored(_bare, rp1), Is.EqualTo(5000), "unpacked into Bare's fuel store");
        Assert.That(Stored(_ship, packed), Is.EqualTo(0));
        if (!_bare.TryGetDataBlob<DropPodLandingsDB>(out var bareDropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        Assert.That(bareDropPodLandingsDB.Landings.Single().Cargo, Is.True);
    }

    [Test]
    public void LoadGoods_PackInDropPods_LoadsPackedCargo_ThatUnloadAtColonyInRangeDropsOntoBare()
    {
        var translator = new CommandTranslator(_game);
        var result = translator.Translate(_faction, _ship,
            new LoadGoodsCommand(_ship.Id, _port.Id, new[] { new CargoTransferItem(_iron.ID, 500) }) { PackInDropPods = true });
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var load = actionQueueDB.ActionList.OfType<LoadGoodsAction>().Single();
        load.Execute(_ship.StarSysDateTime);
        RunTransfers(_port);
        Assert.That(load.PollFinished(), Is.True);
        Assert.That(load.Status, Is.Not.EqualTo(ActionStatus.Failed), load.FailureMessage);

        var packed = PackedCargo.In(Hold, _iron)!;
        Assert.That(Stored(_ship, packed), Is.EqualTo(500 / _perPack));
        Assert.That(Stored(_ship, _iron), Is.EqualTo(0));
        Assert.That(Stored(_port, _iron), Is.EqualTo(1500));
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        shipActionQueueDB.ActionList.Clear();

        // Unload at colony in range: the packed pile, in its goods' units, drops onto Bare.
        result = translator.Translate(_faction, _ship,
            new UnloadGoodsCommand(_ship.Id, _bare.Id, new[] { new CargoTransferItem(packed.ID, 500) }));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB2)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var unload = actionQueueDB2.ActionList.OfType<UnloadGoodsAction>().Single();
        unload.Execute(_ship.StarSysDateTime);
        RunTransfers(_bare);
        Assert.That(unload.Status, Is.Not.EqualTo(ActionStatus.Failed), unload.FailureMessage);
        Assert.That(Stored(_bare, _iron), Is.EqualTo(500));
        Assert.That(Stored(_ship, packed), Is.EqualTo(0));
    }

    void List(Entity colony, long sell, long buy)
        => Assert.That(MarketBook.SetListing(colony, new MarketListing { CargoId = "iron", SellQuantity = sell, Ask = 10, BuyQuantity = buy, Bid = 12 }), Is.True);

    /// <summary>One haul wake: the plan's exchange, run at once. Returns it.</summary>
    MarketExchangeAction HaulStep(Goal goal)
    {
        // A trade captain hauls between any markets the faction trades with; a freighter only between its own.
        IGoalPlanner planner = goal.Type == GoalType.Trade ? new TradePlan() : new FreighterPlan();
        var plan = planner.Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        var exchange = plan.Actions.OfType<MarketExchangeAction>().Single();
        Assert.That(exchange.IsValidCommand(_game));
        exchange.Execute(_ship.StarSysDateTime);
        Assert.That(exchange.Status, Is.Not.EqualTo(ActionStatus.Failed), exchange.FailureMessage);
        return exchange;
    }

    [Test]
    public void Haul_TheCaptainPacksForAColonyWithNoSpaceport_AndLoadsUnpackedOnceItHasOne()
    {
        List(_port, sell: 2000, buy: 0);
        List(_bare, sell: 0, buy: 2000);
        var goal = new Goal(GoalType.Freighter) { CargoId = "iron", SourceEntityId = _port.Id, DestEntityId = _bare.Id };

        var buy = HaulStep(goal);
        Assert.That((buy.Side, buy.Packed), Is.EqualTo((MarketSide.BuyFromMarket, true)), "no Spaceport at Bare: packed");
        var packed = PackedCargo.In(Hold, _iron)!;
        Assert.That(Stored(_ship, packed) * _perPack, Is.EqualTo(2000));
        Assert.That(Stored(_ship, _iron), Is.EqualTo(0));

        var sell = HaulStep(goal);
        Assert.That((sell.Side, sell.Packed), Is.EqualTo((MarketSide.SellToMarket, true)), "dropped from orbit");
        Assert.That(Stored(_bare, _iron), Is.EqualTo(2000), "unpacked into Bare's stores");
        Assert.That(Stored(_ship, packed), Is.EqualTo(0), "nothing stranded aboard");
        if (!_bare.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        Assert.That(dropPodLandingsDB.Landings.Single().Cargo, Is.True);

        // A Spaceport is built on Bare: the next trip loads unpacked, with no shell overhead.
        if (!_bare.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.SetTransferBays(new List<(double, double)> { (55.0, 14000.0) });
        if (!_port.TryGetDataBlob<CargoStorageDB>(out var portCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        portCargoStorageDB.AddCargoByUnit(_iron, 1000);
        List(_port, sell: 1000, buy: 0);
        List(_bare, sell: 0, buy: 1000);
        buy = HaulStep(goal);
        Assert.That(buy.Packed, Is.False);
        Assert.That(Stored(_ship, _iron), Is.EqualTo(1000));
        sell = HaulStep(goal);
        Assert.That(sell.Packed, Is.False);
        Assert.That(Stored(_bare, _iron), Is.EqualTo(3000));
        Assert.That(Hold.TotalStoredMass, Is.EqualTo(0).Within(1e-6));
    }

    [Test]
    public void Haul_ForAnotherFactionsColonyWithNoSpaceport_PacksAndUnpacksAsTheirGoods()
    {
        var them = FactionFactory.CreateBasicFaction(_game, "Them", "THM", 0);
        them.FactionOwnerID = them.Id;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var ours)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!them.TryGetDataBlob<FactionInfoDB>(out var theirs)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        ours.Stances[them.Id] = FactionStance.Friendly;
        theirs.Stances[_faction.Id] = FactionStance.Friendly;
        FactionStanceRules.SetGrant(ours, them.Id, FactionGrants.Trade, true);
        FactionStanceRules.SetGrant(theirs, _faction.Id, FactionGrants.Trade, true);
        theirs.Data.Unlock("iron");
        theirs.Money.AddIncome(_ship.StarSysDateTime, TransactionCategory.InitialInvestment, "test", 1_000_000);
        _bare.FactionOwnerID = them.Id;
        var theirIron = theirs.Data.CargoGoods.GetAny("iron");

        List(_port, sell: 1000, buy: 0);
        List(_bare, sell: 0, buy: 1000);
        var goal = new Goal(GoalType.Trade) { CargoId = "iron", SourceEntityId = _port.Id, DestEntityId = _bare.Id };

        var buy = HaulStep(goal);
        Assert.That((buy.Side, buy.Packed), Is.EqualTo((MarketSide.BuyFromMarket, true)), "their colony has no Spaceport: packed");
        var sell = HaulStep(goal);
        Assert.That((sell.Side, sell.Packed), Is.EqualTo((MarketSide.SellToMarket, true)), "dropped from orbit");

        if (!_bare.TryGetDataBlob<CargoStorageDB>(out var ground)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(ground.GetUnitsStored(theirIron!, false), Is.EqualTo(1000));
        Assert.That(ground.TypeStores[theirIron!.CargoTypeID].Cargoables[theirIron.ID], Is.SameAs(theirIron), "stored as their own iron");
        Assert.That(Hold.TotalStoredMass, Is.EqualTo(0).Within(1e-6));
    }

    [Test]
    public void Haul_PackedForABareColony_ThatGetsASpaceportOnTheWay_UnpacksThroughIt()
    {
        List(_port, sell: 1000, buy: 0);
        List(_bare, sell: 0, buy: 1000);
        var goal = new Goal(GoalType.Freighter) { CargoId = "iron", SourceEntityId = _port.Id, DestEntityId = _bare.Id };
        Assert.That(HaulStep(goal).Packed, Is.True);

        if (!_bare.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.SetTransferBays(new List<(double, double)> { (55.0, 14000.0) });
        Assert.That(HaulStep(goal).Packed, Is.True, "the packs aboard go down whatever the colony has now");
        Assert.That(Stored(_bare, _iron), Is.EqualTo(1000));
        Assert.That(Hold.TotalStoredMass, Is.EqualTo(0).Within(1e-6));
        Assert.That(_bare.HasDataBlob<DropPodLandingsDB>(), Is.False, "landed through the Spaceport, not dropped");
    }
}
