using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Playthrough;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Drop pod parts 1224: packing cargo in drop pods uses up Drop Pod Parts, a Factory good, and how many depends on where the cargo is
/// going: the least for thick air, a little more for thin, the most for an airless world by its gravity. Techs lower both. Short of
/// parts, packing is refused or waits, and the industry head queues more. Played at Earth HQ of the warp-tech start.
/// </summary>
[TestFixture]
public class DropPodPartsTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _earth = null!;
    Entity _ship = null!;

    FactionInfoDB Info => _faction.GetDataBlob<FactionInfoDB>();
    CargoStorageDB Ground => _earth.GetDataBlob<CargoStorageDB>();
    CargoStorageDB Hold => _ship.GetDataBlob<CargoStorageDB>();
    ICargoable Parts => Info.Data.CargoGoods.GetAny(DropPodPacking.PartsId)!;
    ICargoable Iron => Info.Data.CargoGoods.GetAny("iron")!;

    [SetUp]
    public void SetUp()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        (_game, _faction) = (created.Game, created.Faction);
        _earth = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id && BodyName(c) == "Earth");
        _ship = Freighter("Earth");
        Set(Iron, 10_000);
    }

    static string BodyName(Entity colony) => colony.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName;

    /// <summary>A freighter 300 km up over the body, with a big hold and shuttles that reach a Spaceport's orbit only.</summary>
    Entity Freighter(string bodyName)
    {
        var body = NameLookup.GetFirstEntityWithName(_earth.Manager, bodyName);
        var hold = new CargoStorageDB("general-storage", 1e6);
        hold.SetTransferBays(new List<(double, double)> { (100.0, 500.0) });
        var ship = Entity.Create();
        _earth.Manager.AddEntity(ship, new BaseDataBlob[]
        {
            hold, new PositionDB(new Vector3(body.GetDataBlob<MassVolumeDB>().RadiusInM + 300_000, 0, 0), body),
            new MassVolumeDB { MassDry = 10000 }, new NameDB("Freighter"), new ActionQueueDB(), new ShipInfoDB(),
        });
        ship.FactionOwnerID = _faction.Id;
        return ship;
    }

    Entity Outpost(string bodyName)
    {
        var body = NameLookup.GetFirstEntityWithName(_earth.Manager, bodyName);
        var colony = Entity.Create();
        _earth.Manager.AddEntity(colony, new BaseDataBlob[]
        {
            new ColonyInfoDB(new Dictionary<int, long>(), body), new CargoStorageDB("general-storage", 1e5),
            new PositionDB(new Vector3(body.GetDataBlob<MassVolumeDB>().RadiusInM, 0, 0), body), new NameDB(bodyName + " Outpost"),
            new ComponentInstancesDB(), new MassVolumeDB(), new ActionQueueDB(),
        });
        colony.FactionOwnerID = _faction.Id;
        return colony;
    }

    /// <summary>Sets what Earth has of <paramref name="item"/>.</summary>
    void Set(ICargoable item, long units)
    {
        Ground.RemoveCargoByUnit(item, Ground.GetUnitsStored(item, false));
        if (units > 0)
            Ground.AddCargoByUnitUnbounded(item, units);
    }

    void Research(string techId)
    {
        if (!Info.Data.Techs.ContainsKey(techId))
            Info.Data.Unlock(techId);
        Info.Data.IncrementTechLevel(techId);
    }

    CommandResult Transfer(long units)
        => new CommandTranslator(_game).Translate(_faction, _earth,
            new TransferCargoCommand(_earth.Id, _ship.Id, new[] { new CargoTransferItem(Iron.ID, units) }) { PackInDropPods = true });

    IEnumerable<IndustryJob> PartsJobs => _earth.GetDataBlob<IndustryAbilityDB>().ProductionLines.Values.SelectMany(l => l.Jobs)
        .Where(j => j.ItemGuid == DropPodPacking.PartsId);

    void SeatHead()
    {
        var person = CommanderFactory.Create(_earth.Manager, _faction.Id, new CommanderDB("Lee", 1, CommanderTypes.Civilian));
        Assert.That(IndustrySeat.Seat(_earth, person, _earth.StarSysDateTime), Is.Null);
    }

    [Test]
    public void DropPodParts_AreAStandardGood_EarthHasStock_AndAFactoryLineMakesThem()
    {
        Assert.That(Parts.Name, Is.EqualTo("Drop Pod Parts"));
        Assert.That(Parts.MassPerUnit, Is.EqualTo(1), "a unit is a kg of pod");
        Assert.That(Ground.GetUnitsStored(Parts, false), Is.EqualTo(20_000), "Earth HQ's starting stock");
        Assert.That(PackedCargo.CanPack(Parts), Is.False);

        var design = Info.IndustryDesigns[DropPodPacking.PartsId];
        Assert.That(design.IndustryTypeID, Is.EqualTo("manufacturing"));
        Assert.That(design.ResourceCosts.Values.Sum(), Is.GreaterThanOrEqualTo(design.OutputAmount), "no mass out of nothing");
        Assert.That(design.ResourceCosts.Keys.All(id => Info.IndustryDesigns.ContainsKey(id)), Is.True, "every input can be made at the start");

        var industry = _earth.GetDataBlob<IndustryAbilityDB>();
        var job = new IndustryJob(design);
        job.InitialiseJob(1, false);
        Assert.That(IndustryTools.SetJobToFastest(industry, job), Is.True, "a Factory line takes it");
        foreach (var line in industry.ProductionLines.Values)
            line.Jobs.RemoveAll(j => j != job);
        long before = Ground.GetUnitsStored(Parts, false);
        for (int day = 0; day < 30 && Ground.GetUnitsStored(Parts, false) == before; day++)
            IndustryTools.ConstructStuff(_earth);
        Assert.That(Ground.GetUnitsStored(Parts, false), Is.EqualTo(before + 100));
    }

    [Test]
    public void ShellShare_LeastForThickAir_MoreForThin_MostForAirlessByGravity()
    {
        Assert.That(DropPodPacking.AerobrakeShare(1), Is.EqualTo(0.10));
        Assert.That(DropPodPacking.AerobrakeShare(90), Is.EqualTo(0.10), "thicker air is no lighter");
        Assert.That(DropPodPacking.AerobrakeShare(0.006), Is.EqualTo(0.1555).Within(1e-3), "real Mars");
        Assert.That(DropPodPacking.RetroShare(1850), Is.EqualTo(1.1 * System.Math.Exp(1850 / 2900.0) - 1).Within(1e-9), "the rocket equation");

        double earth = DropPods.ShellShare(_ship, _earth);
        double mars = DropPods.ShellShare(_ship, Outpost("Mars"));
        double ceres = DropPods.ShellShare(_ship, Outpost("Ceres"));
        double luna = DropPods.ShellShare(_ship, Outpost("Luna"));
        Assert.That(earth, Is.EqualTo(0.10));
        Assert.That(mars, Is.GreaterThan(earth));
        Assert.That(ceres, Is.GreaterThan(mars), "airless: rockets, not air");
        Assert.That(luna, Is.GreaterThan(ceres), "more gravity, more propellant");
    }

    [Test]
    public void ShellShare_WithNoDestination_OrOnePodsCannotLandOn_IsTheOneForThickAir()
    {
        Assert.That(DropPods.ShellShare(_ship, null), Is.EqualTo(DropPodPacking.ShellShare));
        Assert.That(DropPods.ShellShare(_ship, Outpost("Mercury")), Is.EqualTo(DropPodPacking.ShellShare));
    }

    [Test]
    public void Techs_LowerTheShare_PropulsionForAirless_CompositesForAir()
    {
        var luna = Outpost("Luna");
        double air = DropPods.ShellShare(_ship, _earth), retro = DropPods.ShellShare(_ship, luna);

        Research("tech-conventional-engine-exhaust-velocity");
        double velocity = DropPods.ShellShare(_ship, luna);
        Assert.That(velocity, Is.LessThan(retro));
        Research("tech-conventional-engine-fuel-consumption");
        double both = DropPods.ShellShare(_ship, luna);
        Assert.That(both, Is.LessThan(velocity));
        Assert.That(DropPods.ShellShare(_ship, _earth), Is.EqualTo(air), "rockets do not change a heat shield");

        Research("tech-composite-materials");
        Assert.That(DropPods.ShellShare(_ship, _earth), Is.EqualTo(air * 0.8).Within(1e-9));
        Assert.That(DropPods.ShellShare(_ship, luna), Is.EqualTo(both));
        Assert.That(DropPodPacking.ShellKg(1000, 1, DropPods.ShellShare(_ship, _earth)), Is.EqualTo(80), "fewer parts too");
    }

    [Test]
    public void TheColonyView_TellsTheClientTheShareForItsWorld()
    {
        var luna = Outpost("Luna");
        var projector = new GameProjector(_game);
        double Shown(Entity e) => projector.ProjectEntity(e, _faction.Id)!.GetView<CargoStorageView>()!.DropPodShellShare;
        Assert.That(Shown(luna), Is.EqualTo(DropPods.ShellShare(_ship, luna)));
        _ship.RemoveDataBlob<ShipInfoDB>(); // this bare hull has no design for the yard's refit list to read
        Assert.That(Shown(_earth), Is.EqualTo(DropPodPacking.ShellShare));
    }

    [Test]
    public void Transfer_UsesTheParts_ACancelReturnsThem_AndTooFewIsRefusedWithTheNumbers()
    {
        Set(Parts, 150);
        Assert.That(Transfer(1000).Accepted, Is.True);
        Assert.That(Ground.GetUnitsStored(Parts, false), Is.EqualTo(50), "1,000 kg of iron, 100 kg of pods");
        var data = Ground.EscroItems.Single(d => d.SecondaryEntity == _ship);
        data.ReturnEscrow();
        Assert.That(Ground.GetUnitsStored(Parts, false), Is.EqualTo(150));
        Assert.That(Ground.GetUnitsStored(Iron, false), Is.EqualTo(10_000));

        var refused = Transfer(2000);
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.StartWith("Not enough Drop Pod Parts at").And.Contain("takes 200, it has 150"));
        Assert.That(Ground.GetUnitsStored(Parts, false), Is.EqualTo(150));
        Assert.That(Ground.GetUnitsStored(Iron, false), Is.EqualTo(10_000), "nothing left the warehouse");
    }

    [Test]
    public void LoadForLuna_PacksHeavierPods_ThatDoNotMixWithOnesForThickAir()
    {
        var luna = Outpost("Luna");
        Hold.AddCargoByUnit(new PackedCargo(Iron), 2);
        long before = Ground.GetUnitsStored(Parts, false);
        var load = LoadGoodsAction.Create(_ship, _earth.Id, luna.Id, new[] { new MoveGoodsLine { ItemId = Iron.ID, Requested = 1000 } }, plotDestination: false, packInDropPods: true);
        Assert.That(load.IsValidCommand(_game));
        load.Execute(_ship.StarSysDateTime);
        long shell = DropPodPacking.ShellKg(1000, 1, DropPods.ShellShare(_ship, luna));
        Assert.That(shell, Is.GreaterThan(1000), "more pod than cargo, down to Luna");
        Assert.That(before - Ground.GetUnitsStored(Parts, false), Is.EqualTo(shell));

        var data = Ground.EscroItems.Single(d => d.PrimaryEntity == _ship && d.PackingIds.Count > 0);
        foreach (var (item, count, _) in data.EscroHeldInSecondary)
            Hold.AddCargoByUnit(item, count);
        var kinds = PackedCargo.All(Hold, Iron.ID);
        Assert.That(kinds.Select(k => Hold.GetUnitsStored(k, false)), Is.EquivalentTo(new[] { 2L, 20L }));

        // Unloading asks for the goods; both kinds go down.
        var lines = new[] { new MoveGoodsLine { ItemId = Iron.ID, Requested = 1100, Packed = true } };
        Assert.That(MoveGoodsPlan.ClampLines(_ship, luna, lines, useLoaded: false).Sum(l => l.amount * 50), Is.EqualTo(1100));
    }

    [Test]
    public void ShortOfParts_TheIndustryHeadQueuesThem_Once_AndALoadWaitsForThem()
    {
        SeatHead();
        Set(Parts, 0);
        Assert.That(PartsJobs, Is.Empty);
        var refused = Transfer(5000);
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.EndWith("More are being made there."));
        Assert.That(PartsJobs.Single().NumberOrdered, Is.EqualTo(5), "500 kg, 100 a batch");
        Transfer(5000);
        Assert.That(PartsJobs.Single().NumberOrdered, Is.EqualTo(5), "asking again adds nothing");

        var load = LoadGoodsAction.Create(_ship, _earth.Id, 0, new[] { new MoveGoodsLine { ItemId = Iron.ID, Requested = 5000 } }, plotDestination: false, packInDropPods: true);
        Assert.That(load.IsValidCommand(_game));
        load.Execute(_ship.StarSysDateTime);
        Assert.That(load.IsWaiting, Is.True);
        Assert.That(load.StatusText, Does.Contain("Drop Pod Parts in production"));

        Set(Parts, 500);
        load.Execute(_ship.StarSysDateTime);
        Assert.That(load.IsWaiting, Is.False);
        Assert.That(Ground.GetUnitsStored(Parts, false), Is.EqualTo(0));
        Assert.That(Ground.GetUnitsStored(Iron, false), Is.EqualTo(5000));
    }

    [Test]
    public void MoveGoods_WithNoParts_FailsWithTheReason()
    {
        Set(Parts, 0);
        var goal = new Goal(GoalType.MoveGoods)
        {
            SourceEntityId = _earth.Id,
            DestEntityId = Outpost("Mars").Id,
            MoveGoodsLines = new List<MoveGoodsLine> { new() { ItemId = Iron.ID, Requested = 1000 } },
        };
        var plan = new MoveGoodsPlan().Plan(_ship, goal, _ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(plan.Message, Does.StartWith("Not enough Drop Pod Parts at"));
    }

    [Test]
    public void AHaul_BuysOnlyWhatTheMarketHasPartsToPack()
    {
        double share = DropPodPacking.RetroShare(1850);
        long shell = DropPodPacking.ShellKgPerPack(1, share);
        Set(Parts, 3 * shell);
        Assert.That(MarketBook.SetListing(_earth, new MarketListing { CargoId = "iron", SellQuantity = 5000, Ask = 10 }), Is.True);
        var buy = MarketExchangeAction.Create(_ship, _earth.Id, "iron", MarketSide.BuyFromMarket, 5000, packed: true, share);
        Assert.That(buy.IsValidCommand(_game));
        buy.Execute(_ship.StarSysDateTime);
        Assert.That(buy.Status, Is.Not.EqualTo(ActionStatus.Failed), buy.FailureMessage);
        Assert.That(Hold.GetUnitsStored(PackedCargo.All(Hold, Iron.ID).Single(), false), Is.EqualTo(3));
        Assert.That(Ground.GetUnitsStored(Parts, false), Is.EqualTo(0));

        var again = MarketExchangeAction.Create(_ship, _earth.Id, "iron", MarketSide.BuyFromMarket, 5000, packed: true, share);
        Assert.That(again.IsValidCommand(_game));
        again.Execute(_ship.StarSysDateTime);
        Assert.That(again.FailureMessage, Does.StartWith("Not enough Drop Pod Parts at"));
    }
}
