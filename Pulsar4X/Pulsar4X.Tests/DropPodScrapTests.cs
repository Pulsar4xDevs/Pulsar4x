using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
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
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Drop pod scrap 1224: the dry shells of cargo drop pods become scrap at the colony they were dropped on. Prefab facilities' pods
/// become part of the facility, colonists' pods have no parts of their own, and nothing that was not dropped leaves scrap.
/// </summary>
[TestFixture]
public class DropPodScrapTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _earth = null!;

    FactionInfoDB Info => _faction.GetDataBlob<FactionInfoDB>();
    ICargoable Iron => Info.Data.CargoGoods.GetAny("iron")!;
    ICargoable Scrap => Info.Data.CargoGoods.GetAny(ScrapRecycling.ScrapId)!;

    [SetUp]
    public void SetUp()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        (_game, _faction) = (created.Game, created.Faction);
        _earth = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id && c.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName == "Earth");
    }

    Entity Body(string name) => NameLookup.GetFirstEntityWithName(_earth.Manager, name);

    /// <summary>A freighter 100 km up over the body, with a big hold and shuttles too weak for the ground of Mars or Luna.</summary>
    Entity Freighter(string bodyName)
    {
        var body = Body(bodyName);
        var hold = new CargoStorageDB("general-storage", 1e6);
        hold.SetTransferBays(new List<(double, double)> { (100.0, 500.0) });
        var ship = Entity.Create();
        _earth.Manager.AddEntity(ship, new BaseDataBlob[]
        {
            hold, new PositionDB(new Vector3(body.GetDataBlob<MassVolumeDB>().RadiusInM + 100_000, 0, 0), body),
            new MassVolumeDB { MassDry = 10000 }, new NameDB("Freighter"), new ActionQueueDB(), new ShipInfoDB(),
        });
        ship.FactionOwnerID = _faction.Id;
        return ship;
    }

    /// <summary>A colony with a warehouse of <paramref name="warehouse"/> m³ (no store at all when 0).</summary>
    Entity Outpost(string bodyName, double warehouse = 1e5)
    {
        var body = Body(bodyName);
        var colony = Entity.Create();
        _earth.Manager.AddEntity(colony, new BaseDataBlob[]
        {
            new ColonyInfoDB(new Dictionary<int, long>(), body), warehouse > 0 ? new CargoStorageDB("general-storage", warehouse) : new CargoStorageDB(),
            new PositionDB(new Vector3(body.GetDataBlob<MassVolumeDB>().RadiusInM, 0, 0), body), new NameDB(bodyName + " Outpost"),
            new ComponentInstancesDB(), new MassVolumeDB(), new ActionQueueDB(), new LogiBaseDB { Capacity = 5 },
        });
        colony.FactionOwnerID = _faction.Id;
        return colony;
    }

    static CargoStorageDB Store(Entity entity) => entity.GetDataBlob<CargoStorageDB>();
    long ScrapAt(Entity entity) => Store(entity).GetUnitsStored(Scrap, false);

    /// <summary>Iron packed for <paramref name="dest"/>, aboard.</summary>
    PackedCargo Packed(Entity ship, Entity dest, long packs)
    {
        var packed = new PackedCargo(Iron, DropPods.ShellShare(ship, dest));
        Assert.That(Store(ship).AddCargoByUnit(packed, packs), Is.EqualTo(packs));
        return packed;
    }

    static CargoTransferDataDB Run(Entity from, Entity to, ICargoable item, long units, int seconds)
    {
        var data = new CargoTransferDataDB(from, to, new List<(ICargoable, long)> { (item, -units) });
        var ends = new[] { from, to };
        foreach (var end in ends)
            end.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = Store(end) });
        var processor = new CargoTransferProcessor();
        for (int t = 0; t < seconds; t += 60)
            foreach (var end in ends)
                processor.ProcessEntity(end.GetDataBlob<CargoTransferDB>(), 60);
        return data;
    }

    [Test]
    public void ScrapMass_IsTheDryShell_NotThePropellant()
    {
        Assert.That(DropPodPacking.ScrapKgPerPack(1, 5, true), Is.EqualTo(5), "thick air: all of it");
        Assert.That(DropPodPacking.ScrapKgPerPack(1, 8, true), Is.EqualTo(8), "thin air: the bigger shield and parachute too");
        Assert.That(DropPodPacking.ScrapKgPerPack(1, 4, true), Is.EqualTo(4), "a light composite shell gives no more than it weighs");
        Assert.That(DropPodPacking.ScrapKgPerPack(1, 55, false), Is.EqualTo(5), "Luna: the frame, the rest was burned");
        Assert.That(DropPodPacking.ScrapKgPerPack(1, 4, false), Is.EqualTo(4));
        Assert.That(DropPodPacking.ScrapKgPerPack(1, 55, true), Is.EqualTo(9), "packed for Luna, dropped in air: no scrap from propellant");
    }

    [TestCase(1e5)]
    [TestCase(0)]
    public void CargoDroppedOnMars_LeavesItsWholeShellAsScrap_OverCapacityIfNeedBe(double warehouse)
    {
        var (mars, ship) = (Outpost("Mars", warehouse), Freighter("Mars"));
        var packed = Packed(ship, mars, 20);
        Run(ship, mars, packed, 20, 3600);

        Assert.That(Store(mars).GetUnitsStored(Iron, false), Is.EqualTo(1000));
        Assert.That(packed.ShellKg, Is.GreaterThan(0));
        Assert.That(ScrapAt(mars), Is.EqualTo(20 * packed.ShellKg), "the parts the packing took");
        Assert.That(Store(mars).TotalStoredMass, Is.EqualTo(1000 + 20 * packed.ShellKg).Within(1e-6));
        Assert.That(ScrapAt(ship), Is.EqualTo(0));

        var expected = BlendMath.Cap(ScrapRecycling.MeltParts(Info, new Dictionary<string, double> { [DropPodPacking.PartsId] = 1 }));
        var mix = Blends.Of(Store(mars), Scrap);
        Assert.That(mix.Keys, Is.EquivalentTo(expected.Keys).And.No.Member(DropPodPacking.PartsId), "made of what the parts were made of");
        foreach (var (id, share) in expected)
            Assert.That(mix[id], Is.EqualTo(share).Within(1e-9), id);
    }

    [Test]
    public void CargoDroppedOnLuna_LeavesTheFrame_WithoutTheBurnedPropellant()
    {
        var (luna, ship) = (Outpost("Luna"), Freighter("Luna"));
        var packed = Packed(ship, luna, 20);
        Assert.That(packed.ShellKg, Is.GreaterThan(50), "more pod than cargo");
        Run(ship, luna, packed, 20, 3600);
        Assert.That(Store(luna).GetUnitsStored(Iron, false), Is.EqualTo(1000));
        Assert.That(ScrapAt(luna), Is.EqualTo(100), "a tenth of the cargo");
    }

    [Test]
    public void CargoDroppedOnASale_LeavesScrapAtTheMarket()
    {
        var (mars, ship) = (Outpost("Mars"), Freighter("Mars"));
        var packed = Packed(ship, mars, 20);
        Assert.That(MarketBook.SetListing(mars, new MarketListing { CargoId = "iron", BuyQuantity = 1000, Bid = 1 }), Is.True);
        var sale = MarketExchangeAction.Create(ship, mars.Id, "iron", MarketSide.SellToMarket, 1000, packed: true);
        Assert.That(sale.IsValidCommand(_game));
        sale.Execute(ship.StarSysDateTime);
        Assert.That(Store(mars).GetUnitsStored(Iron, false), Is.EqualTo(1000), sale.FailureMessage);
        Assert.That(ScrapAt(mars), Is.EqualTo(20 * packed.ShellKg));
    }

    [TestCase("infrastructure", true)]
    [TestCase("warehouse-facility", false)]
    public void APrefabsDropPods_LeaveNoScrap_SetUpOrPacked(string template, bool setsItselfUp)
    {
        var design = Info.ComponentDesigns.Values.First(d => d.TemplateName == Info.Data.ComponentTemplates[template].Name && DropPods.IsPrefab(d));
        var (mars, ship) = (Outpost("Mars"), Freighter("Mars"));
        var crate = new ComponentInstance(design);
        Assert.That(PackedCargo.CanPack(crate), Is.False, "never packed as cargo, so never a cargo pod's shell");
        Assert.That(Store(ship).AddCargoByUnit(crate, 1), Is.EqualTo(1));
        Run(ship, mars, crate, 1, 6 * 3600);

        var landing = mars.GetDataBlob<DropPodLandingsDB>().Landings.Single();
        Assert.That((landing.Units, landing.Deployed), Is.EqualTo((1L, setsItselfUp)), "it did come down by drop pod");
        Assert.That(ScrapAt(mars), Is.EqualTo(0));
    }

    [Test]
    public void ColonistsDropPods_LeaveNoScrap()
    {
        var mars = ColonyFactory.CreateColony(_faction, Info.Species[0], Body("Mars"), 0);
        mars.AddComponent(Info.ComponentDesigns["default-design-infrastructure-mars"]); // room for them
        var ship = Freighter("Mars");
        Store(ship).TypeStores.Add(CoreIds.PassengerStorage, new TypeStore(1e5));
        var people = new SpeciesCargo(Info.Species[0]);
        Assert.That(Store(ship).AddCargoByUnit(people, 10), Is.EqualTo(10));
        Run(ship, mars, people, 10, 3600);
        Assert.That(mars.GetDataBlob<DropPodLandingsDB>().Landings.Single().People, Is.True, "they did come down by drop pod");
        Assert.That(ScrapAt(mars), Is.EqualTo(0));
    }

    [Test]
    public void CargoThatWasNotDropped_LeavesNoScrap()
    {
        // Open goods, and packs, carried down by shuttles that reach the ground.
        var ship = Freighter("Mars");
        var mars = Outpost("Mars");
        Store(ship).SetTransferBays(new List<(double, double)> { (200.0, 14000.0) });
        Store(ship).AddCargoByUnit(Iron, 500);
        var packed = Packed(ship, mars, 10);
        Run(ship, mars, Iron, 500, 3600);
        Run(ship, mars, packed, 10, 3600);
        Assert.That(Store(mars).GetUnitsStored(Iron, false), Is.EqualTo(1000), "both came down");
        Assert.That(mars.HasDataBlob<DropPodLandingsDB>(), Is.False);
        Assert.That(ScrapAt(mars), Is.EqualTo(0));

        // From ship to ship the pods stay whole.
        var (a, b) = (Freighter("Mars"), Freighter("Mars"));
        Run(a, b, Packed(a, mars, 10), 10, 3600);
        Assert.That(PackedCargo.All(Store(b), Iron.ID), Has.Count.EqualTo(1));
        Assert.That(ScrapAt(a) + ScrapAt(b), Is.EqualTo(0));
    }

    [Test]
    public void ACancelledDrop_LeavesScrapOnlyForThePodsThatLanded()
    {
        var (mars, ship) = (Outpost("Mars"), Freighter("Mars"));
        var packed = Packed(ship, mars, 60);
        Run(ship, mars, packed, 60, 0).ReturnEscrow();
        Assert.That(Store(ship).GetUnitsStored(packed, false), Is.EqualTo(60), "back in the hold");
        Assert.That(ScrapAt(mars) + ScrapAt(ship), Is.EqualTo(0));

        // Cancelled a pass in: a pod is 15 packs.
        packed = PackedCargo.In(Store(ship), Iron)!;
        Store(ship).SetTransferBays(new List<(double, double)> { (10.0, 500.0) });
        Run(ship, mars, packed, 60, 120).ReturnEscrow();
        long landed = Store(mars).GetUnitsStored(Iron, false) / 50;
        Assert.That(landed, Is.InRange(1, 59), "part of it was down");
        Assert.That(Store(ship).GetUnitsStored(packed, false), Is.EqualTo(60 - landed));
        Assert.That(ScrapAt(mars), Is.EqualTo(landed * packed.ShellKg));
        Assert.That(ScrapAt(ship), Is.EqualTo(0));
    }
}
